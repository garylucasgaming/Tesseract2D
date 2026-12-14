using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Scripts;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Gameplay-script hot reload coverage (A29): the reload orchestration through
/// the real collectible-ALC mechanics (the build runner is a seam, but the
/// assembly load, TypeResolver preferred-assembly handover, and scene
/// save/reload are real), plus build-failure and no-project fallbacks.
/// </summary>
public sealed class GameplayScriptServiceTests : IDisposable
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
    private readonly GameplayScriptService _service;

    public GameplayScriptServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-script-service-{Guid.NewGuid():N}");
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
        ScriptCommands.Register(_catalog, _session, _service = new GameplayScriptService(_session, _eventBus));
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        // Hot-reload state is process-global (TypeResolver preferred assembly);
        // every test must hand it back clean.
        _service.UnloadCurrentAssembly();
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
    public async Task ReloadLoadsAssemblyIntoCollectibleContextAndSceneReloadPicksItUp()
    {
        // Register a manager from the default-context copy first.
        var addManager = await _dispatcher.DispatchAsync(new CommandRequest(
            "lifecycle.addManager",
            JsonSerializer.SerializeToElement(new { typeName = "Editor.Backend.Tests.LifecycleTestManager" })));
        Assert.True(addManager.Success, addManager.Error);

        // The fake build "succeeds" and points at the test assembly itself, which
        // the service then loads into a fresh collectible context — the exact
        // duplicate-identity situation Engine.Tests/TypeResolverTests covers.
        var testAssemblyPath = typeof(LifecycleTestManager).Assembly.Location;
        ScriptBuildResult? fakeBuild = null;
        var service = new GameplayScriptService(_session, _eventBus, (root, name) =>
        {
            fakeBuild = new ScriptBuildResult(true, "Build succeeded.", testAssemblyPath);
            return fakeBuild;
        });

        try
        {
            var result = service.Reload("test.reload");

            Assert.True(result.Built);
            Assert.True(result.AssemblyLoaded);
            Assert.True(result.SceneReloaded);
            Assert.True(result.TypeCount > 0);
            Assert.Null(result.Issue);
            Assert.True(service.IsAssemblyLoaded);

            // The reloaded scene still has the manager hooked into the lifecycle.
            var list = _session.ListLifecycle();
            Assert.Contains(list.Managers, manager => manager.FullName == "Editor.Backend.Tests.LifecycleTestManager");
        }
        finally
        {
            service.UnloadCurrentAssembly();
        }
    }

    [Fact]
    public async Task ReloadWithFailedBuildKeepsPreviousAssemblyAndReportsOutput()
    {
        // Put a real DLL at the expected built path so EnsureAssemblyLoaded
        // exercises its true production path, then prove a failed build leaves
        // it loaded instead of the assertion passing vacuously.
        var builtDllPath = ProjectPaths.GetGameplayAssemblyPath(_root, "Demo");
        Directory.CreateDirectory(Path.GetDirectoryName(builtDllPath)!);
        File.Copy(typeof(LifecycleTestManager).Assembly.Location, builtDllPath, overwrite: true);

        var service = new GameplayScriptService(_session, _eventBus, (root, name) =>
            new ScriptBuildResult(false, "error CS1002: ; expected\n", string.Empty));
        try
        {
            Assert.True(service.EnsureAssemblyLoaded(_root, "Demo"));
            Assert.True(service.IsAssemblyLoaded);

            var result = service.Reload("test.reload");

            Assert.False(result.Built);
            Assert.True(result.AssemblyLoaded);
            Assert.False(result.SceneReloaded);
            Assert.Equal(0, result.TypeCount);
            Assert.Contains("Gameplay build failed", result.Issue, StringComparison.Ordinal);
            Assert.Contains("CS1002", result.OutputTail, StringComparison.Ordinal);
            Assert.True(service.IsAssemblyLoaded);
        }
        finally
        {
            service.UnloadCurrentAssembly();
        }
    }

    [Fact]
    public async Task ReloadWithUnresolvedComponentRecoveriesReloadsWithoutSaving()
    {
        // Degrade the scene file on disk: append a component type that no loaded
        // assembly defines, so the lenient project open skips it and retains a
        // "Skipped component" recovery — the degraded-reopen signature.
        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        var yaml = File.ReadAllLines(fullPath);
        var componentsIndex = Array.FindIndex(yaml, line => line == "  Components:");
        Assert.True(componentsIndex >= 0, "fixture scene has no Components block");
        var degraded = new List<string>(yaml);
        degraded.InsertRange(componentsIndex + 1, new[] { "    GhostBehavior:", "      SomeValue: 1" });
        File.WriteAllLines(fullPath, degraded);

        // Re-open so the lenient load actually observes the skipped component.
        _session.Clear();
        _session.OpenProject(ProjectInfo());
        Assert.True(_session.HasUnresolvedComponentRecoveries);

        // Same fake build the happy-path test uses: the reload must still swap
        // the host, but WITHOUT saving the degraded live scene over the file.
        var before = File.ReadAllText(fullPath);
        var testAssemblyPath = typeof(LifecycleTestManager).Assembly.Location;
        var service = new GameplayScriptService(_session, _eventBus, (_, _) =>
            new ScriptBuildResult(true, "Build succeeded.", testAssemblyPath));

        try
        {
            var result = service.Reload("test.reload");

            Assert.True(result.Built);
            Assert.True(result.SceneReloaded);

            var after = File.ReadAllText(fullPath);
            // The save would have rewritten the file without GhostBehavior, so
            // byte equality proves ReloadSceneWithoutSave ran instead.
            Assert.Equal(before, after);
            Assert.Contains("GhostBehavior", after, StringComparison.Ordinal);
        }
        finally
        {
            service.UnloadCurrentAssembly();
        }
    }

    [Fact]
    public void DefaultBuildRunnerFailsGracefullyWithoutGameplayProject()
    {
        // No Source/<name>.Gameplay csproj exists in the fixture; the default
        // runner must return an honest failure without spawning dotnet.
        var service = new GameplayScriptService(_session, _eventBus);

        var result = service.Reload("test.reload");

        Assert.False(result.Built);
        Assert.Contains("Could not find project file", result.Issue, StringComparison.Ordinal);
        Assert.False(result.SceneReloaded);
    }

    [Fact]
    public void EnsureAssemblyLoadedIsNoOpWithoutBuiltDll()
    {
        Assert.False(_service.EnsureAssemblyLoaded(_root, "Demo"));
        Assert.False(_service.IsAssemblyLoaded);
    }

    private async Task<CommandResult> Dispatch(string id, object input)
        => await _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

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
