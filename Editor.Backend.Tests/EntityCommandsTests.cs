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

/// <summary>
/// Real-command coverage for hierarchy editing. The tests exercise the same
/// CommandCatalog/CommandDispatcher path as the Photino host and inspect the live
/// engine objects only through EditorSceneSession's explicit resolvers.
/// </summary>
public sealed class EntityCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public EntityCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-entity-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        HierarchyCommands.Register(_catalog, _session);
        EntityCommands.Register(_catalog, _session);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        _session.Clear();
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
    public async Task EntityAddCreatesGameObjectWithTransformComponentAndSelectsIt()
    {
        var published = Subscribe();

        var result = await Dispatch("entity.add", new { name = "Spawned", parentId = (string?)null });

        Assert.True(result.Success);
        var id = result.Output.GetProperty("selectedId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Contains(result.Output.GetProperty("entities").EnumerateArray(),
            entity => entity.GetProperty("name").GetString() == "Spawned" &&
                      entity.GetProperty("componentTypeNames").EnumerateArray()
                          .Any(component => component.GetString() == "TransformComponent"));
        Assert.True(_session.TryGetEntity(id!, out var entity));
        Assert.NotNull(entity!.GetComponent<TransformComponent>());
        Assert.Equal(id, _session.GetSelection().Id);
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            DeclaredEvents(result));
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            published.Where(e => e.Type != EditorEventTypes.DirtyStateChanged).Select(e => e.Type));
        Assert.All(result.Events.Where(e => e.Type != EditorEventTypes.DirtyStateChanged),
            e => Assert.Equal("entity.add", e.Source));
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task EntityDeleteRejectsMissingIdAndDoesNotExposeComponentRemoval()
    {
        var published = Subscribe();
        var missing = await Dispatch("entity.delete", new { id = "not-a-registered-entity" });

        Assert.False(missing.Success);
        Assert.Equal(CommandErrors.CommandFailed, missing.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, missing.Events.Select(e => e.Type));
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, published.Select(e => e.Type));
        Assert.False(_dirtyState.IsDirty);

        var descriptions = await Describe();
        Assert.DoesNotContain("component.delete", descriptions.Keys);
        Assert.DoesNotContain(descriptions.Keys, id => id.Contains("component", StringComparison.OrdinalIgnoreCase) &&
                                                       id.Contains("delete", StringComparison.OrdinalIgnoreCase));
        var deleteSchema = descriptions["entity.delete"].GetProperty("inputSchema").GetString()!;
        Assert.DoesNotContain("component", deleteSchema, StringComparison.OrdinalIgnoreCase);

        var targetId = _session.GetHierarchy().Entities.Single(entity => entity.Name == "BRoot").Id;
        Assert.True(_session.TryGetEntity(targetId, out var removed));
        var mandatory = removed!.GetComponent<TransformComponent>();
        Assert.NotNull(mandatory);

        var deleted = await Dispatch("entity.delete", new { id = targetId });

        Assert.True(deleted.Success);
        Assert.False(_session.TryGetEntity(targetId, out _));
        Assert.Same(mandatory, removed.GetComponent<TransformComponent>());
        Assert.True(removed.Components.ContainsKey(typeof(TransformComponent)));
        Assert.Null(_session.GetSelection().Id);
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            DeclaredEvents(deleted));
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task EntityDeleteCascadesToChildrenLikeWinForms()
    {
        var hierarchy = _session.GetHierarchy();
        var parentId = hierarchy.Entities.Single(entity => entity.Name == "ARoot").Id;
        var childId = hierarchy.Entities.Single(entity => entity.Name == "AChild").Id;

        var result = await Dispatch("entity.delete", new { id = parentId });

        Assert.True(result.Success);
        Assert.False(_session.TryGetEntity(parentId, out _));
        Assert.False(_session.TryGetEntity(childId, out _));
        Assert.DoesNotContain(result.Output.GetProperty("entities").EnumerateArray(),
            entity => entity.GetProperty("id").GetString() == childId);
    }

    [Fact]
    public async Task EntityReparentPreservesWorldTransformUsingEngineOffsetBehavior()
    {
        var hierarchy = _session.GetHierarchy();
        var childId = hierarchy.Entities.Single(entity => entity.Name == "AChild").Id;
        var parentId = hierarchy.Entities.Single(entity => entity.Name == "BRoot").Id;
        Assert.True(_session.TryGetEntity(childId, out var child));
        Assert.True(_session.TryGetEntity(parentId, out var parent));
        var childTransform = child!.GetComponent<TransformComponent>()!;
        var parentTransform = parent!.GetComponent<TransformComponent>()!;

        childTransform.WorldPosition = new Microsoft.Xna.Framework.Vector2(10f, 20f);

        var result = await Dispatch("entity.reparent", new { id = childId, parentId });

        Assert.True(result.Success);
        Assert.Equal(10f, childTransform.X);
        Assert.Equal(20f, childTransform.Y);
        Assert.Equal(10f - parentTransform.X, childTransform.XOffset);
        Assert.Equal(20f - parentTransform.Y, childTransform.YOffset);
        Assert.Equal(Guid.Parse(childId), parent!.Children.Single().Id);
        var updated = _session.GetHierarchy().Entities.Single(entity => entity.Id == childId);
        Assert.Equal(parentId, updated.ParentId);
        Assert.Equal(new[] { EditorEventTypes.SceneHierarchyChanged }, DeclaredEvents(result));
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task EntityReparentToRootClearsParentWithoutTouchingOffsets()
    {
        var hierarchy = _session.GetHierarchy();
        var childId = hierarchy.Entities.Single(entity => entity.Name == "AChild").Id;
        Assert.True(_session.TryGetEntity(childId, out var child));
        var transform = child!.GetComponent<TransformComponent>()!;
        var offsets = (transform.XOffset, transform.YOffset);

        var result = await Dispatch("entity.reparent", new { id = childId, parentId = (string?)null });

        Assert.True(result.Success);
        Assert.Null(child.Parent);
        Assert.Equal(Guid.Empty, child.ParentId);
        Assert.Equal(offsets, (transform.XOffset, transform.YOffset));
        Assert.Null(_session.GetHierarchy().Entities.Single(entity => entity.Id == childId).ParentId);
    }

    [Fact]
    public async Task EntityReparentRejectsSelfAndDescendantTargetsWithoutMutation()
    {
        var hierarchy = _session.GetHierarchy();
        var rootId = hierarchy.Entities.Single(entity => entity.Name == "ARoot").Id;
        var childId = hierarchy.Entities.Single(entity => entity.Name == "AChild").Id;
        var published = Subscribe();

        var self = await Dispatch("entity.reparent", new { id = childId, parentId = childId });
        var cycle = await Dispatch("entity.reparent", new { id = rootId, parentId = childId });

        Assert.False(self.Success);
        Assert.False(cycle.Success);
        Assert.Equal(CommandErrors.CommandFailed, self.Error);
        Assert.Equal(CommandErrors.CommandFailed, cycle.Error);
        Assert.Equal(
            Enumerable.Repeat(EditorEventTypes.CommandFailed, 2),
            published.Select(e => e.Type));
        Assert.Null(_session.GetHierarchy().Entities.Single(entity => entity.Id == rootId).ParentId);
        Assert.Equal(rootId, _session.GetHierarchy().Entities.Single(entity => entity.Id == childId).ParentId);
        Assert.False(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task EntityRenameEmitsHierarchyChangedAndRejectsBlankNames()
    {
        var published = Subscribe();
        var id = _session.GetHierarchy().Entities.Single(entity => entity.Name == "ARoot").Id;

        var renamed = await Dispatch("entity.rename", new { id, name = "  Renamed Root  " });

        Assert.True(renamed.Success);
        Assert.Equal("Renamed Root", _session.GetHierarchy().Entities.Single(entity => entity.Id == id).Name);
        Assert.Equal(new[] { EditorEventTypes.SceneHierarchyChanged }, DeclaredEvents(renamed));
        Assert.Equal(new[] { EditorEventTypes.SceneHierarchyChanged },
            published.Where(e => e.Type != EditorEventTypes.DirtyStateChanged).Select(e => e.Type));
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);

        var blank = await Dispatch("entity.rename", new { id, name = "   " });

        Assert.False(blank.Success);
        Assert.Equal(CommandErrors.CommandFailed, blank.Error);
        Assert.Equal("Renamed Root", _session.GetHierarchy().Entities.Single(entity => entity.Id == id).Name);
    }

    [Fact]
    public async Task EntityCommandMetadataDeclaresHonestInputsEventsPermissionsAndMutation()
    {
        var descriptions = await Describe();

        AssertDescription(
            descriptions["entity.add"],
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            new[] { "scene:write", "selection:write" },
            new[] { "name" },
            mutatesScene: true);
        AssertDescription(
            descriptions["entity.delete"],
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            new[] { "scene:write", "selection:write" },
            new[] { "id" },
            mutatesScene: true);
        AssertDescription(
            descriptions["entity.reparent"],
            new[] { EditorEventTypes.SceneHierarchyChanged },
            new[] { "scene:write" },
            new[] { "id", "parentId" },
            mutatesScene: true);
        AssertDescription(
            descriptions["entity.rename"],
            new[] { EditorEventTypes.SceneHierarchyChanged },
            new[] { "scene:write" },
            new[] { "id", "name" },
            mutatesScene: true);

        var selection = descriptions["selection.set"];
        Assert.False(selection.GetProperty("mutatesScene").GetBoolean());
    }

    // DirtyStateChanged is generated by the dispatcher when MutatesScene is true.
    // Metadata declares only the integration events that describe the edit; the
    // dirty notification is an orthogonal dispatcher side effect.
    private static IEnumerable<string> DeclaredEvents(CommandResult result)
        => result.Events
            .Where(e => e.Type != EditorEventTypes.DirtyStateChanged)
            .Select(e => e.Type);

    private static void AssertDescription(
        JsonElement description,
        string[] expectedEvents,
        string[] expectedPermissions,
        string[] expectedRequired,
        bool mutatesScene)
    {
        Assert.Equal(expectedEvents, description.GetProperty("emits").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(expectedPermissions, description.GetProperty("permissions").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(mutatesScene, description.GetProperty("mutatesScene").GetBoolean());
        Assert.False(description.GetProperty("undoable").GetBoolean());
        Assert.True(description.GetProperty("available").GetBoolean());
        using var schema = JsonDocument.Parse(description.GetProperty("inputSchema").GetString()!);
        Assert.Equal(expectedRequired, schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    private async Task<Dictionary<string, JsonElement>> Describe()
    {
        var result = await Dispatch("command.describe", new { });
        Assert.True(result.Success);
        return result.Output.EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, StringComparer.Ordinal);
    }

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" });

    private void SaveTestScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        var root = scene.Spawn("ARoot", 0f, 0f);
        var child = scene.Spawn("AChild", 1f, 1f);
        child.SetParent(root);
        scene.Spawn("BRoot", 2f, 2f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
