using System.Text.Json;
using Editor.Backend.Audio;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class MixerCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";
    private const string MixerPath = "Content/Assets/Audio/Mixer.mixer";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public MixerCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-mixer-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        MixerCommands.Register(_catalog, new MixerToolService(_session));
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

    // --- load ---------------------------------------------------------------

    [Fact]
    public async Task LoadWithoutAMixerAssetReturnsTheImplicitMaster()
    {
        _session.ApplyProjectManifest(new ProjectManifest());

        var result = await Dispatch("mixer.load", new { });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("path").ValueKind == JsonValueKind.Null);
        var buses = result.Output.GetProperty("buses");
        Assert.Equal(1, buses.GetArrayLength());
        Assert.Equal("Master", buses[0].GetProperty("name").GetString());
        Assert.Equal(1f, buses[0].GetProperty("gain").GetSingle());
        Assert.False(buses[0].GetProperty("mute").GetBoolean());
        Assert.False(buses[0].GetProperty("solo").GetBoolean());
        AssertStateClean();
    }

    [Fact]
    public async Task LoadReadsTheProjectMixerAsset()
    {
        SaveMixerFile(MixerPath, "Music", 0.5f);
        _session.ApplyProjectManifest(new ProjectManifest { AudioMixer = MixerPath });

        var result = await Dispatch("mixer.load", new { });

        Assert.True(result.Success);
        Assert.Equal(MixerPath, result.Output.GetProperty("path").GetString());
        var buses = result.Output.GetProperty("buses");
        Assert.Equal(2, buses.GetArrayLength());
        Assert.Equal("Master", buses[0].GetProperty("name").GetString());
        Assert.Equal("Music", buses[1].GetProperty("name").GetString());
        Assert.Equal(0.5f, buses[1].GetProperty("gain").GetSingle());
        AssertStateClean();
    }

    [Fact]
    public async Task LoadWithAMissingMixerFileFallsBackToMaster()
    {
        _session.ApplyProjectManifest(new ProjectManifest { AudioMixer = "Content/Assets/Audio/Gone.mixer" });

        var result = await Dispatch("mixer.load", new { });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("path").ValueKind == JsonValueKind.Null);
        Assert.Equal(1, result.Output.GetProperty("buses").GetArrayLength());
        AssertStateClean();
    }

    // --- save ---------------------------------------------------------------

    [Fact]
    public async Task SaveRoundTripsBusesEffectsSendsAndSidechain()
    {
        SaveMixerFile(MixerPath, "Music", 0.5f);
        _session.ApplyProjectManifest(new ProjectManifest { AudioMixer = MixerPath });

        // Malformed tool payload: absurd gain, two slots (one with an unknown
        // type), an out-of-range send level, and an absurd sidechain ratio.
        const string mixerJson = """
            {
              "path": "Content/Assets/Audio/Mixer.mixer",
              "buses": [
                { "name": "Master", "gain": 1, "mute": false, "solo": false,
                  "effects": [], "sends": [],
                  "sidechain": { "source": "", "thresholdDb": -20, "ratio": 4, "attackMs": 5, "releaseMs": 150 } },
                { "name": "Music", "gain": 99, "mute": true, "solo": true,
                  "effects": [
                    { "type": "Echo", "mix": 2, "timeMs": -50 },
                    { "type": "Autotune", "mix": 1 }
                  ],
                  "sends": [ { "target": "Master", "level": 9 } ],
                  "sidechain": { "source": "SFX", "thresholdDb": -99, "ratio": 100, "attackMs": 0.001, "releaseMs": 99999 } }
              ]
            }
            """;
        using var mixer = JsonDocument.Parse(mixerJson);

        var published = Subscribe();
        var result = await Dispatch("mixer.save", new { mixer = mixer.RootElement });

        Assert.True(result.Success);
        Assert.Equal(MixerPath, result.Output.GetProperty("path").GetString());
        var savedBuses = result.Output.GetProperty("buses");
        Assert.Equal(2, savedBuses.GetArrayLength());

        var music = savedBuses[1];
        Assert.Equal(4f, music.GetProperty("gain").GetSingle());
        Assert.True(music.GetProperty("mute").GetBoolean());
        Assert.True(music.GetProperty("solo").GetBoolean());

        // The unknown slot is dropped, the known one survives clamped.
        var effects = music.GetProperty("effects");
        Assert.Equal(1, effects.GetArrayLength());
        Assert.Equal("Delay", effects[0].GetProperty("type").GetString());
        Assert.Equal(1f, effects[0].GetProperty("mix").GetSingle());
        Assert.Equal(1f, effects[0].GetProperty("timeMs").GetSingle());

        var sends = music.GetProperty("sends");
        Assert.Equal(1, sends.GetArrayLength());
        Assert.Equal(1f, sends[0].GetProperty("level").GetSingle());

        var sidechain = music.GetProperty("sidechain");
        Assert.Equal("SFX", sidechain.GetProperty("source").GetString());
        Assert.Equal(-60f, sidechain.GetProperty("thresholdDb").GetSingle());
        Assert.Equal(20f, sidechain.GetProperty("ratio").GetSingle());
        Assert.Equal(0.1f, sidechain.GetProperty("attackMs").GetSingle());
        Assert.Equal(2000f, sidechain.GetProperty("releaseMs").GetSingle());

        // One ProjectFilesChanged event was emitted for the save.
        Assert.Single(published.Where(e => e.Type == EditorEventTypes.ProjectFilesChanged));
        AssertStateClean();
    }

    [Fact]
    public async Task SaveThenLoadReturnsTheNormalizedMixer()
    {
        SaveMixerFile(MixerPath, "Music", 0.5f);
        _session.ApplyProjectManifest(new ProjectManifest { AudioMixer = MixerPath });
        var loaded = await Dispatch("mixer.load", new { });
        await Dispatch("mixer.save", new { mixer = loaded.Output });

        var reloaded = await Dispatch("mixer.load", new { });

        Assert.True(reloaded.Success);
        Assert.Equal(MixerPath, reloaded.Output.GetProperty("path").GetString());
        Assert.Equal(
            loaded.Output.GetProperty("buses").GetRawText(),
            reloaded.Output.GetProperty("buses").GetRawText());
        AssertStateClean();
    }

    [Fact]
    public async Task SaveCreatesANewMixerAndUpdatesTheManifest()
    {
        _session.ApplyProjectManifest(new ProjectManifest());
        const string mixerJson = """
            {
              "buses": [
                { "name": "Master", "gain": 1, "mute": false, "solo": false,
                  "effects": [], "sends": [],
                  "sidechain": { "source": "", "thresholdDb": -20, "ratio": 4, "attackMs": 5, "releaseMs": 150 } },
                { "name": "Music", "gain": 0.8, "mute": false, "solo": false,
                  "effects": [], "sends": [],
                  "sidechain": { "source": "", "thresholdDb": -20, "ratio": 4, "attackMs": 5, "releaseMs": 150 } }
              ]
            }
            """;
        using var mixer = JsonDocument.Parse(mixerJson);

        var result = await Dispatch("mixer.save", new
        {
            mixer = mixer.RootElement,
            path = "Content/Assets/Audio/Music.mixer",
        });

        Assert.True(result.Success);
        Assert.Equal("Content/Assets/Audio/Music.mixer", result.Output.GetProperty("path").GetString());
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Audio", "Music.mixer")));
        Assert.Equal("Content/Assets/Audio/Music.mixer", _session.RequireProjectManifest().AudioMixer);
        AssertStateClean();
    }

    [Fact]
    public async Task SaveRejectsPathsOutsideTheProjectRoot()
    {
        _session.ApplyProjectManifest(new ProjectManifest());

        var result = await Dispatch("mixer.save", new
        {
            mixer = new
            {
                buses = new[]
                {
                    new
                    {
                        name = "Master",
                        gain = 1f,
                        mute = false,
                        solo = false,
                        effects = Array.Empty<object>(),
                        sends = Array.Empty<object>(),
                        sidechain = new { source = string.Empty, thresholdDb = -20f, ratio = 4f, attackMs = 5f, releaseMs = 150f },
                    },
                },
            },
            path = "../evil.mixer",
        });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(string.Empty, _session.RequireProjectManifest().AudioMixer);
        AssertStateClean();
    }

    // --- helpers --------------------------------------------------------------

    private void SaveMixerFile(string relativePath, string extraBusName, float extraBusGain)
    {
        var mixer = new AudioMixer(
        [
            new AudioBus(extraBusName) { Gain = extraBusGain },
        ]);
        AudioMixerSerializer.Save(
            mixer,
            Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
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
}
