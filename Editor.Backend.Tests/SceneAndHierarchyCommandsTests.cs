using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class SceneAndHierarchyCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";
    private const string Level2Path = "Content/Assets/Scenes/Level2.scene";
    private const string MissingPath = "Content/Assets/Scenes/Missing.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public SceneAndHierarchyCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-scene-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene(Level1Path, "Level1");
        SaveTestScene(Level2Path, "Level2");

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings, inputSourceFactory: null, _dirtyState);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        SceneCommands.Register(_catalog, _session);
        HierarchyCommands.Register(_catalog, _session);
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
    public async Task DescribeReportsAllFiveCommandsWithExactEmittedEventsAndMetadata()
    {
        var result = await Dispatch("command.describe", new { });

        Assert.True(result.Success);
        var descriptions = result.Output.EnumerateArray()
            .Where(entry => !DispatcherCoreCommands.IsCoreCommandId(entry.GetProperty("id").GetString()!))
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Equal(
            new[] { "hierarchy.refresh", "scene.activate", "scene.create", "scene.list", "scene.reload", "scene.save", "selection.set" },
            descriptions.Keys.OrderBy(id => id, StringComparer.Ordinal));

        AssertDescription(descriptions["scene.list"], Array.Empty<string>(), new[] { "scene:read" }, Array.Empty<string>());
        AssertDescription(
            descriptions["scene.reload"],
            new[] { EditorEventTypes.ActiveSceneChanged, EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            new[] { "scene:write" },
            Array.Empty<string>());
        AssertDescription(
            descriptions["scene.activate"],
            new[] { EditorEventTypes.ActiveSceneChanged, EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            new[] { "scene:write" },
            new[] { "scenePath" });
        AssertDescription(descriptions["scene.save"], Array.Empty<string>(), new[] { "scene:write" }, Array.Empty<string>());
        AssertDescription(
            descriptions["hierarchy.refresh"],
            new[] { EditorEventTypes.SceneHierarchyChanged },
            new[] { "scene:read", "selection:read" },
            Array.Empty<string>());
        AssertDescription(
            descriptions["selection.set"],
            new[] { EditorEventTypes.SelectionChanged },
            new[] { "selection:write" },
            new[] { "id" });
    }

    [Fact]
    public async Task SceneListReturnsRootPathActiveSceneAndBothSceneSummaries()
    {
        var published = Subscribe();

        var result = await Dispatch("scene.list", new { });

        Assert.True(result.Success);
        Assert.Empty(result.Events);
        Assert.Empty(published);
        Assert.Equal(_root, result.Output.GetProperty("rootPath").GetString());
        Assert.Equal(Level1Path, result.Output.GetProperty("activeScenePath").GetString());
        var scenes = result.Output.GetProperty("scenes").EnumerateArray()
            .Select(scene => new SceneSummaryDto(
                scene.GetProperty("name").GetString()!,
                scene.GetProperty("path").GetString()!))
            .ToArray();
        Assert.Equal(
            new[] { new SceneSummaryDto("Level1", Level1Path), new SceneSummaryDto("Level2", Level2Path) },
            scenes);
        AssertStateClean();
    }

    [Fact]
    public async Task SceneActivateSwitchesSceneReturnsDtoAndPublishesEachDeclaredEventOnce()
    {
        var published = Subscribe();

        var result = await Dispatch("scene.activate", new { scenePath = Level2Path });

        Assert.True(result.Success);
        Assert.Equal(_root, result.Output.GetProperty("rootPath").GetString());
        Assert.Equal(Level2Path, result.Output.GetProperty("scenePath").GetString());
        Assert.Equal("Level2", result.Output.GetProperty("sceneName").GetString());
        Assert.Equal(
            new[] { EditorEventTypes.ActiveSceneChanged, EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.ActiveSceneChanged, EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            published.Select(e => e.Type));
        Assert.All(result.Events, e => Assert.Equal("scene.activate", e.Source));
        Assert.Equal(Level2Path, _session.GetHierarchy().ScenePath);
        AssertStateClean();
    }

    [Fact]
    public async Task SceneReloadRedispatchesActivateOnTheActiveSceneAndEmitsItsEvents()
    {
        var published = Subscribe();
        await Dispatch("scene.activate", new { scenePath = Level2Path });
        published.Clear();

        var result = await Dispatch("scene.reload", new { });

        Assert.True(result.Success);
        Assert.Equal(Level2Path, result.Output.GetProperty("scenePath").GetString());
        Assert.Equal(
            new[] { EditorEventTypes.ActiveSceneChanged, EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.ActiveSceneChanged, EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            published.Select(e => e.Type));
        Assert.All(result.Events, e => Assert.Equal("scene.reload", e.Source));
        Assert.Equal(Level2Path, _session.GetHierarchy().ScenePath);
        AssertStateClean();
    }

    [Fact]
    public async Task SceneReloadWithoutActiveSceneFailsWithCommandFailed()
    {
        var settings = new UserSettingsService(Path.Combine(_root, "empty-settings.json"));
        var dirtyState = new DirtyState(_eventBus);
        var session = new EditorSceneSession(settings, inputSourceFactory: null, dirtyState);
        var catalog = new CommandCatalog();
        SceneCommands.Register(catalog, session);
        var dispatcher = new CommandDispatcher(catalog, _eventBus, dirtyState, new UndoStack());
        var published = Subscribe();

        var result = await dispatcher.DispatchAsync(new CommandRequest("scene.reload", JsonSerializer.SerializeToElement(new { })));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, result.Events.Select(e => e.Type));
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(e => e.Type));
    }

    [Fact]
    public async Task SceneReloadDiscardsUnsavedEditorState()
    {
        // In-memory-only mutation, never scene.save'd.
        _session.AddEntity("Unsaved", null);
        Assert.Contains("Unsaved", _session.GetHierarchy().Entities.Select(e => e.Name));
        var published = Subscribe();

        var result = await Dispatch("scene.reload", new { });

        Assert.True(result.Success);
        // The on-disk file (ARoot/AChild/BRoot from SaveTestScene) was reloaded,
        // so the unsaved entity is gone.
        var names = _session.GetHierarchy().Entities.Select(e => e.Name).ToArray();
        Assert.DoesNotContain("Unsaved", names);
        Assert.Equal(new[] { "ARoot", "AChild", "BRoot" }, names);
        AssertStateClean();
    }

    [Fact]
    public async Task SceneActivateUnknownPathFailsWithoutSuccessEventsOrStateChange()
    {
        var published = Subscribe();
        _session.SetSelection(_session.GetHierarchy().Entities[0].Id);

        var result = await Dispatch("scene.activate", new { scenePath = MissingPath });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, result.Events.Select(e => e.Type));
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(e => e.Type));
        var hierarchy = _session.GetHierarchy();
        Assert.Equal(Level1Path, hierarchy.ScenePath);
        Assert.NotNull(_session.GetSelection().Id);
        AssertStateClean();
    }

    [Fact]
    public async Task HierarchyRefreshReturnsEntitiesEmitsHierarchyChangedAndLeavesStateClean()
    {
        var published = Subscribe();

        var result = await Dispatch("hierarchy.refresh", new { });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("isLoaded").GetBoolean());
        Assert.Equal(Level1Path, result.Output.GetProperty("scenePath").GetString());
        Assert.Equal(
            new[] { "ARoot", "AChild", "BRoot" },
            result.Output.GetProperty("entities").EnumerateArray()
                .Select(entity => entity.GetProperty("name").GetString())
                .ToArray());
        Assert.Equal(new[] { EditorEventTypes.SceneHierarchyChanged }, result.Events.Select(e => e.Type));
        Assert.Equal(new[] { EditorEventTypes.SceneHierarchyChanged }, published.Select(e => e.Type));
        AssertStateClean();
    }

    [Fact]
    public async Task SelectionSetAcceptsRealIdAndClearsForNullOrWhitespace()
    {
        var published = Subscribe();
        var id = _session.GetHierarchy().Entities[0].Id;

        var selected = await Dispatch("selection.set", new { id });
        Assert.True(selected.Success);
        Assert.Equal(id, selected.Output.GetProperty("id").GetString());
        Assert.Equal(new[] { EditorEventTypes.SelectionChanged }, selected.Events.Select(e => e.Type));
        Assert.Equal(id, _session.GetSelection().Id);

        var cleared = await Dispatch("selection.set", new { id = (string?)null });
        Assert.True(cleared.Success);
        Assert.Equal(JsonValueKind.Null, cleared.Output.GetProperty("id").ValueKind);
        Assert.Null(_session.GetSelection().Id);

        var whitespace = await Dispatch("selection.set", new { id = "   " });
        Assert.True(whitespace.Success);
        Assert.Null(_session.GetSelection().Id);

        Assert.Equal(Enumerable.Repeat(EditorEventTypes.SelectionChanged, 3), published.Select(e => e.Type));
        AssertStateClean();
    }

    [Fact]
    public async Task SelectionSetUnknownIdFailsWithoutChangingSelection()
    {
        var published = Subscribe();
        var id = _session.GetHierarchy().Entities[0].Id;
        _session.SetSelection(id);

        var result = await Dispatch("selection.set", new { id = "not-a-registered-entity" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, result.Events.Select(e => e.Type));
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(e => e.Type));
        Assert.Equal(id, _session.GetSelection().Id);
        AssertStateClean();
    }

    [Fact]
    public async Task SceneSaveWritesTheCanonicalSceneFileAndClearsDirtyState()
    {
        _session.AddEntity("Extra", null);
        _dirtyState.MarkDirty("test");
        var fullPath = Path.Combine(_root, Level1Path.Replace('/', Path.DirectorySeparatorChar));
        var before = File.ReadAllText(fullPath);

        var result = await Dispatch("scene.save", new { });

        Assert.True(result.Success);
        Assert.Equal(Level1Path, result.Output.GetProperty("scenePath").GetString());
        Assert.Equal("Level1", result.Output.GetProperty("sceneName").GetString());
        Assert.Empty(result.Events);
        AssertStateClean();

        var after = File.ReadAllText(fullPath);
        Assert.NotEqual(before, after);
        Assert.Contains("Extra", after);
    }

    private static void AssertDescription(
        JsonElement description,
        string[] expectedEvents,
        string[] expectedPermissions,
        string[] expectedRequired)
    {
        Assert.False(description.GetProperty("undoable").GetBoolean());
        Assert.False(description.GetProperty("mutatesScene").GetBoolean());
        Assert.Equal(expectedEvents, description.GetProperty("emits").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(expectedPermissions, description.GetProperty("permissions").EnumerateArray().Select(e => e.GetString()).ToArray());
        using var schema = JsonDocument.Parse(description.GetProperty("inputSchema").GetString()!);
        var required = schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(expectedRequired, required);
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
            new[] { Level1Path, Level2Path },
            new[] { "Desktop" });

    private void SaveTestScene(string relativePath, string sceneName)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = sceneName };
        var root = scene.Spawn("ARoot", 0f, 0f);
        var child = scene.Spawn("AChild", 1f, 1f);
        child.SetParent(root);
        scene.Spawn("BRoot", 2f, 2f);

        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
