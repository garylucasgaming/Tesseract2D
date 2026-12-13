using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Properties;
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
/// per attached component, and stay strictly non-mutating. Phase 4 adds the
/// GameEvent pin/edge projection and the <c>scenegraph.validate</c> facts.
/// </summary>
public sealed class SceneGraphToolServiceTests : IDisposable
{
    private const string StressScenePath = "Content/Assets/Scenes/Stress.scene";
    private const string WiringScenePath = "Content/Assets/Scenes/Wiring.scene";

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
        SaveWiringScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        SceneGraphCommands.Register(
            _catalog,
            new SceneGraphToolService(
                _session,
                new PropertySchemaService(entityId =>
                    _session.TryGetEntity(entityId, out var entity) ? entity : null)));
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
    public async Task GameObjectNodesCarryParentIdAndDirectChildCount()
    {
        // The hierarchy-collapse work feeds the graph tool's client-side
        // parent/child walk straight from the projection: Stress scene = 70
        // roots × (self + 2 children), so every root carries two direct
        // children and every child links back to its root by node id.
        _session.Activate(StressScenePath);

        var result = await _dispatcher.DispatchAsync(new CommandRequest("scenegraph.list", System.Text.Json.JsonSerializer.SerializeToElement(new { })));
        Assert.True(result.Success, result.Message);

        var gameObjects = result.Output.GetProperty("nodes").EnumerateArray().ToArray()
            .Where(node => node.GetProperty("kind").GetString() == "gameObject").ToArray();
        var roots = gameObjects.Where(node => node.GetProperty("name").GetString()!.StartsWith("Root", StringComparison.Ordinal)).ToArray();
        var children = gameObjects.Where(node => node.GetProperty("name").GetString()!.StartsWith("Child", StringComparison.Ordinal)).ToArray();

        Assert.Equal(70, roots.Length);
        Assert.Equal(140, children.Length);
        Assert.All(roots, root =>
        {
            Assert.Empty(root.GetProperty("parentId").GetString()!);
            Assert.Equal(2, root.GetProperty("childCount").GetInt32());
        });
        Assert.All(children, child =>
        {
            var parentId = child.GetProperty("parentId").GetString()!;
            Assert.Matches("^go:[0-9a-f-]{36}$", parentId);
            var parent = Assert.Single(gameObjects, node => node.GetProperty("id").GetString() == parentId);
            Assert.StartsWith("Root", parent.GetProperty("name").GetString(), StringComparison.Ordinal);
            Assert.Equal(0, child.GetProperty("childCount").GetInt32());
        });
    }

    [Fact]
    public async Task CommandMetadataIsStrictlyReadOnly()
    {
        // Phase 1 is a read-only projection: no mutation flag, no undo entries,
        // and no event emission for either scene-graph command.
        var described = await _catalog.DescribeAsync();
        foreach (var id in new[] { "scenegraph.list", "scenegraph.get", "scenegraph.validate" })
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

    [Fact]
    public async Task WiredGameEventTripleProjectsAsPinAndEdge()
    {
        _session.Activate(WiringScenePath);
        var (source, target) = WireSourceToTarget();

        var list = await Dispatch("scenegraph.list", new { });
        var nodes = list.GetProperty("nodes").EnumerateArray().ToArray();
        var sourceNode = Assert.Single(nodes, node =>
            node.GetProperty("kind").GetString() == "component"
            && node.GetProperty("id").GetString() == $"comp:{source.Id:D}:InputActionComponent");
        var pins = sourceNode.GetProperty("eventPins");
        Assert.Equal(2, pins.GetArrayLength()); // OnPressed + OnReleased
        var wired = Assert.Single(pins.EnumerateArray(), pin =>
            pin.GetProperty("propertyName").GetString() == "OnPressed"
            && pin.GetProperty("wired").GetBoolean());
        Assert.Equal(target.Id.ToString("D"), wired.GetProperty("targetId").GetString());
        Assert.Equal("AudioComponent", wired.GetProperty("targetComponentTypeName").GetString());
        Assert.Equal("Play", wired.GetProperty("methodName").GetString());

        var edges = list.GetProperty("edges").EnumerateArray().ToArray();
        var eventEdge = Assert.Single(edges, edge => edge.GetProperty("kind").GetString() == "gameEvent");
        Assert.Equal($"comp:{source.Id:D}:InputActionComponent", eventEdge.GetProperty("from").GetString());
        Assert.Equal($"comp:{target.Id:D}:AudioComponent", eventEdge.GetProperty("to").GetString());
        Assert.Equal("OnPressed", eventEdge.GetProperty("sourceProperty").GetString());
        Assert.Equal(target.Id.ToString("D"), eventEdge.GetProperty("targetGameObjectId").GetString());
        Assert.Equal("AudioComponent", eventEdge.GetProperty("targetComponentTypeName").GetString());
        Assert.Equal("Play", eventEdge.GetProperty("methodName").GetString());
        Assert.Equal("ok", eventEdge.GetProperty("status").GetString());

        // Membership edges are untouched by the event projection.
        Assert.Equal(
            nodes.Count(node => node.GetProperty("kind").GetString() == "component"),
            edges.Count(edge => edge.GetProperty("kind").GetString() == "membership"));
    }

    [Fact]
    public async Task ValidateFlagsDanglingTripleFacts()
    {
        _session.Activate(WiringScenePath);
        var (source, target) = WireSourceToTarget();
        var edgeId = $"comp:{source.Id:D}:InputActionComponent->comp:{target.Id:D}:AudioComponent#OnPressed";

        // Ghost GameObject: not in the scene → danglingTarget, and the edge
        // still projects (dangling) instead of disappearing.
        var ghost = new Engine.Core.ECS.GameObject();
        Assert.True(_session.TryGetComponent(source.Id.ToString("D"), "InputActionComponent", out var component));
        var wiredEvent = Assert.IsType<InputActionComponent>(component!).OnPressed;
        wiredEvent.TargetGameObject = ghost;

        var list = await Dispatch("scenegraph.list", new { });
        var eventEdge = Assert.Single(list.GetProperty("edges").EnumerateArray(),
            edge => edge.GetProperty("kind").GetString() == "gameEvent");
        Assert.Equal("dangling", eventEdge.GetProperty("status").GetString());

        var issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        var danglingTarget = Assert.Single(issues, issue => issue.GetProperty("code").GetString() == "danglingTarget");
        Assert.Equal("error", danglingTarget.GetProperty("severity").GetString());
        Assert.Equal($"comp:{source.Id:D}:InputActionComponent", danglingTarget.GetProperty("nodeId").GetString());
        Assert.Equal("OnPressed", danglingTarget.GetProperty("propertyName").GetString());
        Assert.Equal($"{eventEdge.GetProperty("from").GetString()}->{eventEdge.GetProperty("to").GetString()}#OnPressed",
            danglingTarget.GetProperty("edgeId").GetString());

        // Real GameObject, missing component → danglingComponent.
        wiredEvent.TargetGameObject = _session.RequireActiveScene().Entities
            .GetSerializableEntities().First(e => e is not null && e.Id == target.Id);
        wiredEvent.TargetComponentTypeName = "GhostComponent";
        issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        Assert.Contains(issues, issue => issue.GetProperty("code").GetString() == "danglingComponent");

        // Real component, undeclared method → warning (the runtime also binds
        // inherited methods, so this stays advisory).
        wiredEvent.TargetComponentTypeName = "AudioComponent";
        wiredEvent.MethodName = "Nope";
        issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        var unknownMethod = Assert.Single(issues, issue => issue.GetProperty("code").GetString() == "unknownMethod");
        Assert.Equal("warning", unknownMethod.GetProperty("severity").GetString());
        Assert.Equal(edgeId, unknownMethod.GetProperty("edgeId").GetString());

        // Full-name component key: resolves fine at runtime but flags the
        // known short-vs-full drift as a warning; the edge anchors the short
        // name's node id.
        wiredEvent.MethodName = "Play";
        wiredEvent.TargetComponentTypeName = "Engine.Core.ECS.Components.AudioComponent";
        list = await Dispatch("scenegraph.list", new { });
        eventEdge = Assert.Single(list.GetProperty("edges").EnumerateArray(),
            edge => edge.GetProperty("kind").GetString() == "gameEvent");
        Assert.Equal("ok", eventEdge.GetProperty("status").GetString());
        Assert.Equal($"comp:{target.Id:D}:AudioComponent", eventEdge.GetProperty("to").GetString());
        issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        var fullName = Assert.Single(issues, issue => issue.GetProperty("code").GetString() == "fullNameComponent");
        Assert.Equal("warning", fullName.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task ValidateFlagsCaseDriftedTriples()
    {
        _session.Activate(WiringScenePath);
        var (source, target) = WireSourceToTarget();
        Assert.True(_session.TryGetComponent(source.Id.ToString("D"), "InputActionComponent", out var component));
        var wiredEvent = Assert.IsType<InputActionComponent>(component!).OnPressed;
        Assert.Equal(target.Id.ToString("D"), wiredEvent.TargetGameObject?.Id.ToString("D"));

        // Component name that only matches case-insensitively: the resolution
        // path (TryGetComponent) accepts it, but GameEvent.Invoke's plain `==`
        // lookup is case-sensitive — the event can never fire.
        wiredEvent.TargetComponentTypeName = "audioComponent";
        wiredEvent.MethodName = "Play";
        var issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        var componentDrift = Assert.Single(issues, issue => issue.GetProperty("code").GetString() == "caseDriftComponent");
        Assert.Equal("error", componentDrift.GetProperty("severity").GetString());
        Assert.Equal($"comp:{source.Id:D}:InputActionComponent", componentDrift.GetProperty("nodeId").GetString());
        Assert.Equal("OnPressed", componentDrift.GetProperty("propertyName").GetString());

        // Method name that only matches case-insensitively: GetMethod binds
        // case-sensitively, so a case-drifted method never fires either.
        wiredEvent.TargetComponentTypeName = "AudioComponent";
        wiredEvent.MethodName = "play";
        issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        var methodDrift = Assert.Single(issues, issue => issue.GetProperty("code").GetString() == "caseDriftMethod");
        Assert.Equal("error", methodDrift.GetProperty("severity").GetString());
        Assert.Contains("case-sensitiv", methodDrift.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ValidateFlagsDuplicateNamesAndOrphanEntities()
    {
        _session.Activate(WiringScenePath);
        var (_, target) = WireSourceToTarget();
        var issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();

        // Two "SameName" GameObjects in the fixture → one warning each.
        var duplicates = issues.Where(issue => issue.GetProperty("code").GetString() == "duplicateGameObjectName").ToArray();
        Assert.Equal(2, duplicates.Length);
        Assert.All(duplicates, issue => Assert.Equal("warning", issue.GetProperty("severity").GetString()));

        // Orphan a live entity out-of-band (parent chain runs through an
        // object the scene does not own) → its components have no nodes. The
        // finding anchors to the closest REACHABLE ancestor (Target here, via
        // the phantom parent) so the badge renders on a real card.
        // SetParent is used only for orphan → phantom. The phantom → Target
        // link is written out-of-band via reflection: SetParent registers
        // children into the live parent graph, and adding phantom to
        // Target.Children would let GetHierarchy reach the orphan, erasing the
        // orphanComponent finding this test asserts on. Parent's setter is
        // private since BF2, which is exactly why the corruption must go
        // around the canonical entry point.
        var scene = _session.RequireActiveScene();
        var phantom = new Engine.Core.ECS.GameObject();
        typeof(Engine.Core.ECS.GameObject).GetProperty("Parent")!.SetValue(phantom, target);
        var orphan = scene.Spawn("Orphaned", 0f, 0f);
        orphan.SetParent(phantom);

        issues = (await Dispatch("scenegraph.validate", new { }))
            .GetProperty("issues").EnumerateArray().ToArray();
        var orphanIssue = Assert.Single(issues, issue => issue.GetProperty("code").GetString() == "orphanComponent");
        Assert.Equal("error", orphanIssue.GetProperty("severity").GetString());
        Assert.Contains("Orphaned", orphanIssue.GetProperty("message").GetString());
        Assert.Equal($"go:{target.Id:D}", orphanIssue.GetProperty("nodeId").GetString());
    }

    /// <summary>
    /// Activates the wiring fixture and authors the OnPressed triple live (the
    /// same write the inspector's GameEvent cascade performs), targeting the
    /// fixture's Target GameObject's AudioComponent.Play. Returns both live
    /// entities so tests can break the triple in a controlled way.
    /// </summary>
    private (Engine.Core.ECS.GameObject Source, Engine.Core.ECS.GameObject Target) WireSourceToTarget()
    {
        var source = _session.RequireActiveScene().Entities
            .GetSerializableEntities().First(entity => entity is not null && entity.Name == "Source");
        var target = _session.RequireActiveScene().Entities
            .GetSerializableEntities().First(entity => entity is not null && entity.Name == "Target");
        Assert.True(_session.TryGetComponent(source.Id.ToString("D"), "InputActionComponent", out var component));
        var wiredEvent = Assert.IsType<InputActionComponent>(component!).OnPressed;
        wiredEvent.TargetGameObject = target;
        wiredEvent.TargetComponentTypeName = "AudioComponent";
        wiredEvent.MethodName = "Play";
        return (source, target);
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
            new[] { StressScenePath, WiringScenePath },
            new[] { "Desktop" });

    /// <summary>
    /// 70 roots × (root + 2 children) = 210 GameObjects; every root carries one
    /// AudioComponent so the projection has membership edges to verify.
    /// </summary>
    private void SaveStressScene()
    {        var context = new EngineContext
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

    /// <summary>
    /// Small fixture for the Phase 4 GameEvent tests: Source (InputActionComponent
    /// — two GameEvent pins) and Target (AudioComponent — Play/Stop methods),
    /// plus two same-named GameObjects for the duplicate-name fact.
    /// </summary>
    private void SaveWiringScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Wiring" };
        var source = scene.Spawn("Source", 0f, 0f);
        source.AddComponent(new InputActionComponent());
        var target = scene.Spawn("Target", 1f, 0f);
        target.AddComponent(new AudioComponent { SoundPath = "clip" });
        scene.Spawn("SameName", 2f, 0f);
        scene.Spawn("SameName", 3f, 0f);

        var fullPath = Path.Combine(_root, WiringScenePath.Replace('/', Path.DirectorySeparatorChar));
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
