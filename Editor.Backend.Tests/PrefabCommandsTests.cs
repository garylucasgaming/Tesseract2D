using System.Text.Json;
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

public sealed class PrefabCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";
    private const string PrefabsRelativeRoot = "Content/Assets/Prefabs";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public PrefabCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-prefab-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        PrefabCommands.Register(_catalog, _session);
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
    public async Task CreateWritesPrefabUnderPrefabsFolderLinksRootAndMarksDirty()
    {
        var published = Subscribe();
        var rootId = _session.GetHierarchy().Entities[0].Id;

        var result = await Dispatch("prefab.create", new { entityId = rootId });

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Prefabs", "ARoot.prefab")));
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.DirtyStateChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.DirtyStateChanged },
            published.Select(e => e.Type));
        Assert.All(result.Events, e => Assert.Equal("prefab.create", e.Source));

        var hierarchy = _session.GetHierarchy();
        var root = hierarchy.Entities.Single(entity => entity.Id == rootId);
        Assert.Contains("PrefabInstanceComponent", root.ComponentTypeNames);
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task CreateDefaultsToEntityNameAndSuffixesCollisions()
    {
        var rootId = _session.GetHierarchy().Entities[0].Id;

        await Dispatch("prefab.create", new { entityId = rootId });
        await Dispatch("prefab.create", new { entityId = rootId });

        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Prefabs", "ARoot.prefab")));
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Prefabs", "ARoot (2).prefab")));
    }

    [Fact]
    public async Task CreateAcceptsExplicitNameAndSanitizesInvalidCharacters()
    {
        var rootId = _session.GetHierarchy().Entities[0].Id;

        var result = await Dispatch("prefab.create", new { entityId = rootId, name = "My<Prefab>" });

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Prefabs", "My_Prefab_.prefab")));
    }

    [Fact]
    public async Task ListStartsEmptyAndReturnsCreatedPrefabsWithStoredNameAndId()
    {
        var empty = await Dispatch("prefab.list", new { });
        Assert.True(empty.Success);
        Assert.Empty(empty.Output.GetProperty("prefabs").EnumerateArray());
        Assert.Empty(empty.Events);

        var rootId = _session.GetHierarchy().Entities[0].Id;
        await Dispatch("prefab.create", new { entityId = rootId });

        var result = await Dispatch("prefab.list", new { });
        Assert.True(result.Success);
        var prefab = Assert.Single(result.Output.GetProperty("prefabs").EnumerateArray());
        Assert.Equal($"{PrefabsRelativeRoot}/ARoot.prefab", prefab.GetProperty("path").GetString());
        Assert.Equal("ARoot", prefab.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(prefab.GetProperty("prefabId").GetString()));
        Assert.Equal(JsonValueKind.Null, prefab.GetProperty("error").ValueKind);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task ReExportKeepsTheExistingPrefabId()
    {
        var rootId = _session.GetHierarchy().Entities[0].Id;
        await Dispatch("prefab.create", new { entityId = rootId });
        var first = await Dispatch("prefab.list", new { });
        var firstId = first.Output.GetProperty("prefabs").EnumerateArray().First()
            .GetProperty("prefabId").GetString();

        await Dispatch("prefab.create", new { entityId = rootId, name = "Second" });
        var second = await Dispatch("prefab.list", new { });
        var secondPrefabs = second.Output.GetProperty("prefabs").EnumerateArray().ToArray();

        Assert.Equal(2, secondPrefabs.Length);
        Assert.All(
            secondPrefabs,
            prefab => Assert.Equal(firstId, prefab.GetProperty("prefabId").GetString()));
    }

    [Fact]
    public async Task InstantiateSpawnsFreshSubtreeSelectsRootAndMarksDirty()
    {
        var rootId = _session.GetHierarchy().Entities[0].Id;
        await Dispatch("prefab.create", new { entityId = rootId });
        _dirtyState.MarkClean("test");

        var result = await Dispatch(
            "prefab.instantiate",
            new { path = $"{PrefabsRelativeRoot}/ARoot.prefab" });

        Assert.True(result.Success);
        var hierarchy = _session.GetHierarchy();
        Assert.Equal(5, hierarchy.Entities.Count);

        var spawnedRoot = Assert.Single(hierarchy.Entities, entity => entity.Id == hierarchy.SelectedId);
        Assert.Equal("ARoot", spawnedRoot.Name);
        Assert.Contains("PrefabInstanceComponent", spawnedRoot.ComponentTypeNames);
        Assert.True(_dirtyState.IsDirty);
        Assert.NotEqual(rootId, spawnedRoot.Id);
    }

    [Fact]
    public async Task InstantiateUnderParentAttachesSpawnedRootToTheParent()
    {
        var rootId = _session.GetHierarchy().Entities[0].Id;
        await Dispatch("prefab.create", new { entityId = rootId });
        var parentId = _session.GetHierarchy().Entities[2].Id;

        var result = await Dispatch(
            "prefab.instantiate",
            new { path = $"{PrefabsRelativeRoot}/ARoot.prefab", parentId });

        Assert.True(result.Success);
        var hierarchy = _session.GetHierarchy();
        var spawnedRoot = Assert.Single(hierarchy.Entities, entity => entity.Id == hierarchy.SelectedId);
        Assert.Equal(parentId, spawnedRoot.ParentId);
    }

    [Fact]
    public async Task InstantiateRejectsMissingAndEscapingPathsWithoutMutating()
    {
        var published = Subscribe();

        var missing = await Dispatch(
            "prefab.instantiate",
            new { path = $"{PrefabsRelativeRoot}/Missing.prefab" });
        Assert.False(missing.Success);
        Assert.Equal(CommandErrors.CommandFailed, missing.Error);

        var escaping = await Dispatch(
            "prefab.instantiate",
            new { path = "../../Outside.prefab" });
        Assert.False(escaping.Success);
        Assert.Equal(CommandErrors.CommandFailed, escaping.Error);

        Assert.Equal(
            new[] { EditorEventTypes.CommandFailed, EditorEventTypes.CommandFailed },
            published.Select(e => e.Type));
        Assert.Equal(3, _session.GetHierarchy().Entities.Count);
        AssertStateClean();
    }

    [Fact]
    public async Task CreateWithUnknownEntityFailsWithoutWriting()
    {
        var published = Subscribe();

        var result = await Dispatch("prefab.create", new { entityId = "not-a-guid" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(e => e.Type));
        Assert.False(Directory.Exists(Path.Combine(_root, "Content", "Assets", "Prefabs")));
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
        var root = scene.Spawn("ARoot", 0f, 0f);
        var child = scene.Spawn("AChild", 1f, 1f);
        child.SetParent(root);
        scene.Spawn("BRoot", 2f, 2f);

        var fullPath = Path.Combine(_root, Level1Path.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
