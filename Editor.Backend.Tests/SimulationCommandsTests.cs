using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class SimulationCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";

    private static readonly JsonSerializerOptions DtoOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirty;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public SimulationCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-simulation-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        var settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirty = new DirtyState(_eventBus);
        _session = CreateSession(settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        SimulationCommands.Register(_catalog, _session);
        TransformCommands.Register(_catalog, _session);
        _dispatcher = new CommandDispatcher(
            _catalog,
            _eventBus,
            _dirty,
            new UndoStack());
    }

    public void Dispose()
    {
        _session.Clear();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task PlaySavesCanonicalSceneAndMarksClean()
    {
        SetTransformX("Player", 42f);
        var before = File.ReadAllText(CanonicalSceneFullPath);
        _dirty.MarkDirty("test.edit");
        var published = Subscribe();

        var result = await Dispatch("simulation.play");

        Assert.True(result.Success);
        var state = ReadState(result.Output);
        Assert.Equal(SimulationModes.Playing, state.Mode);
        Assert.Equal(Level1Path, state.ActiveScenePath);
        Assert.Equal(Level1Path, state.SnapshotPath);
        Assert.NotEqual(before, File.ReadAllText(CanonicalSceneFullPath));
        Assert.Equal(42f, ReadSceneTransformX(CanonicalSceneFullPath));
        Assert.False(_dirty.IsDirty);
        Assert.Equal(SimulationModes.Playing, _session.GetSimulationState().Mode);
        Assert.Equal(
            new[] { EditorEventTypes.SimulationStateChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.DirtyStateChanged, EditorEventTypes.SimulationStateChanged },
            published.Select(e => e.Type));
    }

    [Fact]
    public async Task PlayFromPausedSavesPausedEditsToCanonicalScene()
    {
        var firstPlay = await Dispatch("simulation.play");
        Assert.True(firstPlay.Success);
        var pause = await Dispatch("simulation.pause");
        Assert.True(pause.Success);
        var beforeResume = File.ReadAllText(CanonicalSceneFullPath);

        SetTransformX("Player", 99f);
        _dirty.MarkDirty("test.paused-edit");

        var result = await Dispatch("simulation.play");

        Assert.True(result.Success);
        Assert.Equal(SimulationModes.Playing, ReadState(result.Output).Mode);
        Assert.NotEqual(beforeResume, File.ReadAllText(CanonicalSceneFullPath));
        Assert.Equal(99f, ReadSceneTransformX(CanonicalSceneFullPath));
        Assert.False(_dirty.IsDirty);
    }

    [Fact]
    public async Task StopReloadsCanonicalSceneAndDiscardsPlayEdits()
    {
        SetTransformX("Player", 42f);
        var playResult = await Dispatch("simulation.play");
        Assert.True(playResult.Success);
        Assert.Equal(42f, ReadSceneTransformX(CanonicalSceneFullPath));

        // Replace the saved baseline after Play so Stop cannot pass by replaying a
        // project-local simulation snapshot.
        SaveTestScene(7f);
        SetTransformX("Player", 99f);
        Assert.Equal(99f, ReadLiveTransformX("Player"));
        var published = Subscribe();

        var result = await Dispatch("simulation.stop");

        Assert.True(result.Success);
        var stopped = ReadState(result.Output);
        Assert.Equal(SimulationModes.Editor, stopped.Mode);
        Assert.Equal(Level1Path, stopped.ActiveScenePath);
        Assert.Null(stopped.SnapshotPath);
        Assert.Equal(7f, ReadLiveTransformX("Player"));
        Assert.Equal(stopped, _session.GetSimulationState());
        Assert.Equal(
            new[] { EditorEventTypes.SimulationStateChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.SimulationStateChanged },
            published.Select(e => e.Type));
    }

    [Fact]
    public async Task PlayAndStopDoNotWriteSimulationSnapshotFile()
    {
        var snapshotFullPath = Path.Combine(_root, "Temp", "SimulationSnapshot.scene");
        Assert.False(File.Exists(snapshotFullPath));

        var play = await Dispatch("simulation.play");

        Assert.True(play.Success);
        Assert.Equal(Level1Path, ReadState(play.Output).SnapshotPath);
        Assert.False(File.Exists(snapshotFullPath));

        var stop = await Dispatch("simulation.stop");

        Assert.True(stop.Success);
        Assert.False(File.Exists(snapshotFullPath));
    }

    [Fact]
    public async Task PauseKeepsSnapshotAndOnlyChangesMode()
    {
        var playResult = await Dispatch("simulation.play");
        Assert.True(playResult.Success);
        var playing = ReadState(playResult.Output);
        Assert.Equal(Level1Path, playing.SnapshotPath);
        var published = Subscribe();

        var result = await Dispatch("simulation.pause");

        Assert.True(result.Success);
        var paused = ReadState(result.Output);
        Assert.Equal(SimulationModes.Paused, paused.Mode);
        Assert.Equal(playing.ActiveScenePath, paused.ActiveScenePath);
        Assert.Equal(playing.SnapshotPath, paused.SnapshotPath);
        Assert.Equal(paused, _session.GetSimulationState());
        Assert.Equal(
            new[] { EditorEventTypes.SimulationStateChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.SimulationStateChanged },
            published.Select(e => e.Type));
    }

    [Fact]
    public async Task FailedStopActivationDoesNotClearCurrentSceneOrSnapshot()
    {
        var playResult = await Dispatch("simulation.play");
        Assert.True(playResult.Success);
        var playing = ReadState(playResult.Output);
        var entityId = _session.GetHierarchy().Entities.Single(entity => entity.Name == "Player").Id;
        File.Delete(CanonicalSceneFullPath);
        var published = Subscribe();

        var result = await Dispatch("simulation.stop");

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(
            new[] { EditorEventTypes.CommandFailed },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.CommandFailed },
            published.Select(e => e.Type));
        Assert.Equal(playing, _session.GetSimulationState());
        Assert.Equal(Level1Path, _session.GetHierarchy().ScenePath);
        Assert.True(_session.TryGetComponent(entityId, "TransformComponent", out var component));
        Assert.NotNull(component);
    }

    private EditorSceneSession CreateSession(UserSettingsService settings)
        => new(settings, dirty: _dirty);

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private Task<CommandResult> Dispatch(string id)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(new { })));

    private static SimulationStateDto ReadState(JsonElement output)
        => output.Deserialize<SimulationStateDto>(DtoOptions)
           ?? throw new InvalidOperationException("Simulation output was empty.");

    private string CanonicalSceneFullPath
        => Path.Combine(_root, Level1Path.Replace('/', Path.DirectorySeparatorChar));

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            Level1Path,
            new[] { Level1Path },
            new[] { "Desktop" });

    private void SaveTestScene(float x = 0f)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Level1" };
        scene.Spawn("Player", x, 0f);
        var fullPath = CanonicalSceneFullPath;
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }

    private void SetTransformX(string entityName, float value)
    {
        var id = _session.GetHierarchy().Entities.Single(entity => entity.Name == entityName).Id;
        Assert.True(_session.TryGetComponent(id, "TransformComponent", out var component));
        ((TransformComponent)component!).X = value;
    }

    private float ReadLiveTransformX(string entityName)
    {
        var id = _session.GetHierarchy().Entities.Single(entity => entity.Name == entityName).Id;
        Assert.True(_session.TryGetComponent(id, "TransformComponent", out var component));
        return ((TransformComponent)component!).X;
    }

    private float ReadSceneTransformX(string fullPath)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = SceneSerializer.LoadScene(fullPath, context: context, session: session);
        var player = scene.Entities.GetSerializableEntities()
            .Single(entity => entity is not null && entity.Name == "Player")
            ?? throw new InvalidOperationException("Saved scene did not contain Player.");
        return player.GetComponent<TransformComponent>()?.X
            ?? throw new InvalidOperationException("Saved scene Player had no TransformComponent.");
    }
}
