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
/// Real-command coverage for the Managers &amp; Systems tool (A26). Exercises the
/// lifecycle commands through the same CommandCatalog/CommandDispatcher path as
/// the Photino host, including the save/reload round trip that keeps custom
/// managers and systems hooked into the scene lifecycle.
/// </summary>
public sealed class LifecycleCommandsTests : IDisposable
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

    public LifecycleCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-lifecycle-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        LifecycleCommands.Register(_catalog, _session);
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
    public async Task LifecycleListShowsCoreSystemsAvailableTypesAndScenePath()
    {
        var result = await Dispatch("lifecycle.list", new { });

        Assert.True(result.Success, FailureMessage(result));
        var dto = Deserialize<SceneLifecycleListDto>(result.Output);
        Assert.Equal(ScenePath, dto.ScenePath);
        Assert.Null(dto.Status);

        var transform = Assert.Single(dto.Systems, system => system.Name == "TransformSystem");
        Assert.False(transform.Removable);
        Assert.Equal("FrameUpdate", transform.UpdatePolicy);

        // All eleven constructor-created core systems are non-removable, not just
        // the original seven — otherwise removals of Audio/Camera/Animation/
        // InputAction would silently revert on save/reload.
        foreach (var coreName in new[] { "AudioSystem", "CameraSystem", "AnimationSystem", "InputActionSystem" })
        {
            var core = Assert.Single(dto.Systems, system => system.Name == coreName);
            Assert.False(core.Removable);
        }

        // Core systems are also not offered in the Add dropdown.
        Assert.DoesNotContain(dto.AvailableSystems, type => type.Name == "AudioSystem");
        Assert.DoesNotContain(dto.AvailableSystems, type => type.Name == "TransformSystem");

        Assert.Contains(dto.AvailableManagers, type => type.FullName == LifecycleTestManagerFullName);
        Assert.False(dto.AvailableManagers.Single(type => type.FullName == LifecycleTestManagerFullName).AlreadyAdded);
        Assert.Contains(dto.AvailableSystems, type => type.FullName == LifecycleTestSystemFullName);

        // Core systems cannot be addable: they already run in the scene and are
        // not user-addable in WinForms either.
        Assert.DoesNotContain(dto.AvailableSystems, type => type.Name == "TransformSystem");
    }

    [Fact]
    public async Task AddManagerRegistersMarksDirtyAndRejectsDuplicates()
    {
        var published = Subscribe();

        var added = await Dispatch("lifecycle.addManager", new { typeName = LifecycleTestManagerFullName });

        Assert.True(added.Success, FailureMessage(added));
        var dto = Deserialize<SceneLifecycleListDto>(added.Output);
        Assert.Contains(dto.Managers, manager => manager.FullName == LifecycleTestManagerFullName);
        Assert.Equal("Editor.Backend.Tests", dto.Managers.Single(m => m.FullName == LifecycleTestManagerFullName).Assembly);
        Assert.Contains(dto.AvailableManagers, type => type.FullName == LifecycleTestManagerFullName && type.AlreadyAdded);
        Assert.Contains(published, item => item.Type == EditorEventTypes.SceneLifecycleChanged);
        Assert.Contains(published, item => item.Type == EditorEventTypes.DirtyStateChanged);

        var duplicate = await Dispatch("lifecycle.addManager", new { typeName = LifecycleTestManagerFullName });
        Assert.False(duplicate.Success);
        Assert.Equal(CommandErrors.CommandFailed, duplicate.Error);
    }

    [Fact]
    public async Task RemoveManagerUnregistersAndRejectsUnknownTypes()
    {
        var added = await Dispatch("lifecycle.addManager", new { typeName = LifecycleTestManagerFullName });
        Assert.True(added.Success, FailureMessage(added));

        var published = Subscribe();
        var removed = await Dispatch("lifecycle.removeManager", new { typeName = LifecycleTestManagerFullName });

        Assert.True(removed.Success, FailureMessage(removed));
        var dto = Deserialize<SceneLifecycleListDto>(removed.Output);
        Assert.DoesNotContain(dto.Managers, manager => manager.FullName == LifecycleTestManagerFullName);
        Assert.Contains(published, item => item.Type == EditorEventTypes.SceneLifecycleChanged);

        var missing = await Dispatch("lifecycle.removeManager", new { typeName = LifecycleTestManagerFullName });
        Assert.False(missing.Success);

        var unknown = await Dispatch("lifecycle.removeManager", new { typeName = "NoSuch.Manager" });
        Assert.False(unknown.Success);
    }

    [Fact]
    public async Task AddSystemRegistersWithPolicyAndCoreSystemsAreBlocked()
    {
        var added = await Dispatch("lifecycle.addSystem", new { typeName = LifecycleTestSystemFullName });

        Assert.True(added.Success, FailureMessage(added));
        var dto = Deserialize<SceneLifecycleListDto>(added.Output);
        var system = Assert.Single(dto.Systems, candidate => candidate.FullName == LifecycleTestSystemFullName);
        Assert.Equal("FixedUpdate", system.UpdatePolicy);
        Assert.True(system.Removable);

        var coreAdd = await Dispatch("lifecycle.addSystem", new { typeName = "TransformSystem" });
        Assert.False(coreAdd.Success);

        var coreRemove = await Dispatch("lifecycle.removeSystem", new { typeName = "TransformSystem" });
        Assert.False(coreRemove.Success);

        // Every constructor-created core system is equally protected (H1
        // regression: removing them would look saved but revert on reload).
        // Mirrors EditorSceneSession.CoreSystemTypes; keep the two in sync.
        string[] coreSystemNames =
        [
            "TransformSystem",
            "SpriteRenderSystem",
            "PhysicsSystem",
            "ScriptComponentSystem",
            "UIInputSystem",
            "UILayoutSystem",
            "UIRenderSystem",
            "AudioSystem",
            "CameraSystem",
            "AnimationSystem",
            "InputActionSystem",
            "AnimTreeSystem",
            "CharacterControllerSystem",
            "GraphSystem",
            "KinematicPathfindingSystem",
            "LightingSystem",
            "PhysicsPathfindingSystem",
            "PlayerControllerSystem",
            "TileMapColliderSystem",
            "TimelineSystem",
        ];
        foreach (var coreName in coreSystemNames)
        {
            var removal = await Dispatch("lifecycle.removeSystem", new { typeName = coreName });
            Assert.False(removal.Success, $"{coreName} must not be removable (core system).");
        }

        var listResult = await Dispatch("lifecycle.list", new { });
        var snapshot = Deserialize<SceneLifecycleListDto>(listResult.Output);
        Assert.Equal(
            coreSystemNames.OrderBy(name => name, StringComparer.Ordinal),
            snapshot.Systems.Where(system => !system.Removable)
                .Select(system => system.Name)
                .OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task AddedManagerAndSystemRoundTripThroughSceneSaveAndReload()
    {
        var addManager = await Dispatch("lifecycle.addManager", new { typeName = LifecycleTestManagerFullName });
        var addSystem = await Dispatch("lifecycle.addSystem", new { typeName = LifecycleTestSystemFullName });
        Assert.True(addManager.Success, FailureMessage(addManager));
        Assert.True(addSystem.Success, FailureMessage(addSystem));

        _session.SaveScene("lifecycle-test");

        // The serialized scene keeps assembly-qualified names in its Managers and
        // Systems lists (core systems excluded).
        var saved = File.ReadAllText(Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains(LifecycleTestManagerFullName, saved, StringComparison.Ordinal);
        Assert.Contains(LifecycleTestSystemFullName, saved, StringComparison.Ordinal);
        Assert.DoesNotContain("TransformSystem", saved, StringComparison.Ordinal);

        // A fresh session loads the scene and both are hooked into the lifecycle.
        var reloaded = new EditorSceneSession(new UserSettingsService(
            Path.Combine(_root, "settings2.json")));
        reloaded.OpenProject(ProjectInfo());
        var list = reloaded.ListLifecycle();
        Assert.Contains(list.Managers, manager => manager.FullName == LifecycleTestManagerFullName);
        Assert.Contains(list.Systems, system => system.FullName == LifecycleTestSystemFullName);
        reloaded.Clear();
    }

    private const string LifecycleTestManagerFullName =
        "Editor.Backend.Tests.LifecycleTestManager";
    private const string LifecycleTestSystemFullName =
        "Editor.Backend.Tests.LifecycleTestSystem";

    private async Task<CommandResult> Dispatch(string id, object input)
        => await _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private string FailureMessage(CommandResult result)
        => result.Error ?? "command failed";

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException("Command output was empty.");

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

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}

/// <summary>
/// Public, instantiable manager used by the lifecycle tests through the
/// AppDomain type scan and TypeResolver, exactly as a user script would appear.
/// </summary>
public sealed class LifecycleTestManager : GameManager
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

/// <summary>
/// Public, instantiable system used by the lifecycle tests through the
/// AppDomain type scan and TypeResolver.
/// </summary>
public sealed class LifecycleTestSystem : GameSystem
{
    public LifecycleTestSystem()
    {
        UpdatePolicy = SystemUpdatePolicy.FixedUpdate;
    }

    public override IComponentQuery RequiredComponents
    {
        get;
        set;
    } = Query.Has<TransformComponent>();

    public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
    {
    }
}
