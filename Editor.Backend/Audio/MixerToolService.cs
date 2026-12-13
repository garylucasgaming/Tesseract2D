using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Editor.Backend.Scenes;
using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Editor.Backend.Audio;

/// <summary>
/// Backs the mixer editor UI (Phase 4b / the deferred 3b panel): loads and
/// saves the project's <c>.mixer</c> asset (ProjectManifest.AudioMixer) and
/// round-trips buses — gain/mute/solo, effect slots, aux sends, sidechain —
/// through normalized <see cref="AudioMixer"/> models so malformed tool
/// payloads cannot corrupt the YAML (the model clamps, dedupes, drops unknown
/// slots, and guarantees Master first).
/// </summary>
public sealed class MixerToolService
{
    /// <summary>Default save path (project-relative) for a project with no mixer asset yet.</summary>
    private const string DefaultMixerPath = "Content/Assets/Audio/Mixer.mixer";

    private readonly EditorSceneSession _session;

    public MixerToolService(EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>
    /// Loads the project's mixer asset. A project without one (or with a
    /// missing/unreadable file) gets the implicit Master-only mixer DTO with
    /// <c>path: null</c>, exactly like the engine's fallback.
    /// </summary>
    public MixerDto Load()
    {
        var manifest = _session.RequireProjectManifest();
        var mixerPath = manifest.AudioMixer;
        if (!string.IsNullOrWhiteSpace(mixerPath))
        {
            var absolutePath = Path.Combine(
                _session.RequireProjectRootPath(),
                mixerPath.Replace('/', Path.DirectorySeparatorChar));
            var mixer = AudioMixerSerializer.Load(absolutePath);
            if (mixer is not null)
                return ToDto(mixerPath, mixer);
        }

        return ToDto(null, AudioMixer.CreateDefault());
    }

    /// <summary>
    /// Saves the request's mixer. The target is <c>request.Path</c> when given,
    /// else the DTO's loaded path, else the project's manifest reference, else
    /// <see cref="DefaultMixerPath"/>. When the saved path differs from the
    /// manifest reference, the manifest is updated and persisted so the next
    /// scene load resolves the new asset.
    /// </summary>
    public MixerSaveDto Save(SaveMixerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var mixer = BuildMixer(request.Mixer);

        var relativePath = request.Path is not null
            ? ToRelativePath(ResolveMixerFile(request.Path))
            : request.Mixer?.Path is { } dtoPath
                ? dtoPath
                : _session.RequireProjectManifest().AudioMixer is { } manifestPath && manifestPath.Length > 0
                    ? manifestPath
                    : DefaultMixerPath;

        var absolutePath = Path.Combine(
            _session.RequireProjectRootPath(),
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        AudioMixerSerializer.Save(mixer, absolutePath);

        var manifest = _session.RequireProjectManifest();
        if (!string.Equals(manifest.AudioMixer, relativePath, StringComparison.OrdinalIgnoreCase))
        {
            manifest.AudioMixer = relativePath;
            _session.ApplyProjectManifest(manifest);
            _session.SaveProjectManifest();
        }

        return new MixerSaveDto(relativePath, ToBusDtos(mixer));
    }

    private AudioMixer BuildMixer(MixerDto? mixerDto)
    {
        if (mixerDto?.Buses is null)
            throw new ArgumentException("A mixer DTO with a bus list is required.", nameof(mixerDto));

        // The AudioMixer constructor normalizes everything: clamps gain and
        // sidechain fields, dedupes bus names, drops empty/self sends and
        // unknown effect slots, and guarantees exactly one Master bus first.
        return new AudioMixer(mixerDto.Buses.Select(ToBusModel));
    }

    private string ResolveMixerFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A mixer path is required.", nameof(relativePath));

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".mixer", StringComparison.OrdinalIgnoreCase))
            normalized += ".mixer";

        var root = Path.GetFullPath(_session.RequireProjectRootPath());
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Mixer path '{relativePath}' resolves outside the project root.");

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        return fullPath;
    }

    private string ToRelativePath(string absolutePath)
        => Path.GetRelativePath(_session.RequireProjectRootPath(), absolutePath).Replace('\\', '/');

    internal static MixerDto ToDto(string? path, AudioMixer mixer)
        => new(path, ToBusDtos(mixer));

    internal static IReadOnlyList<BusDto> ToBusDtos(AudioMixer mixer)
        => mixer.Buses.Select(bus => new BusDto(
            bus.Name,
            bus.Gain,
            bus.Mute,
            bus.Solo,
            bus.Effects.Select(slot => new EffectSlotDto(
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
                slot.MakeupDb)).ToList(),
            bus.Sends.Select(send => new BusSendDto(send.Target, send.Level)).ToList(),
            new BusSidechainDto(
                bus.SidechainSource,
                bus.SidechainThresholdDb,
                bus.SidechainRatio,
                bus.SidechainAttackMs,
                bus.SidechainReleaseMs))).ToList();

    private static AudioBus ToBusModel(BusDto? busDto)
    {
        busDto ??= new BusDto(AudioMixer.MasterBusName, 1f, false, false,
            new List<EffectSlotDto>(), new List<BusSendDto>(), new BusSidechainDto(string.Empty, -20f, 4f, 5f, 150f));

        return new AudioBus(busDto.Name ?? AudioMixer.MasterBusName)
        {
            Gain = busDto.Gain,
            Mute = busDto.Mute,
            Solo = busDto.Solo,
            Effects = (busDto.Effects ?? new List<EffectSlotDto>()).Select(slot => new AudioEffectSlot
            {
                Type = slot?.Type ?? "Delay",
                Mix = slot?.Mix ?? 1f,
                TimeMs = slot?.TimeMs ?? 250f,
                Feedback = slot?.Feedback ?? 0.35f,
                RateHz = slot?.RateHz ?? 1f,
                DepthMs = slot?.DepthMs ?? 3f,
                CutoffHz = slot?.CutoffHz ?? 8000f,
                Q = slot?.Q ?? 0.707f,
                Drive = slot?.Drive ?? 2f,
                RoomSize = slot?.RoomSize ?? 0.5f,
                Damp = slot?.Damp ?? 0.5f,
                ThresholdDb = slot?.ThresholdDb ?? -20f,
                Ratio = slot?.Ratio ?? 4f,
                AttackMs = slot?.AttackMs ?? 5f,
                ReleaseMs = slot?.ReleaseMs ?? 150f,
                MakeupDb = slot?.MakeupDb ?? 0f,
            }).ToList(),
            Sends = (busDto.Sends ?? new List<BusSendDto>()).Select(send => new AudioBusSend
            {
                Target = send?.Target ?? string.Empty,
                Level = send?.Level ?? 1f,
            }).ToList(),
            SidechainSource = busDto.Sidechain?.Source ?? string.Empty,
            SidechainThresholdDb = busDto.Sidechain?.ThresholdDb ?? -20f,
            SidechainRatio = busDto.Sidechain?.Ratio ?? 4f,
            SidechainAttackMs = busDto.Sidechain?.AttackMs ?? 5f,
            SidechainReleaseMs = busDto.Sidechain?.ReleaseMs ?? 150f,
        };
    }
}

/// <summary>Full mixer document crossing the command boundary: its manifest path (null = none/implicit Master) plus buses.</summary>
public sealed record MixerDto(string? Path, IReadOnlyList<BusDto> Buses);

/// <summary>One mixer bus: gain/mute/solo, effect slots, aux sends, and sidechain ducking fields.</summary>
public sealed record BusDto(
    string Name,
    float Gain,
    bool Mute,
    bool Solo,
    IReadOnlyList<EffectSlotDto> Effects,
    IReadOnlyList<BusSendDto> Sends,
    BusSidechainDto Sidechain);

/// <summary>Result of <c>mixer.save</c>: the saved project-relative <c>.mixer</c> path plus the normalized buses.</summary>
public sealed record MixerSaveDto(string Path, IReadOnlyList<BusDto> Buses);

/// <summary>Input of <c>mixer.save</c>: the mixer document plus an optional save-path override.</summary>
public sealed class SaveMixerRequest
{
    public MixerDto? Mixer { get; set; }

    /// <summary>Project-relative target path; omitted saves to the loaded/manifest/default path.</summary>
    public string? Path { get; set; }
}
