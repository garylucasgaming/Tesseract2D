using System.Text.Json;
using Editor.Backend.Audio;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class AudioCommandsTests : IDisposable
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
    private readonly AudioCommandsTests.FakeBank _bank = new();

    public AudioCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-audio-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _session.RequireActiveScene().Systems.GetSystem<AudioSystem>()!.Bank = _bank;

        _catalog = new CommandCatalog();
        AudioCommands.Register(_catalog, _session);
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

    [Fact]
    public async Task PreviewPlaysTheCommittedClipThroughTheSceneAudioSystem()
    {
        var entityId = AttachAudio("beep");
        var published = Subscribe();

        var result = await Dispatch("audio.preview", new { entityId });

        Assert.True(result.Success);
        Assert.Equal(entityId, result.Output.GetProperty("entityId").GetString());
        Assert.Equal("beep", result.Output.GetProperty("soundPath").GetString());
        Assert.True(result.Output.GetProperty("playing").GetBoolean());

        var playback = Assert.Single(_bank.Instances);
        Assert.Equal(1, playback.PlayCount);
        Assert.True(playback.IsPlaying);
        Assert.Empty(result.Events);
        Assert.Empty(published);
        AssertStateClean();
    }

    [Fact]
    public async Task StopPreviewReleasesThePreviewVoice()
    {
        var entityId = AttachAudio("beep");
        await Dispatch("audio.preview", new { entityId });
        var playback = Assert.Single(_bank.Instances);

        var result = await Dispatch("audio.stopPreview", new { });

        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("playing").GetBoolean());
        Assert.True(playback.Disposed);
        AssertStateClean();
    }

    [Fact]
    public async Task StopPreviewWithoutAnyPreviewIsANoOpSuccess()
    {
        var result = await Dispatch("audio.stopPreview", new { });

        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("playing").GetBoolean());
        Assert.Empty(_bank.Instances);
        AssertStateClean();
    }

    [Fact]
    public async Task PreviewWithoutSoundPathFailsCleanly()
    {
        var entityId = AttachAudio(string.Empty);

        var result = await Dispatch("audio.preview", new { entityId });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Empty(_bank.Instances);
        AssertStateClean();
    }

    [Fact]
    public async Task PreviewWithUnknownEntityOrMissingComponentFails()
    {
        var knownId = _session.GetHierarchy().Entities[0].Id;

        var unknownEntity = await Dispatch("audio.preview", new { entityId = "not-a-guid" });
        Assert.False(unknownEntity.Success);
        Assert.Equal(CommandErrors.CommandFailed, unknownEntity.Error);

        var missingComponent = await Dispatch("audio.preview", new { entityId = knownId });
        Assert.False(missingComponent.Success);
        Assert.Equal(CommandErrors.CommandFailed, missingComponent.Error);

        Assert.Empty(_bank.Instances);
        AssertStateClean();
    }

    [Fact]
    public async Task PreviewResolvesDerivedAudioComponentsByTypeName()
    {
        var entityId = _session.GetHierarchy().Entities[0].Id;
        _session.TryGetEntity(entityId, out var entity);
        entity!.AddComponent(new TestAudioComponent { SoundPath = "boom" });

        var result = await Dispatch(
            "audio.preview",
            new { entityId, componentTypeName = "TestAudioComponent" });

        Assert.True(result.Success);
        Assert.Equal("boom", result.Output.GetProperty("soundPath").GetString());
        var playback = Assert.Single(_bank.Instances);
        Assert.Equal(1, playback.PlayCount);
    }

    // --- Phase 2 mixing: the audio.buses dropdown source -------------------

    [Fact]
    public async Task BusesReturnsMasterFirstAndProjectMixerBuses()
    {
        var audioDir = Path.Combine(_root, "Content", "Assets", "Audio");
        Directory.CreateDirectory(audioDir);
        AudioMixerSerializer.Save(
            new Engine.Core.Runtime.AudioMixer(
            [
                new Engine.Core.Runtime.AudioBus("Music") { Gain = 0.5f },
                new Engine.Core.Runtime.AudioBus("SFX"),
            ]),
            Path.Combine(audioDir, "Mixer.mixer"));
        _session.ApplyProjectManifest(new ProjectManifest
        {
            AudioMixer = "Content/Assets/Audio/Mixer.mixer",
        });

        var result = await Dispatch("audio.buses", new { });

        Assert.True(result.Success);
        var buses = result.Output.GetProperty("buses").EnumerateArray()
            .Select(value => value.GetString()!)
            .ToList();
        Assert.Equal(new List<string> { "Master", "Music", "SFX" }, buses);
        AssertStateClean();
    }

    [Fact]
    public async Task BusesWithoutAMixerAssetFallsBackToMasterOnly()
    {
        _session.ApplyProjectManifest(new ProjectManifest());

        var result = await Dispatch("audio.buses", new { });

        Assert.True(result.Success);
        var buses = result.Output.GetProperty("buses").EnumerateArray()
            .Select(value => value.GetString()!)
            .ToList();
        Assert.Equal(new List<string> { "Master" }, buses);
        AssertStateClean();
    }

    [Fact]
    public async Task BusesWithAMissingMixerFileFallsBackToMasterOnly()
    {
        _session.ApplyProjectManifest(new ProjectManifest
        {
            AudioMixer = "Content/Assets/Audio/Gone.mixer",
        });

        var result = await Dispatch("audio.buses", new { });

        Assert.True(result.Success);
        var buses = result.Output.GetProperty("buses").EnumerateArray()
            .Select(value => value.GetString()!)
            .ToList();
        Assert.Equal(new List<string> { "Master" }, buses);
        AssertStateClean();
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

    private string AttachAudio(string soundPath)
    {
        var entityId = _session.GetHierarchy().Entities[0].Id;
        _session.TryGetEntity(entityId, out var entity);
        entity!.AddComponent(new AudioComponent { SoundPath = soundPath });
        return entityId;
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

    private sealed class FakePlayback : Engine.Core.Runtime.IAudioPlayback
    {
        public float Volume { get; set; }
        public float Pitch { get; set; }
        public float Pan { get; set; }
        public bool IsLooping { get; set; }
        public bool IsPlaying { get; private set; }
        public bool Disposed { get; private set; }
        public int PlayCount { get; private set; }

        public void Play()
        {
            PlayCount++;
            IsPlaying = true;
        }

        public void Stop() => IsPlaying = false;

        public void Dispose()
        {
            Disposed = true;
            IsPlaying = false;
        }
    }

    private sealed class FakeBank : Engine.Core.Runtime.IAudioClipBank
    {
        public List<FakePlayback> Instances { get; } = new();

        public Engine.Core.Runtime.IAudioPlayback CreateInstance(string assetKey)
        {
            var playback = new FakePlayback();
            Instances.Add(playback);
            return playback;
        }
    }
}

/// <summary>Stands in for a user-defined AudioComponent subclass; resolver target.</summary>
public sealed class TestAudioComponent : AudioComponent
{
}
