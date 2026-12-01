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

/// <summary>
/// Real-command coverage for editor-only sibling ordering. Reorder writes user
/// settings, never the scene, and reports the new order through the hierarchy DTO.
/// </summary>
public sealed class HierarchyOrderCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public HierarchyOrderCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-entity-reorder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        HierarchyOrderCommands.Register(_catalog, new HierarchyOrderService(_settings), _session);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, new DirtyState(_eventBus), new UndoStack());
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
    public async Task EntityReorderMovesSiblingBeforeTarget()
    {
        var ids = await IdsByName();

        var published = Subscribe();
        var result = await Dispatch("entity.reorder", new
        {
            id = ids["BRoot"],
            targetId = ids["ARoot"],
            position = "before",
        });

        Assert.True(result.Success, result.Error);
        var orders = Orders(result.Output);
        Assert.Equal(0, orders[ids["BRoot"]]);
        Assert.Equal(1, orders[ids["ARoot"]]);
        Assert.Equal(2, orders[ids["AChild"]]);
        Assert.Equal(
            new[] { ids["BRoot"], ids["ARoot"], ids["AChild"] },
            await StoredOrder());
        Assert.Contains(published, item => item.Type == EditorEventTypes.SceneHierarchyChanged);
        Assert.DoesNotContain(published, item => item.Type == EditorEventTypes.DirtyStateChanged);
    }

    [Fact]
    public async Task EntityReorderMovesSiblingAfterTarget()
    {
        var ids = await IdsByName();

        var result = await Dispatch("entity.reorder", new
        {
            id = ids["ARoot"],
            targetId = ids["BRoot"],
            position = "after",
        });

        Assert.True(result.Success, result.Error);
        var orders = Orders(result.Output);
        Assert.Equal(0, orders[ids["BRoot"]]);
        Assert.Equal(1, orders[ids["ARoot"]]);
        Assert.Equal(2, orders[ids["AChild"]]);
    }

    [Fact]
    public async Task EntityReorderRejectsCrossParentAndSelf()
    {
        var ids = await IdsByName();

        var crossParent = await Dispatch("entity.reorder", new
        {
            id = ids["AChild"],
            targetId = ids["BRoot"],
            position = "before",
        });
        var self = await Dispatch("entity.reorder", new
        {
            id = ids["ARoot"],
            targetId = ids["ARoot"],
            position = "before",
        });

        Assert.False(crossParent.Success);
        Assert.False(self.Success);
        Assert.Empty(await SettingsOrder());
    }

    [Fact]
    public async Task EntityReorderRejectsUnknownIdAndInvalidPosition()
    {
        var ids = await IdsByName();
        var unknown = Guid.NewGuid().ToString("D");

        var unknownResult = await Dispatch("entity.reorder", new
        {
            id = unknown,
            targetId = ids["ARoot"],
            position = "before",
        });
        var invalidPosition = await Dispatch("entity.reorder", new
        {
            id = ids["ARoot"],
            targetId = ids["BRoot"],
            position = "middle",
        });

        Assert.False(unknownResult.Success);
        Assert.False(invalidPosition.Success);
        Assert.Empty(await SettingsOrder());
    }

    [Fact]
    public async Task EntityReorderIsSettingsOnlyMetadata()
    {
        var descriptions = (await _catalog.DescribeAsync()).ToDictionary(item => item.Id);

        var reorder = descriptions["entity.reorder"];
        Assert.False(reorder.MutatesScene);
        Assert.False(reorder.Undoable);
        Assert.Contains(EditorEventTypes.SceneHierarchyChanged, reorder.EmittedEvents);
        Assert.Contains("scene:write", reorder.Permissions);
        using var schema = JsonDocument.Parse(reorder.InputSchema.GetRawText());
        Assert.Equal(
            new[] { "id", "targetId", "position" },
            schema.RootElement.GetProperty("required").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray());
    }

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private Task<Dictionary<string, string>> IdsByName()
        => Task.FromResult(_session.GetHierarchy().Entities
            .ToDictionary(entity => entity.Name, entity => entity.Id, StringComparer.Ordinal));

    private static Dictionary<string, int> Orders(JsonElement output)
        => output.GetProperty("entities").EnumerateArray()
            .ToDictionary(
                entity => entity.GetProperty("id").GetString()!,
                entity => entity.GetProperty("order").GetInt32(),
                StringComparer.Ordinal);

    private async Task<string[]> StoredOrder()
    {
        var settings = await _settings.LoadAsync();
        return settings.HierarchyOrderByScene.TryGetValue(ScenePath, out var ids)
            ? ids.ToArray()
            : Array.Empty<string>();
    }

    private async Task<string[]> SettingsOrder()
        => (await _settings.LoadAsync()).HierarchyOrderByScene
            .TryGetValue(ScenePath, out var ids)
                ? ids.ToArray()
                : Array.Empty<string>();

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
        var scene = new GameScene(context, session: globals) { SceneName = "Main" };
        var root = scene.Spawn("ARoot", 0f, 0f);
        var child = scene.Spawn("AChild", 1f, 1f);
        child.SetParent(root);
        scene.Spawn("BRoot", 2f, 2f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
