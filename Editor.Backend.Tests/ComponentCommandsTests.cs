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
/// Real-command coverage for attaching and detaching components through the
/// same catalog/dispatcher path used by the Photino inspector.
/// </summary>
public sealed class ComponentCommandsTests : IDisposable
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

    public ComponentCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-component-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        ComponentCommands.Register(_catalog, _session);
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
    public async Task ComponentTypesListExposesConcreteEditableComponentsAndExcludesTransform()
    {
        var result = await Dispatch("component.types.list", new { });

        Assert.True(result.Success);
        var types = result.Output.GetProperty("types").EnumerateArray()
            .Select(type => new
            {
                Name = type.GetProperty("name").GetString(),
                FullName = type.GetProperty("fullName").GetString(),
            })
            .ToList();
        Assert.Contains(types, type => type.Name == nameof(DataLinkComponent) &&
            type.FullName == typeof(DataLinkComponent).FullName);
        Assert.DoesNotContain(types, type => type.Name == nameof(TransformComponent));
        Assert.DoesNotContain(types, type => type.Name == nameof(Engine.Core.ECS.GameComponent));
        Assert.All(types, type => Assert.False(string.IsNullOrWhiteSpace(type.FullName)));
        Assert.Equal(types.Select(type => type.Name).OrderBy(name => name, StringComparer.Ordinal),
            types.Select(type => type.Name));
        Assert.False(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task ComponentAddAttachesComponentAndReturnsUpdatedHierarchy()
    {
        var entityId = EntityId("ARoot");
        var published = Subscribe();

        var result = await Dispatch("component.add", new
        {
            entityId,
            componentType = nameof(DataLinkComponent),
        });

        Assert.True(result.Success);
        Assert.Equal(entityId, result.Output.GetProperty("selectedId").GetString());
        Assert.Contains(result.Output.GetProperty("entities").EnumerateArray().Single(entity => entity.GetProperty("id").GetString() == entityId)
            .GetProperty("componentTypeNames").EnumerateArray(),
            component => component.GetString() == nameof(DataLinkComponent));
        Assert.True(_session.TryGetComponent(entityId, nameof(DataLinkComponent), out var component));
        Assert.IsType<DataLinkComponent>(component);
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            DeclaredEvents(result));
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            published.Where(e => e.Type != EditorEventTypes.DirtyStateChanged).Select(e => e.Type));
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task ComponentAddRejectsUnknownTypeDuplicateAndMissingEntityWithoutMutation()
    {
        var entityId = EntityId("ARoot");
        var published = Subscribe();

        var unknownType = await Dispatch("component.add", new { entityId, componentType = "DefinitelyNotAComponent" });
        var added = await Dispatch("component.add", new { entityId, componentType = nameof(DataLinkComponent) });
        var duplicate = await Dispatch("component.add", new { entityId, componentType = nameof(DataLinkComponent) });
        var missingEntity = await Dispatch("component.add", new { entityId = "missing", componentType = nameof(DataLinkComponent) });

        Assert.False(unknownType.Success);
        Assert.True(added.Success);
        Assert.False(duplicate.Success);
        Assert.False(missingEntity.Success);
        Assert.Equal(CommandErrors.CommandFailed, unknownType.Error);
        Assert.Equal(CommandErrors.CommandFailed, duplicate.Error);
        Assert.Equal(CommandErrors.CommandFailed, missingEntity.Error);
        Assert.Equal(
            Enumerable.Repeat(EditorEventTypes.CommandFailed, 3),
            published.Where(e => e.Type == EditorEventTypes.CommandFailed).Select(e => e.Type));
        Assert.True(_session.TryGetEntity(entityId, out var entity));
        Assert.Single(entity!.Components.Values, component => component is DataLinkComponent);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task ComponentRemoveDetachesComponentAndKeepsTransform()
    {
        var entityId = EntityId("ARoot");
        var add = await Dispatch("component.add", new { entityId, componentType = nameof(DataLinkComponent) });
        Assert.True(add.Success);
        var published = Subscribe();

        var result = await Dispatch("component.remove", new
        {
            entityId,
            componentType = nameof(DataLinkComponent),
        });

        Assert.True(result.Success);
        Assert.False(_session.TryGetComponent(entityId, nameof(DataLinkComponent), out _));
        Assert.True(_session.TryGetComponent(entityId, nameof(TransformComponent), out var transform));
        Assert.IsType<TransformComponent>(transform);
        Assert.Contains(result.Output.GetProperty("entities").EnumerateArray().Single(entity => entity.GetProperty("id").GetString() == entityId)
            .GetProperty("componentTypeNames").EnumerateArray(),
            component => component.GetString() == nameof(TransformComponent));
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            DeclaredEvents(result));
        Assert.Equal(
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            published.Where(e => e.Type != EditorEventTypes.DirtyStateChanged).Select(e => e.Type));
        Assert.True(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task ComponentRemoveRejectsTransformMissingEntityAndAbsentComponentWithoutMutation()
    {
        var entityId = EntityId("ARoot");
        var published = Subscribe();

        var transform = await Dispatch("component.remove", new { entityId, componentType = nameof(TransformComponent) });
        var missingEntity = await Dispatch("component.remove", new { entityId = "missing", componentType = nameof(DataLinkComponent) });
        var absentComponent = await Dispatch("component.remove", new { entityId, componentType = nameof(DataLinkComponent) });

        Assert.False(transform.Success);
        Assert.False(missingEntity.Success);
        Assert.False(absentComponent.Success);
        Assert.Equal(CommandErrors.CommandFailed, transform.Error);
        Assert.Equal(CommandErrors.CommandFailed, missingEntity.Error);
        Assert.Equal(CommandErrors.CommandFailed, absentComponent.Error);
        Assert.Equal(
            Enumerable.Repeat(EditorEventTypes.CommandFailed, 3),
            published.Where(e => e.Type == EditorEventTypes.CommandFailed).Select(e => e.Type));
        Assert.True(_session.TryGetComponent(entityId, nameof(TransformComponent), out _));
        Assert.False(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task ComponentCommandMetadataDeclaresHonestInputsEventsPermissionsAndMutation()
    {
        var descriptions = await Describe();

        AssertDescription(descriptions["component.types.list"], Array.Empty<string>(), new[] { "property:read" }, Array.Empty<string>(), mutatesScene: false);
        AssertDescription(
            descriptions["component.add"],
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            new[] { "scene:write" },
            new[] { "entityId", "componentType" },
            mutatesScene: true);
        AssertDescription(
            descriptions["component.remove"],
            new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
            new[] { "scene:write" },
            new[] { "entityId", "componentType" },
            mutatesScene: true);
        Assert.All(descriptions.Values, description => Assert.False(description.GetProperty("undoable").GetBoolean()));
    }

    [Fact]
    public async Task ComponentAddTracksAttachOrderSeparatelyFromAlphabeticalNames()
    {
        var entityId = EntityId("ARoot");

        var first = await Dispatch("component.add", new { entityId, componentType = nameof(DataLinkComponent) });
        Assert.True(first.Success);
        var second = await Dispatch("component.add", new { entityId, componentType = nameof(PropertyCommandFixtureComponent) });
        Assert.True(second.Success);

        var entity = _session.GetHierarchy().Entities.Single(candidate => candidate.Id == entityId);
        // Attach order preserves the order components were added, starting from
        // the load (file) order baseline.
        Assert.Equal(
            new[] { nameof(TransformComponent), nameof(DataLinkComponent), nameof(PropertyCommandFixtureComponent) },
            entity.ComponentAttachOrder);
        // componentTypeNames stays alphabetical for the A→Z inspector mode.
        Assert.Equal(
            entity.ComponentTypeNames.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            entity.ComponentTypeNames.ToArray());
        Assert.NotEqual(entity.ComponentTypeNames, entity.ComponentAttachOrder);

        var remove = await Dispatch("component.remove", new { entityId, componentType = nameof(DataLinkComponent) });
        Assert.True(remove.Success);
        var afterRemove = _session.GetHierarchy().Entities.Single(candidate => candidate.Id == entityId);
        Assert.Equal(
            new[] { nameof(TransformComponent), nameof(PropertyCommandFixtureComponent) },
            afterRemove.ComponentAttachOrder);
    }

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

    private string EntityId(string name)
        => _session.GetHierarchy().Entities.Single(entity => entity.Name == name).Id;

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
        scene.Spawn("ARoot", 0f, 0f);
        scene.Spawn("BRoot", 2f, 2f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
