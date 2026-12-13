using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Editor.Backend.Scenes;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Engine.Core.Serialization;

namespace Editor.Backend.Audio;

/// <summary>
/// Backs the chiptune tool (Phase 4b): song asset I/O over the project's Audio
/// assets folder (<c>.song</c> YAML via <see cref="SongSerializer"/>), editor
/// preview playback through the active scene's
/// <see cref="AudioSystem.RequestSongPreview"/> hook, and WAV export via
/// <see cref="SongWavExporter"/>. Everything mutates asset files, never the
/// live scene; saves emit <see cref="EditorEventTypes.ProjectFilesChanged"/>.
/// </summary>
public sealed class SongToolService
{
    private readonly EditorSceneSession _session;

    public SongToolService(EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>Lists every <c>.song</c> under the project's Audio assets folder (project-relative paths).</summary>
    public SongListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var audioRootPath = _session.RequireAudioRootPath();
        var songs = new List<SongSummaryDto>();

        if (Directory.Exists(audioRootPath) && new DirectoryInfo(audioRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(audioRootPath, "*.song", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                    continue;

                songs.Add(new SongSummaryDto(
                    Path.GetRelativePath(rootPath, fullPath).Replace('\\', '/'),
                    Path.GetFileNameWithoutExtension(fullPath)));
            }
        }

        return new SongListDto(
            Path.GetRelativePath(rootPath, audioRootPath).Replace('\\', '/'),
            songs);
    }

    /// <summary>Builds a fresh default song DTO: 16 channels, 120 BPM, 16th-note grid, one empty 16-step pattern.</summary>
    public SongDto Create()
    {
        var song = new SongAsset();
        while (song.Channels.Count < SongAsset.MaxChannels)
            song.Channels.Add(new SongChannel());
        song.Normalize();
        song.Patterns.Add(new SongPattern { Name = "Pattern 001", LengthSteps = 16 });
        return ToDto(song);
    }

    /// <summary>Loads one project-relative <c>.song</c> as a song DTO.</summary>
    public SongDto Open(string relativePath)
    {
        var fullPath = ResolveSongFile(relativePath, mustExist: true);
        var song = SongSerializer.Load(fullPath)
            ?? throw new InvalidOperationException($"Song file '{relativePath}' could not be loaded as a song.");
        return ToDto(song);
    }

    /// <summary>
    /// Writes one <c>.song</c>. With a <paramref name="request.Path"/> the file
    /// is written there (must live inside the project root); without one, the
    /// sanitized song name creates a new file under the Audio assets root with
    /// a numeric collision suffix. Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveSongRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var song = ToSongAsset(request.Song);

        if (request.Path is null && string.IsNullOrWhiteSpace(request.Name))
            throw new ArgumentException("A song name or path is required.", nameof(request.Name));

        var fullPath = request.Path is null
            ? ResolveNewSongFile(SanitizeSongName(request.Name))
            : ResolveSongFile(request.Path, mustExist: false);

        SongSerializer.Save(song, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    /// <summary>
    /// Starts the editor preview of the request's song (inline DTO wins over a
    /// saved path) through the active scene's AudioSystem. Fails cleanly when
    /// the song has no patterns or the project is not on the software mixing
    /// backend (song playback is software-graph-only).
    /// </summary>
    public SongPreviewDto Preview(PreviewSongRequest request)
    {
        var song = ResolveSong(request.Song, request.Path);
        var audioSystem = RequireAudioSystem();
        var voice = audioSystem.RequestSongPreview(song);
        if (voice is null)
        {
            throw new InvalidOperationException(
                song.Patterns.Count == 0
                    ? "Song has no patterns; nothing to preview."
                    : "Song preview requires the software mixing backend (AudioSoftwareMixing in the project settings).");
        }

        return new SongPreviewDto(Playing: true, Channels: voice.ChannelCount);
    }

    /// <summary>Stops the running song preview (no-op without one).</summary>
    public SongPreviewDto StopPreview()
    {
        RequireAudioSystem().StopSongPreview();
        return new SongPreviewDto(Playing: false, Channels: 0);
    }

    /// <summary>
    /// Exports the request's song as a 16-bit PCM WAV next to its saved
    /// <c>.song</c> file: the song YAML is always persisted first (same rules
    /// as <see cref="Save"/>), then the WAV is written beside it with a
    /// numeric collision suffix. <c>ChannelIndex</c> null renders the full
    /// mixdown; a channel index renders that single channel (stereo,
    /// pan/volume/effects applied).
    /// </summary>
    public SongExportDto Export(ExportSongRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var song = ResolveSong(request.Song, request.Path);
        if (request.Path is null && string.IsNullOrWhiteSpace(request.Name))
            throw new ArgumentException("A song name or path is required.", nameof(request.Name));

        var songPath = request.Path is null
            ? ResolveNewSongFile(SanitizeSongName(request.Name))
            : ResolveSongFile(request.Path, mustExist: false);

        SongSerializer.Save(song, songPath);

        var sampleRate = Math.Clamp(request.SampleRate ?? AudioGraph.SampleRate, 8000, 192000);
        var loopCount = Math.Clamp(request.LoopCount ?? 1, 1, 100);
        int? channelIndex = request.ChannelIndex is null
            ? null
            : Math.Clamp(request.ChannelIndex.Value, 0, Math.Max(0, song.Channels.Count - 1));

        var options = new SongRenderOptions
        {
            SampleRate = sampleRate,
            LoopCount = loopCount,
            ChannelIndex = channelIndex,
        };

        var wavPath = ResolveCollisionFreeWavPath(songPath);
        SongWavExporter.WriteSongWav(song, wavPath, options);

        var rootPath = _session.RequireProjectRootPath();
        return new SongExportDto(
            Path.GetRelativePath(rootPath, songPath).Replace('\\', '/'),
            Path.GetRelativePath(rootPath, wavPath).Replace('\\', '/'),
            sampleRate,
            loopCount,
            channelIndex);
    }

    private AudioSystem RequireAudioSystem()
        => _session.RequireActiveScene().Systems.GetSystem<AudioSystem>()
           ?? throw new InvalidOperationException("[SongCommands] The active scene has no AudioSystem.");

    private SongAsset ResolveSong(SongDto? songDto, string? relativePath)
    {
        if (songDto is not null)
            return ToSongAsset(songDto);

        if (!string.IsNullOrWhiteSpace(relativePath))
            return SongSerializer.Load(ResolveSongFile(relativePath, mustExist: true))
                ?? throw new InvalidOperationException($"Song file '{relativePath}' could not be loaded as a song.");

        throw new ArgumentException("A song DTO or a song path is required.", nameof(relativePath));
    }

    private string ResolveSongFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A song path is required.", nameof(relativePath));

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".song", StringComparison.OrdinalIgnoreCase))
            normalized += ".song";

        // Two path dialects reach this service: project-relative paths from
        // song.list ("Content/Assets/Audio/theme.song") and audio-folder asset
        // keys ("theme" / "music/theme"). Try the project root first, then the
        // Audio assets root, and reject paths escaping the project root.
        var projectCandidate = CandidateUnder(_session.RequireProjectRootPath(), normalized, relativePath);
        if (File.Exists(projectCandidate))
            return projectCandidate;

        var audioCandidate = CandidateUnder(_session.RequireAudioRootPath(), normalized, relativePath);
        if (File.Exists(audioCandidate))
            return audioCandidate;

        if (!mustExist)
            return projectCandidate;

        throw new FileNotFoundException($"Song file not found: '{relativePath}'.", projectCandidate);
    }

    private static string CandidateUnder(string rootPath, string normalized, string originalPath)
    {
        var root = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Song path '{originalPath}' resolves outside the project root.");

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
            throw new InvalidOperationException($"Song path '{originalPath}' is a reparse point.");

        return fullPath;
    }

    private string ResolveNewSongFile(string fileName)
    {
        var audioRootPath = _session.RequireAudioRootPath();
        Directory.CreateDirectory(audioRootPath);

        var candidate = Path.Combine(audioRootPath, $"{fileName}.song");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(audioRootPath, $"{fileName} ({index}).song");
            index++;
        }

        return candidate;
    }

    private static string ResolveCollisionFreeWavPath(string songPath)
    {
        var baseName = Path.GetFileNameWithoutExtension(songPath);
        var directory = Path.GetDirectoryName(songPath) ?? string.Empty;

        var candidate = Path.Combine(directory, $"{baseName}.wav");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{baseName} ({index}).wav");
            index++;
        }

        return candidate;
    }

    internal static string SanitizeSongName(string? rawName)
    {
        var cleaned = new string((rawName ?? string.Empty)
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".song", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^".song".Length].Trim();

        return cleaned.Length == 0 ? "Song" : cleaned;
    }

    internal static SongDto ToDto(SongAsset song)
    {
        song.Normalize();
        return new SongDto(
            song.TempoBpm,
            song.StepsPerBeat,
            song.Channels.Select(channel => new SongChannelDto(
                channel.Name,
                channel.Waveform,
                channel.Duty,
                new AdsrDto(channel.Adsr.AttackSec, channel.Adsr.DecaySec, channel.Adsr.SustainLevel, channel.Adsr.ReleaseSec),
                new VibratoDto(channel.Vibrato.RateHz, channel.Vibrato.DepthSemitones),
                new ArpeggioDto(channel.Arpeggio.Intervals, channel.Arpeggio.RateHz),
                channel.Volume,
                channel.Pan,
                channel.Bus,
                channel.Effects.Select(ToSlotDto).ToList())).ToList(),
            song.Patterns.Select(pattern => new SongPatternDto(
                pattern.Name,
                pattern.LengthSteps,
                pattern.Steps.ToList())).ToList());
    }

    internal static SongAsset ToSongAsset(SongDto? songDto)
    {
        if (songDto is null)
            throw new ArgumentException("A song DTO is required.", nameof(songDto));

        var song = new SongAsset
        {
            TempoBpm = songDto.TempoBpm,
            StepsPerBeat = songDto.StepsPerBeat,
            Channels = songDto.Channels.Select(ToChannelModel).ToList(),
            Patterns = songDto.Patterns is null
                ? new List<SongPattern>()
                : songDto.Patterns.Select(pattern => new SongPattern
                {
                    Name = pattern?.Name ?? "Pattern",
                    LengthSteps = pattern?.LengthSteps ?? 16,
                    Steps = pattern?.Steps?.ToList() ?? new List<string>(),
                }).ToList(),
        };
        song.Normalize();
        return song;
    }

    private static SongChannel ToChannelModel(SongChannelDto? channelDto)
    {
        channelDto ??= new SongChannelDto("Channel", "Square", 0.5f, new AdsrDto(0.01f, 0.05f, 0.7f, 0.1f),
            new VibratoDto(0f, 0f), new ArpeggioDto(string.Empty, 16f), 1f, 0f, string.Empty,
            new List<EffectSlotDto>());

        return new SongChannel
        {
            Name = channelDto.Name ?? "Channel",
            Waveform = channelDto.Waveform ?? "Square",
            Duty = channelDto.Duty,
            Adsr = new AdsrSettings
            {
                AttackSec = channelDto.Adsr?.AttackSec ?? 0.01f,
                DecaySec = channelDto.Adsr?.DecaySec ?? 0.05f,
                SustainLevel = channelDto.Adsr?.SustainLevel ?? 0.7f,
                ReleaseSec = channelDto.Adsr?.ReleaseSec ?? 0.1f,
            },
            Vibrato = new VibratoSettings
            {
                RateHz = channelDto.Vibrato?.RateHz ?? 0f,
                DepthSemitones = channelDto.Vibrato?.DepthSemitones ?? 0f,
            },
            Arpeggio = new ArpeggioSettings
            {
                Intervals = channelDto.Arpeggio?.Intervals ?? string.Empty,
                RateHz = channelDto.Arpeggio?.RateHz ?? 16f,
            },
            Volume = channelDto.Volume,
            Pan = channelDto.Pan,
            Bus = channelDto.Bus ?? string.Empty,
            Effects = (channelDto.Effects ?? new List<EffectSlotDto>()).Select(ToSlotModel).ToList(),
        };
    }

    internal static EffectSlotDto ToSlotDto(AudioEffectSlot slot)
    {
        slot ??= new AudioEffectSlot();
        return new EffectSlotDto(
            slot.Type,
            slot.Mix,
            slot.TimeMs,
            slot.Feedback,
            slot.RateHz,
            slot.DepthMs,
            slot.CutoffHz,
            slot.Q,
            slot.Drive,
            slot.RoomSize,
            slot.Damp,
            slot.ThresholdDb,
            slot.Ratio,
            slot.AttackMs,
            slot.ReleaseMs,
            slot.MakeupDb);
    }

    internal static AudioEffectSlot ToSlotModel(EffectSlotDto? slotDto)
    {
        var slot = new AudioEffectSlot
        {
            Type = slotDto?.Type ?? "Delay",
            Mix = slotDto?.Mix ?? 1f,
            TimeMs = slotDto?.TimeMs ?? 250f,
            Feedback = slotDto?.Feedback ?? 0.35f,
            RateHz = slotDto?.RateHz ?? 1f,
            DepthMs = slotDto?.DepthMs ?? 3f,
            CutoffHz = slotDto?.CutoffHz ?? 8000f,
            Q = slotDto?.Q ?? 0.707f,
            Drive = slotDto?.Drive ?? 2f,
            RoomSize = slotDto?.RoomSize ?? 0.5f,
            Damp = slotDto?.Damp ?? 0.5f,
            ThresholdDb = slotDto?.ThresholdDb ?? -20f,
            Ratio = slotDto?.Ratio ?? 4f,
            AttackMs = slotDto?.AttackMs ?? 5f,
            ReleaseMs = slotDto?.ReleaseMs ?? 150f,
            MakeupDb = slotDto?.MakeupDb ?? 0f,
        };
        slot.Normalize();
        return slot;
    }
}

/// <summary>Result of <c>song.list</c>: the Audio assets root (project-relative) plus every <c>.song</c> under it.</summary>
public sealed record SongListDto(string AudioRoot, IReadOnlyList<SongSummaryDto> Songs);

/// <summary>Input of <c>song.save</c>: the song document plus where to write it.</summary>
public sealed class SaveSongRequest
{
    public SongDto? Song { get; set; }

    /// <summary>Project-relative target path (must end <c>.song</c>; omitted = new file from <see cref="Name"/> under the Audio assets root).</summary>
    public string? Path { get; set; }

    /// <summary>New-asset name (used only when <see cref="Path"/> is omitted).</summary>
    public string? Name { get; set; }
}

/// <summary>Input of <c>song.preview</c>: the inline song document or a saved song path.</summary>
public sealed class PreviewSongRequest
{
    public SongDto? Song { get; set; }

    public string? Path { get; set; }
}

/// <summary>Input of <c>song.export</c>: the song (inline or saved), its save location, and render options.</summary>
public sealed class ExportSongRequest
{
    public SongDto? Song { get; set; }

    /// <summary>Project-relative <c>.song</c> save path (the WAV lands beside it).</summary>
    public string? Path { get; set; }

    /// <summary>New-asset name (used only when <see cref="Path"/> is omitted).</summary>
    public string? Name { get; set; }

    /// <summary>Null renders the full mixdown; a value renders that single channel (clamped to the song's channels).</summary>
    public int? ChannelIndex { get; set; }

    /// <summary>Whole-arrangement repeats in the output (1..100; default 1).</summary>
    public int? LoopCount { get; set; }

    /// <summary>Output sample rate (8000..192000; default 48000).</summary>
    public int? SampleRate { get; set; }
}

/// <summary>One <c>.song</c> entry of <c>song.list</c>.</summary>
public sealed record SongSummaryDto(string Path, string Name);

/// <summary>Full song document crossing the command boundary (see <see cref="SongToolService"/>).</summary>
public sealed record SongDto(
    float TempoBpm,
    int StepsPerBeat,
    IReadOnlyList<SongChannelDto> Channels,
    IReadOnlyList<SongPatternDto> Patterns);

/// <summary>One song channel (synth voice config, mixer position, effect slots).</summary>
public sealed record SongChannelDto(
    string Name,
    string Waveform,
    float Duty,
    AdsrDto Adsr,
    VibratoDto Vibrato,
    ArpeggioDto Arpeggio,
    float Volume,
    float Pan,
    string Bus,
    IReadOnlyList<EffectSlotDto> Effects);

public sealed record AdsrDto(float AttackSec, float DecaySec, float SustainLevel, float ReleaseSec);

public sealed record VibratoDto(float RateHz, float DepthSemitones);

/// <summary>Tracker-style arpeggio: comma-separated semitone offsets ("0,4,7"; empty = off).</summary>
public sealed record ArpeggioDto(string Intervals, float RateHz);

/// <summary>One arrangement pattern: per-channel tracker step strings (index = channel index).</summary>
public sealed record SongPatternDto(string Name, int LengthSteps, IReadOnlyList<string> Steps);

/// <summary>Result of <c>song.preview</c>/<c>song.stopPreview</c>.</summary>
public sealed record SongPreviewDto(bool Playing, int Channels);

/// <summary>Result of <c>song.export</c>: the persisted song asset and WAV paths (project-relative) plus render options.</summary>
public sealed record SongExportDto(
    string SongPath,
    string WavPath,
    int SampleRate,
    int LoopCount,
    int? ChannelIndex);
