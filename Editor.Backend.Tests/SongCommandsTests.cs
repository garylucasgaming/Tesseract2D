using System.Linq;
using System.Text.Json;
using Editor.Backend.Audio;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class SongCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;
    private readonly SongToolService _service;

    public SongCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-song-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        _service = new SongToolService(_session);
        SongCommands.Register(_catalog, _service);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // --- lifecycle: create / save / open / list ----------------------------

    [Fact]
    public async Task CreateReturnsTheDefaultSong()
    {
        var result = await Dispatch("song.create", new { });

        Assert.True(result.Success);
        Assert.Equal(120f, result.Output.GetProperty("tempoBpm").GetSingle());
        Assert.Equal(4, result.Output.GetProperty("stepsPerBeat").GetInt32());
        Assert.Equal(16, result.Output.GetProperty("channels").GetArrayLength());
        var patterns = result.Output.GetProperty("patterns");
        Assert.Equal(1, patterns.GetArrayLength());
        Assert.Equal(16, patterns[0].GetProperty("lengthSteps").GetInt32());
        Assert.Equal(0, patterns[0].GetProperty("steps").GetArrayLength());
        AssertStateClean();
    }

    [Fact]
    public async Task SaveThenOpenRoundTripsTheSong()
    {
        var created = await Dispatch("song.create", new { });
        var published = Subscribe();

        var saved = await Dispatch("song.save", new { song = created.Output, name = "Theme" });

        Assert.True(saved.Success);
        Assert.Equal("Content/Assets/Audio/Theme.song", saved.Output.GetProperty("path").GetString());
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Audio", "Theme.song")));
        Assert.Single(published.Where(e => e.Type == EditorEventTypes.ProjectFilesChanged));

        var opened = await Dispatch("song.open", new { path = "Content/Assets/Audio/Theme.song" });
        Assert.True(opened.Success);
        Assert.Equal(created.Output.GetProperty("tempoBpm").GetSingle(), opened.Output.GetProperty("tempoBpm").GetSingle());
        Assert.Equal(
            created.Output.GetProperty("channels").GetArrayLength(),
            opened.Output.GetProperty("channels").GetArrayLength());
        Assert.Equal(
            created.Output.GetProperty("patterns").GetRawText(),
            opened.Output.GetProperty("patterns").GetRawText());
        AssertStateClean();
    }

    [Fact]
    public async Task SaveWithoutNameOrPathFails()
    {
        var created = await Dispatch("song.create", new { });

        var result = await Dispatch("song.save", new { song = created.Output });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        AssertStateClean();
    }

    [Fact]
    public async Task SaveRejectsPathsOutsideTheProjectRoot()
    {
        var created = await Dispatch("song.create", new { });

        var result = await Dispatch("song.save", new { song = created.Output, path = "../evil.song" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        AssertStateClean();
    }

    [Fact]
    public async Task OpenFailsForMissingSongs()
    {
        var result = await Dispatch("song.open", new { path = "Content/Assets/Audio/Gone.song" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        AssertStateClean();
    }

    [Fact]
    public async Task ListFindsSavedSongsUnderTheAudioRoot()
    {
        await SaveDefaultSong("Theme");

        var result = await Dispatch("song.list", new { });

        Assert.True(result.Success);
        Assert.Equal("Content/Assets/Audio", result.Output.GetProperty("audioRoot").GetString());
        var songs = result.Output.GetProperty("songs");
        Assert.Equal(1, songs.GetArrayLength());
        Assert.Equal("Content/Assets/Audio/Theme.song", songs[0].GetProperty("path").GetString());
        Assert.Equal("Theme", songs[0].GetProperty("name").GetString());
        AssertStateClean();
    }

    [Fact]
    public async Task SaveClampsMalformedPayloadsAtTheDtoBoundary()
    {
        // Raw malformed JSON, exactly what a broken tool payload looks like:
        // out-of-range values, 20 channels, and an alias effect type.
        const string malformedSongJson = """
            {
              "tempoBpm": 5000,
              "stepsPerBeat": 0,
              "channels": [
                {
                  "name": "Loud",
                  "waveform": "Triangle",
                  "duty": 9,
                  "adsr": { "attackSec": 999, "decaySec": -5, "sustainLevel": 42, "releaseSec": -1 },
                  "vibrato": { "rateHz": 999, "depthSemitones": -7 },
                  "arpeggio": { "intervals": "0,99", "rateHz": 999 },
                  "volume": 42,
                  "pan": -9,
                  "bus": "Master",
                  "effects": [
                    { "type": "Echo", "mix": 9, "timeMs": -50, "feedback": 9, "rateHz": 0,
                      "depthMs": 99, "cutoffHz": 999999, "q": -3, "drive": 0, "roomSize": 9,
                      "damp": -9, "thresholdDb": 9, "ratio": 0, "attackMs": 0, "releaseMs": 0,
                      "makeupDb": 99 }
                  ]
                }
              ],
              "patterns": [
                { "name": "Overlong", "lengthSteps": 9999, "steps": ["C-4:9999", "junk-token"] }
              ]
            }
            """;
        using var malformedSong = JsonDocument.Parse(malformedSongJson);

        var saved = await Dispatch("song.save", new { song = malformedSong.RootElement, name = "Clamped" });
        Assert.True(saved.Success);

        var opened = await Dispatch("song.open", new { path = saved.Output.GetProperty("path").GetString()! });
        Assert.True(opened.Success);
        Assert.Equal(400f, opened.Output.GetProperty("tempoBpm").GetSingle());
        Assert.Equal(1, opened.Output.GetProperty("stepsPerBeat").GetInt32());
        // The malformed payload's 1 channel stays 1 (no phantom channels added),
        // while every value is clamped into the schema range.
        Assert.Equal(1, opened.Output.GetProperty("channels").GetArrayLength());

        var channel = opened.Output.GetProperty("channels")[0];
        Assert.Equal(2f, channel.GetProperty("volume").GetSingle());
        Assert.Equal(-1f, channel.GetProperty("pan").GetSingle());
        Assert.Equal(0.99f, channel.GetProperty("duty").GetSingle());
        var effects = channel.GetProperty("effects");
        Assert.Equal(1, effects.GetArrayLength());
        Assert.Equal("Delay", effects[0].GetProperty("type").GetString());
        Assert.Equal(1f, effects[0].GetProperty("timeMs").GetSingle());

        var pattern = opened.Output.GetProperty("patterns")[0];
        Assert.Equal(256, pattern.GetProperty("lengthSteps").GetInt32());
        AssertStateClean();
    }

    // --- preview ------------------------------------------------------------

    [Fact]
    public async Task PreviewPlaysThroughTheSceneAudioSystem_AndStopReleasesIt()
    {
        EnableSoftwareBackend();
        var audioSystem = _session.RequireActiveScene().Systems.GetSystem<AudioSystem>()!;

        var result = await Dispatch("song.preview", new { song = PreviewSongDto() });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("playing").GetBoolean());
        Assert.Equal(1, result.Output.GetProperty("channels").GetInt32());

        // The playing flag only flips when the graph drains its command queue.
        var graph = Assert.IsType<SoftwareAudioClipBank>(audioSystem.Bank).Graph;
        graph.RenderInto(new float[AudioGraph.FramesPerBuffer * 2], AudioGraph.FramesPerBuffer);
        Assert.True(audioSystem.IsSongPreviewPlaying);

        var stopped = await Dispatch("song.stopPreview", new { });
        Assert.True(stopped.Success);
        Assert.False(stopped.Output.GetProperty("playing").GetBoolean());
        Assert.False(audioSystem.IsSongPreviewPlaying);
        AssertStateClean();
    }

    [Fact]
    public async Task PreviewWithoutTheSoftwareBackendFailsCleanly()
    {
        var result = await Dispatch("song.preview", new { song = PreviewSongDto() });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        AssertStateClean();
    }

    [Fact]
    public async Task PreviewFailsForASongWithoutPatterns()
    {
        EnableSoftwareBackend();
        var song = new SongAsset();
        song.Normalize();

        var result = await Dispatch("song.preview", new { song = SongToolService.ToDto(song) });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        AssertStateClean();
    }

    [Fact]
    public async Task StopPreviewWithoutAnyPreviewIsANoOpSuccess()
    {
        EnableSoftwareBackend();

        var result = await Dispatch("song.stopPreview", new { });

        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("playing").GetBoolean());
        AssertStateClean();
    }

    // --- export -------------------------------------------------------------

    [Fact]
    public async Task ExportWritesTheSongAndWavBesideIt()
    {
        var result = await Dispatch("song.export", new { song = NoteSongDto(), name = "Exported" });

        Assert.True(result.Success);
        Assert.Equal("Content/Assets/Audio/Exported.song", result.Output.GetProperty("songPath").GetString());
        Assert.Equal("Content/Assets/Audio/Exported.wav", result.Output.GetProperty("wavPath").GetString());
        Assert.Equal(48000, result.Output.GetProperty("sampleRate").GetInt32());
        Assert.Equal(1, result.Output.GetProperty("loopCount").GetInt32());
        Assert.True(result.Output.GetProperty("channelIndex").ValueKind == JsonValueKind.Null);

        var wavPath = Path.Combine(_root, "Content", "Assets", "Audio", "Exported.wav");
        Assert.True(File.Exists(wavPath));
        Assert.True(new FileInfo(wavPath).Length > 44, "WAV export wrote no PCM data.");

        // Export registers nothing unexpected: the manifest asset registry and
        // the song-list scan are untouched except for the ordinary .song file.
        var manifest = new ProjectManifest();
        _session.ApplyProjectManifest(manifest);
        Assert.Empty(_session.RequireProjectManifest().AssetRegistry);

        var list = await Dispatch("song.list", new { });
        Assert.Equal(1, list.Output.GetProperty("songs").GetArrayLength());
        AssertStateClean();
    }

    [Fact]
    public async Task ExportSupportsSingleChannelAndClampsOptions()
    {
        var result = await Dispatch("song.export", new
        {
            song = NoteSongDto(),
            name = "Single",
            channelIndex = 99,
            loopCount = 500,
            sampleRate = 5,
        });

        Assert.True(result.Success);
        Assert.Equal(0, result.Output.GetProperty("channelIndex").GetInt32());
        Assert.Equal(100, result.Output.GetProperty("loopCount").GetInt32());
        Assert.Equal(8000, result.Output.GetProperty("sampleRate").GetInt32());
        Assert.True(File.Exists(Path.Combine(
            _root, "Content", "Assets", "Audio", "Single.wav")));
        AssertStateClean();
    }

    [Fact]
    public async Task ExportPersistsTheSongItExports()
    {
        await SaveDefaultSong("Persisted");

        var result = await Dispatch("song.export", new { path = "Content/Assets/Audio/Persisted.song" });

        Assert.True(result.Success);
        Assert.Equal("Content/Assets/Audio/Persisted.song", result.Output.GetProperty("songPath").GetString());
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Audio", "Persisted.wav")));
        AssertStateClean();
    }

    // --- helpers --------------------------------------------------------------

    /// <summary>
    /// Opts the scene's AudioSystem into the software mixing backend with a
    /// recording sink factory (no device, no output thread — the test pumps
    /// <c>RenderInto</c> synchronously).
    /// </summary>
    private void EnableSoftwareBackend()
    {
        _session.ApplyProjectManifest(new ProjectManifest
        {
            AudioSoftwareMixing = true,
        });
        var audioSystem = _session.RequireActiveScene().Systems.GetSystem<AudioSystem>()!;
        audioSystem.SoftwareClipSource = new FakeClipSource();
        audioSystem.SoftwareSinkFactory = () => new FakeSink();
    }

    /// <summary>One channel (default Square voice) and one 16-step pattern with one C-4 note.</summary>
    private JsonElement PreviewSongDto()
    {
        var song = new SongAsset
        {
            TempoBpm = 120f,
            StepsPerBeat = 4,
            Channels = { new SongChannel() },
        };
        song.Patterns.Add(new SongPattern { LengthSteps = 16, Steps = { "C-4:4" } });
        return JsonSerializer.SerializeToElement(
            SongToolService.ToDto(song),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    private JsonElement NoteSongDto() => PreviewSongDto();

    private async Task SaveDefaultSong(string name)
    {
        var created = await Dispatch("song.create", new { });
        var saved = await Dispatch("song.save", new { song = created.Output, name });
        Assert.True(saved.Success);
    }

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private void AssertStateClean()
    {
        Assert.False(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            Level1Path,
            new[] { Level1Path },
            new[] { "Desktop" });

    private void SaveTestScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Level1" };
        scene.Spawn("ARoot", 0f, 0f);

        var fullPath = Path.Combine(_root, Level1Path.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }

    private sealed class FakeClipSource : IAudioClipSource
    {
        public AudioClipData? Load(string assetKey) => null;
    }

    private sealed class FakeSink : IAudioOutputSink
    {
        public bool Disposed { get; private set; }

        public int SampleRate => AudioGraph.SampleRate;

        public int Channels => AudioGraph.Channels;

        public int PendingBuffers => 0;

        public void Submit(ReadOnlySpan<float> interleavedStereo)
        {
        }

        public void Dispose() => Disposed = true;
    }
}
