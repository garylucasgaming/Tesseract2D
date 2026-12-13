using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.SceneGraph;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 5 verification for the Scene Graph layout sidecar: the sidecar must
/// sit next to the scene file, round-trip positions/modes/boxes keyed by node
/// id (plus the component and child-branch expansion maps), drop stale entries
/// (GUIDs no longer in the scene) without ever writing them back, never touch
/// the .scene file or the dirty state, and refuse to resolve a sidecar without
/// (or outside) the active scene.
/// </summary>
public sealed class SceneGraphLayoutServiceTests : IDisposable
{
    private const string LayoutScenePath = "Content/Assets/Scenes/Layout.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public SceneGraphLayoutServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-scenegraph-layout-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveLayoutScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        var graphService = new SceneGraphToolService(_session);
        SceneGraphCommands.Register(_catalog, graphService);
        SceneGraphLayoutCommands.Register(_catalog, new SceneGraphLayoutService(_session, graphService));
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
    public async Task LayoutCommandsDeclareToolMetadataSemantics()
    {
        // The sidecar is tool metadata, not scene data: no dirty marking, no
        // undo entries, no play-mode gate, no event emission. The write is a
        // file write next to the scene, hence files:write alongside scene:read.
        var described = await _catalog.DescribeAsync();
        foreach (var id in new[] { "scenegraph.layout.get", "scenegraph.layout.set" })
        {
            var metadata = Assert.Single(described, item => item.Id == id);
            Assert.False(metadata.MutatesScene);
            Assert.False(metadata.Undoable);
            Assert.Empty(metadata.EmittedEvents);
            Assert.Contains("scene:read", metadata.Permissions);
            if (id == "scenegraph.layout.set")
            {
                Assert.Contains("files:write", metadata.Permissions);
            }
        }
    }

    [Fact]
    public async Task SetWritesSidecarNextToSceneAndGetRoundTrips()
    {
        _session.Activate(LayoutScenePath);
        var gameObjectIds = await GameObjectNodeIds();
        Assert.True(gameObjectIds.Length >= 2);

        var sceneFileBefore = await File.ReadAllTextAsync(FullScenePath());
        var dirtyBefore = _dirtyState.IsDirty;

        var result = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.set",
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scenePath = LayoutScenePath,
                nodes = new Dictionary<string, object>
                {
                    [gameObjectIds[0]] = new { x = 12.5, y = -3.25 },
                    [gameObjectIds[1]] = new { x = 220.0, y = 40.0 },
                },
                modes = new Dictionary<string, string> { [gameObjectIds[0]] = "expanded" },
                groups = new[]
                {
                    new { id = "box:1", title = "Platform stuff", x = 0.0, y = 0.0, width = 320.0, height = 180.0 },
                },
            })));
        Assert.True(result.Success, result.Message);

        // The sidecar sits NEXT TO the scene file (same directory, derived
        // name) and the .scene file itself is byte-identical.
        var sidecarPath = FullSidecarPath();
        Assert.True(File.Exists(sidecarPath));
        Assert.Equal(
            Path.GetDirectoryName(FullScenePath()),
            Path.GetDirectoryName(sidecarPath));
        Assert.Equal(sceneFileBefore, await File.ReadAllTextAsync(FullScenePath()));
        Assert.Equal(dirtyBefore, _dirtyState.IsDirty);

        var get = await Dispatch("scenegraph.layout.get", new { });
        Assert.Equal(LayoutScenePath, get.GetProperty("scenePath").GetString());
        Assert.True(get.GetProperty("exists").GetBoolean());
        var nodes = get.GetProperty("nodes");
        Assert.Equal(gameObjectIds[0], nodes.EnumerateObject().First().Name);
        Assert.Equal(12.5, nodes.GetProperty(gameObjectIds[0]).GetProperty("x").GetDouble());
        Assert.Equal(-3.25, nodes.GetProperty(gameObjectIds[0]).GetProperty("y").GetDouble());
        Assert.Equal("expanded", get.GetProperty("modes").GetProperty(gameObjectIds[0]).GetString());
        var group = Assert.Single(get.GetProperty("groups").EnumerateArray());
        Assert.Equal("box:1", group.GetProperty("id").GetString());
        Assert.Equal("Platform stuff", group.GetProperty("title").GetString());
        Assert.Equal(320.0, group.GetProperty("width").GetDouble());
    }

    [Fact]
    public async Task GameObjectExpansionsRoundTripAndDropStaleAndCollapsedDefaults()
    {
        _session.Activate(LayoutScenePath);
        var gameObjectIds = await GameObjectNodeIds();
        const string staleGuid = "00000000-0000-0000-0000-000000000000";

        var set = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.set",
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scenePath = LayoutScenePath,
                gameObjectExpansions = new Dictionary<string, bool>
                {
                    [gameObjectIds[0]] = true,
                    [gameObjectIds[1]] = false, // the collapsed default — never written
                    [$"go:{staleGuid}"] = true, // stale GUID — dropped
                },
            })));
        Assert.True(set.Success, set.Message);

        // Same non-default rule as component expansions: only expanded branches
        // persist, and stale ids are excluded from both response and disk.
        Assert.Equal(
            gameObjectIds[0],
            Assert.Single(set.Output.GetProperty("gameObjectExpansions").EnumerateObject()).Name);

        var get = await Dispatch("scenegraph.layout.get", new { });
        Assert.Equal(
            gameObjectIds[0],
            Assert.Single(get.GetProperty("gameObjectExpansions").EnumerateObject()).Name);
    }

    [Fact]
    public async Task StaleEntriesAreDroppedOnGetAndNeverWrittenBack()
    {
        _session.Activate(LayoutScenePath);
        var gameObjectIds = await GameObjectNodeIds();
        const string staleGuid = "00000000-0000-0000-0000-000000000000";

        var set = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.set",
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scenePath = LayoutScenePath,
                nodes = new Dictionary<string, object>
                {
                    [gameObjectIds[0]] = new { x = 1.0, y = 2.0 },
                    [$"go:{staleGuid}"] = new { x = 999.0, y = 999.0 },
                    [$"comp:{staleGuid}:TransformComponent"] = new { x = 5.0, y = 5.0 },
                },
                modes = new Dictionary<string, string> { [$"go:{staleGuid}"] = "expanded" },
                groups = Array.Empty<object>(),
            })));
        Assert.True(set.Success, set.Message);

        // The response already excluded the stale keys...
        var dto = set.Output;
        Assert.Equal(gameObjectIds[0], Assert.Single(dto.GetProperty("nodes").EnumerateObject()).Name);
        Assert.Empty(dto.GetProperty("modes").EnumerateObject());

        // ...and so does a fresh read from disk...
        var get = await Dispatch("scenegraph.layout.get", new { });
        Assert.Equal(gameObjectIds[0], Assert.Single(get.GetProperty("nodes").EnumerateObject()).Name);

        // ...and the stale GUID never reached the file at all.
        var raw = await File.ReadAllTextAsync(FullSidecarPath());
        Assert.DoesNotContain(staleGuid, raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CorruptSidecarIsToleratedAsEmpty()
    {
        _session.Activate(LayoutScenePath);
        var gameObjectIds = await GameObjectNodeIds();
        var set = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.set",
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scenePath = LayoutScenePath,
                nodes = new Dictionary<string, object> { [gameObjectIds[0]] = new { x = 1.0, y = 2.0 } },
                modes = new Dictionary<string, string>(),
                groups = Array.Empty<object>(),
            })));
        Assert.True(set.Success, set.Message);

        await File.WriteAllTextAsync(FullSidecarPath(), "{ not json");
        var get = await Dispatch("scenegraph.layout.get", new { });
        Assert.True(get.GetProperty("exists").GetBoolean());
        Assert.Empty(get.GetProperty("nodes").EnumerateObject());

        // Unreadable file: hold it with no file-sharing allowed — the read
        // throws IOException, which the tolerant read contract treats as an
        // empty layout too. (UnauthorizedAccessException/NotSupportedException
        // sit behind the same explicit filter but cannot be simulated
        // portably in-test — ACL manipulation and invalid path formats are
        // environment-specific.)
        await using (var hold = new FileStream(FullSidecarPath(), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var locked = await Dispatch("scenegraph.layout.get", new { });
            Assert.True(locked.GetProperty("exists").GetBoolean());
            Assert.Empty(locked.GetProperty("nodes").EnumerateObject());
        }
    }

    [Fact]
    public async Task LayoutResolvesOnlyForTheActiveScene()
    {
        // No project/scene open — neither command can resolve a sidecar. A
        // fresh session (OpenProject auto-activates the startup scene, so the
        // shared fixture cannot be reused for this check).
        var bareSettings = new UserSettingsService(Path.Combine(_root, "bare-settings.json"));
        var bareSession = new EditorSceneSession(bareSettings);
        var bareCatalog = new CommandCatalog();
        var bareGraph = new SceneGraphToolService(bareSession);
        SceneGraphCommands.Register(bareCatalog, bareGraph);
        SceneGraphLayoutCommands.Register(bareCatalog, new SceneGraphLayoutService(bareSession, bareGraph));
        var bareDispatcher = new CommandDispatcher(bareCatalog, _eventBus, _dirtyState, _undoStack);
        var failure = await bareDispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.get",
            System.Text.Json.JsonSerializer.SerializeToElement(new { })));
        Assert.False(failure.Success);

        _session.Activate(LayoutScenePath);

        // The write requires explicit scene identity — an empty one must never
        // blindly write whichever scene happens to be active.
        failure = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.set",
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scenePath = "",
                nodes = new Dictionary<string, object>(),
                modes = new Dictionary<string, string>(),
                groups = Array.Empty<object>(),
            })));
        Assert.False(failure.Success);

        // A scene path that does not match the active scene is rejected —
        // a save racing a scene switch must not hit the new scene's sidecar.
        failure = await _dispatcher.DispatchAsync(new CommandRequest(
            "scenegraph.layout.set",
            System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scenePath = "Content/Assets/Scenes/Elsewhere.scene",
                nodes = new Dictionary<string, object>(),
                modes = new Dictionary<string, string>(),
                groups = Array.Empty<object>(),
            })));
        Assert.False(failure.Success);

        // Nothing was written anywhere by the rejected calls.
        Assert.False(File.Exists(FullSidecarPath()));
        Assert.False(File.Exists(Path.Combine(_root, "Elsewhere.scenegraph")));

        // The read accepts an empty path (active scene implied) and a matching
        // path; a non-existent sidecar reports exists=false.
        var get = await Dispatch("scenegraph.layout.get", new { scenePath = LayoutScenePath });
        Assert.Equal(LayoutScenePath, get.GetProperty("scenePath").GetString());
        Assert.False(get.GetProperty("exists").GetBoolean());
    }

    private async Task<string[]> GameObjectNodeIds()
    {
        var list = await Dispatch("scenegraph.list", new { });
        return list.GetProperty("nodes").EnumerateArray()
            .Where(node => node.GetProperty("kind").GetString() == "gameObject")
            .Select(node => node.GetProperty("id").GetString()!)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task<System.Text.Json.JsonElement> Dispatch(string id, object input)
    {
        var result = await _dispatcher.DispatchAsync(new CommandRequest(id, System.Text.Json.JsonSerializer.SerializeToElement(input)));
        Assert.True(result.Success, result.Message);
        return result.Output;
    }

    private string FullScenePath()
        => Path.Combine(_root, LayoutScenePath.Replace('/', Path.DirectorySeparatorChar));

    private string FullSidecarPath()
        => Path.ChangeExtension(FullScenePath(), ".scenegraph");

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            LayoutScenePath,
            new[] { LayoutScenePath },
            new[] { "Desktop" });

    /// <summary>Minimal two-GameObject fixture: enough for node-id keys and
    /// stale-entry filtering, small enough to keep the tests cheap.</summary>
    private void SaveLayoutScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Layout" };
        scene.Spawn("Alpha", 0f, 0f);
        scene.Spawn("Beta", 1f, 0f);

        var fullPath = Path.Combine(_root, LayoutScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
