using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.SceneGraph;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 1 verification gate for the Scene Graph tool: the read-only projection
/// must hold up at ~200 nodes, key nodes by entity GUID, emit membership edges
/// per attached component, and stay strictly non-mutating.
/// </summary>
public sealed class SceneGraphToolServiceTests : IDisposable
{
    private const string StressScenePath = "Content/Assets/Scenes/Stress.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public SceneGraphToolServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-scenegraph-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveStressScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        SceneGraphCommands.Register(_catalog, new SceneGraphToolService(_session));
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
    public async Task StressSceneProjectsGameObjectComponentAndLifecycleNodesWithMembershipEdges()
    {
        _session.Activate(StressScenePath);

        var result = await _dispatcher.DispatchAsync(new CommandRequest("scenegraph.list", System.Text.Json.JsonSerializer.SerializeToElement(new { })));
        Assert.True(result.Success, result.Message);
        var dto = result.Output;

        Assert.True(dto.GetProperty("isLoaded").GetBoolean());
        Assert.Equal("Stress", dto.GetProperty("sceneName").GetString());

        var nodes = dto.GetProperty("nodes").EnumerateArray().ToArray();
        var gameObjects = nodes.Where(node => node.GetProperty("kind").GetString() == "gameObject").ToArray();
        var components = nodes.Where(node => node.GetProperty("kind").GetString() == "component").ToArray();
        var systems = nodes.Where(node => node.GetProperty("kind").GetString() == "system").ToArray();
        var managers = nodes.Where(node => node.GetProperty("kind").GetString() == "manager").ToArray();

        // The gate: ~200 GameObject nodes plus their components must project fine.
        Assert.Equal(210, gameObjects.Length);
        Assert.True(components.Length >= 210, $"expected at least one component per GameObject, saw {components.Length}");
        Assert.True(systems.Length >= 7, $"expected core systems, saw {systems.Length}");
        Assert.Single(managers);
        var managerNode = managers[0];
        Assert.StartsWith("manager:", managerNode.GetProperty("id").GetString());
        Assert.Equal(nameof(StressGameManager), managerNode.GetProperty("name").GetString());
        Assert.False(
            string.IsNullOrWhiteSpace(managerNode.GetProperty("detail").GetString()),
            "manager nodes carry their assembly as the detail line");
        Assert.Equal(210 + components.Length + systems.Length + managers.Length, nodes.Length);

        var edges = dto.GetProperty("edges").EnumerateArray().ToArray();
        Assert.Equal(components.Length, edges.Length);
        Assert.True(components.Length >= gameObjects.Length, "every spawned GameObject carries at least one component");
        Assert.All(edges, edge =>
        {
            Assert.Equal("membership", edge.GetProperty("kind").GetString());
            Assert.True(edge.GetProperty("from").GetString()!.StartsWith("go:", StringComparison.Ordinal));
            Assert.True(edge.GetProperty("to").GetString()!.StartsWith("comp:", StringComparison.Ordinal));
        });

        // Node ids are unique and every component node keys back to its owner's GUID.
        var ids = nodes.Select(node => node.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(nodes.Length, ids.Count);
        Assert.All(components, component =>
        {
            var owner = component.GetProperty("ownerId").GetString()!;
            Assert.Matches("^go:[0-9a-f-]{36}$", owner);
            Assert.Equal(owner["go:".Length..], component.GetProperty("entityGuid").GetString());
        });

        // GameObject nodes carry their own GUID ("D" format) for layout keying.
        Assert.All(gameObjects, gameObject =>
        {
            var guid = gameObject.GetProperty("entityGuid").GetString()!;
            Assert.Equal(gameObject.GetProperty("id").GetString(), $"go:{guid}");
            Assert.Equal("Engine.Core.ECS.GameObject", gameObject.GetProperty("typeName").GetString());
        });
    }

    [Fact]
    public async Task CommandMetadataIsStrictlyReadOnly()
    {
        // Phase 1 is a read-only projection: no mutation flag, no undo entries,
        // and no event emission for either scene-graph command.
        var described = await _catalog.DescribeAsync();
        foreach (var id in new[] { "scenegraph.list", "scenegraph.get" })
        {
            var metadata = Assert.Single(described, item => item.Id == id);
            Assert.False(metadata.MutatesScene);
            Assert.False(metadata.Undoable);
            Assert.Empty(metadata.EmittedEvents);
        }
    }

    [Fact]
    public async Task DuplicateComponentTypeNamesGetNumberedNodeIds()
    {
        _session.Activate(StressScenePath);
        var list = await Dispatch("scenegraph.list", new { });
        var gameObject = list.GetProperty("nodes").EnumerateArray()
            .First(node => node.GetProperty("kind").GetString() == "gameObject"
                && node.GetProperty("name").GetString() == "Root0");
        var entityGuid = gameObject.GetProperty("entityGuid").GetString()!;

        // Mutate the live scene directly: the projection reads GetHierarchy()
        // from the live session, while a save/reload would collapse the pair
        // (GameObjectSerializer keys DTO components by short type name). The
        // probe types share one short name and no saved scene references them,
        // so attaching both to one GameObject is the duplicate-name case the
        // projection's #n suffix disambiguates.
        Assert.True(_session.TryGetEntity(entityGuid, out var entity));
        entity!.AddComponent(new SceneGraphNameCollisions.Probes.DupeProbeComponent());
        entity.AddComponent(new SceneGraphNameCollisions.ProbesAlt.DupeProbeComponent());

        var projected = await Dispatch("scenegraph.list", new { });
        var ids = projected.GetProperty("nodes").EnumerateArray()
            .Select(node => node.GetProperty("id").GetString()!)
            .ToArray();
        Assert.Contains($"comp:{entityGuid}:DupeProbeComponent", ids);
        Assert.Contains($"comp:{entityGuid}:DupeProbeComponent#1", ids);

        var edges = projected.GetProperty("edges").EnumerateArray()
            .Where(edge => edge.GetProperty("from").GetString() == $"go:{entityGuid}")
            .ToArray();
        // Root0 already carries Transform and AudioComponent membership edges;
        // everything from the owner is a membership edge, and both probe
        // components must have gotten their own edge.
        Assert.Equal(4, edges.Length);
        Assert.All(edges, edge => Assert.Equal("membership", edge.GetProperty("kind").GetString()));
        var edgeTargets = edges.Select(edge => edge.GetProperty("to").GetString()!).ToArray();
        Assert.Contains($"comp:{entityGuid}:DupeProbeComponent", edgeTargets);
        Assert.Contains($"comp:{entityGuid}:DupeProbeComponent#1", edgeTargets);
    }

    [Fact]
    public async Task GetComponentResolvesPropertyIdsForLazyFieldLoads()
    {
        _session.Activate(StressScenePath);
        var list = await Dispatch("scenegraph.list", new { });
        var component = list.GetProperty("nodes").EnumerateArray()
            .First(node => node.GetProperty("kind").GetString() == "component");
        var id = component.GetProperty("id").GetString()!;

        var detail = await Dispatch("scenegraph.get", new { id });
        Assert.Equal(id, detail.GetProperty("nodeId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(detail.GetProperty("entityId").GetString()));
        Assert.Equal("AudioComponent", detail.GetProperty("componentTypeName").GetString());

        var gameObjectId = component.GetProperty("ownerId").GetString()!;
        var gameObjectDetail = await Dispatch("scenegraph.get", new { id = gameObjectId });
        Assert.Equal("Engine.Core.ECS.GameObject", gameObjectDetail.GetProperty("componentTypeName").GetString());
    }

    [Fact]
    public async Task UnknownNodeIsRejectedAndProjectionNeverMutates()
    {
        _session.Activate(StressScenePath);

        var failure = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.get",
            System.Text.Json.JsonSerializer.SerializeToElement(new { id = "go:00000000-0000-0000-0000-000000000000" })));
        Assert.False(failure.Success);

        var before = _dirtyState.IsDirty;
        await Dispatch("scenegraph.list", new { });
        Assert.Equal(before, _dirtyState.IsDirty);
    }

    private async Task<System.Text.Json.JsonElement> Dispatch(string id, object input)
    {
        var result = await _dispatcher.DispatchAsync(new CommandRequest(id, System.Text.Json.JsonSerializer.SerializeToElement(input)));
        Assert.True(result.Success, result.Message);
        return result.Output;
    }

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            StressScenePath,
            new[] { StressScenePath },
            new[] { "Desktop" });

    /// <summary>
    /// 70 roots × (root + 2 children) = 210 GameObjects; every root carries one
    /// AudioComponent so the projection has membership edges to verify.
    /// </summary>
    private void SaveStressScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Stress" };
        for (var index = 0; index < 70; index += 1)
        {
            var root = scene.Spawn($"Root{index}", index % 10, index / 10);
            root.AddComponent(new AudioComponent { SoundPath = $"clip{index}" });
            var childA = scene.Spawn($"Child{index}A", 1f, 0f);
            childA.SetParent(root);
            var childB = scene.Spawn($"Child{index}B", 0f, 1f);
            childB.SetParent(root);
        }

        // One scene manager so the projection's manager-node branch is covered
        // (mirrors EditorSceneSession.AddManager: context first, then register).
        var manager = new StressGameManager { ContextScene = scene };
        scene.Managers.AddManager(manager);

        var fullPath = Path.Combine(_root, StressScenePath.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }
}

/// <summary>
/// Concrete manager for the stress scene. The serializer stores its type name
/// and the reload path reconstructs it by reflection, so it must be a public
/// top-level type with a parameterless constructor.
/// </summary>
public sealed class StressGameManager : Engine.Core.Runtime.GameManager
{
    public override void Initialize()
    {
    }

    public override void Update(float deltaTime)
    {
    }

    public override void Shutdown()
    {
    }
}
