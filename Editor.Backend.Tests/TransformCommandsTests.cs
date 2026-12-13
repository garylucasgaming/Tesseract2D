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
using Engine.Core.Utilities;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Editor.Backend.Tests;

public sealed class TransformCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Level1.scene";

    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandDispatcher _dispatcher;

    public TransformCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-transform-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        var settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(settings);
        _session.OpenProject(ProjectInfo());

        var catalog = new CommandCatalog();
        TransformCommands.Register(catalog, _session);
        _dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);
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
    public async Task DescribeReportsThreeMutatingTransformCommands()
    {
        var result = await Dispatch("command.describe", new { });

        Assert.True(result.Success);
        var descriptions = result.Output.EnumerateArray()
            .Where(entry => !DispatcherCoreCommands.IsCoreCommandId(entry.GetProperty("id").GetString()!))
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Equal(
            new[] { "transform.scale", "transform.size", "transform.translate" },
            descriptions.Keys.OrderBy(id => id, StringComparer.Ordinal));

        foreach (var description in descriptions.Values)
        {
            Assert.False(description.GetProperty("undoable").GetBoolean());
            Assert.True(description.GetProperty("mutatesScene").GetBoolean());
            Assert.Equal("scene:write", Assert.Single(description.GetProperty("permissions").EnumerateArray()).GetString());
            Assert.Equal(
                EditorEventTypes.TransformChanged,
                Assert.Single(description.GetProperty("emits").EnumerateArray()).GetString());

            using var schema = JsonDocument.Parse(description.GetProperty("inputSchema").GetString()!);
            Assert.Equal(
                new[] { "entityId", "x", "y" },
                schema.RootElement.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray());
        }
    }

    [Fact]
    public async Task TransformTranslateWritesWorldPosition()
    {
        var entityId = EntityId();

        var result = await Dispatch("transform.translate", new { entityId, x = 10f, y = 20f });

        Assert.True(result.Success);
        Assert.Equal(new Vector2(10f, 20f), Transform(entityId).WorldPosition);
        Assert.Equal(new[] { EditorEventTypes.TransformChanged }, result.Events.Select(e => e.Type).Where(type => type != "DirtyStateChanged"));
        Assert.True(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task TransformScaleSetsRoundedAbsoluteAxisValues()
    {
        var entityId = EntityId();

        var result = await Dispatch("transform.scale", new { entityId, x = 6f, y = 4f });

        Assert.True(result.Success);
        Assert.Equal(new Vector2(6f, 4f), Transform(entityId).Scale);
    }

    [Fact]
    public async Task TransformScaleClampsAbsoluteValuesToMinimumOne()
    {
        var entityId = EntityId();

        var result = await Dispatch("transform.scale", new { entityId, x = -40f, y = -40f });

        Assert.True(result.Success);
        Assert.Equal(new Vector2(1f, 1f), Transform(entityId).Scale);
    }

    [Fact]
    public async Task TransformSizeSetsRoundedAbsoluteValues()
    {
        var entityId = EntityId();

        var result = await Dispatch("transform.size", new { entityId, x = 24f, y = 18f });

        Assert.True(result.Success);
        Assert.Equal(new Vector2(24f, 18f), Transform(entityId).Size);
    }

    [Fact]
    public async Task TransformCommandWithUnknownEntityFailsWithoutMutating()
    {
        var result = await Dispatch("transform.translate", new { entityId = "missing", x = 1f, y = 2f });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.False(_dirtyState.IsDirty);
    }

    private string EntityId()
        => Assert.Single(_session.GetHierarchy().Entities).Id;

    private TransformComponent Transform(string entityId)
    {
        Assert.True(_session.TryGetEntity(entityId, out var entity));
        return Assert.IsType<TransformComponent>(entity!.GetComponent<TransformComponent>());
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
        var globals = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: globals) { SceneName = "Level1" };
        var entity = scene.Spawn("Transformed", 4f, 8f);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.WorldPosition = new Vector2(4f, 8f);
        transform.Scale = new Vector2(4f, 4f);
        transform.Size = new Vector2(16f, 16f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
