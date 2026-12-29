using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Tasks;
using Editor.Backend.Ai;using Editor.Backend.Audio;
using Editor.Backend.Assets;
using Editor.Backend.Builds;
using Editor.Backend.Commands;
using Editor.Backend.Content;
using Editor.Backend.Databases;
using Editor.Backend.Dialogue;
using Editor.Backend.Diagnostics;
using Editor.Backend.Events;
using Editor.Backend.Files;
using Editor.Backend.Graphs;
using Editor.Backend.Input;
using Editor.Backend.Logging;
using Editor.Backend.Maps;
using Editor.Backend.MultiplayerTest;
using Editor.Backend.PixelArt;
using Editor.Backend.Particles;
using Editor.Backend.Properties;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.SceneGraph;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Scripts;
using Editor.Backend.Shaders;
using Editor.Backend.Curves;
using Editor.Backend.Timelines;
using Editor.Backend.Spritesheets;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Utilities;

namespace Engine.Frontend.Host;

/// <summary>
/// Composition root for the Photino editor. It owns the backend services and the
/// single ProjectOpened hook used to create the editor shell. No WinForms types cross
/// the React DTO bridge; Engine.Core types remain inside this C# composition root.
/// </summary>
public sealed class EditorBackendHost : IDisposable
{
    private const string DescribeCommandId = "command.describe";

    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly IDisposable _eventSubscription;
    private readonly PaintModeCoordinator _paintModeCoordinator;
    private readonly HashSet<string> _shellProjects = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _buildRequests =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly IContentBuildService _contentBuildService;
    private readonly GameplayScriptService _gameplayScripts;
    private readonly GameplayScriptWatcher _scriptWatcher;
    private readonly ShaderSourceWatcher _shaderWatcher;
    private readonly ShaderPreviewService _shaderPreview;
    private readonly AssetNavigationTarget _navigationTarget;
    private readonly AiCommandHost _aiBridge;
    private bool _disposed;

    /// <summary>
    /// Native folder-picker seam for the <c>project.pickFolder</c> command.
    /// The dialog lives in the Windows shell layer, so the shell (Program)
    /// assigns this after construction; unset, the command fails cleanly
    /// instead of blocking the catalog.
    /// </summary>
    public Func<string?>? FolderPicker { get; set; }

    public EditorBackendHost(string settingsPath)
        : this(settingsPath, null, null)
    {
    }

    public EditorBackendHost(
        Func<IInputSource>? inputSourceFactory = null,
        IContentBuildService? contentBuildService = null)
        : this(null, inputSourceFactory, contentBuildService)
    {
    }

    private EditorBackendHost(
        string? settingsPath,
        Func<IInputSource>? inputSourceFactory,
        IContentBuildService? contentBuildService)
    {
        _contentBuildService = contentBuildService ?? new EditorContentBuildService();

        var toolsDirectory = Path.Combine(AppContext.BaseDirectory, "Tools");
        var builtInDirectory = Path.Combine(toolsDirectory, "builtins");
        var builtInManifests = ToolManifestLoader.LoadDirectory(builtInDirectory);
        // Every loaded built-in manifest id joins the persisted-tool gate so its
        // window geometry (and open/visibility state) survives host restarts;
        // project-local and third-party tool ids stay unpersisted.
        var persistedBuiltInToolIds = builtInManifests
            .Select(manifest => manifest.Id)
            .ToList();
        Settings = settingsPath is null
            ? new UserSettingsService(persistedBuiltInToolIds)
            : new UserSettingsService(settingsPath, persistedBuiltInToolIds);
        EntityIcons = new EntityIconService(Settings);
        EventBus = new EventBus();
        Dirty = new DirtyState(EventBus);
        Undo = new UndoStack();
        Logs = new LogBridge(EventBus);

        Tools = new ToolRegistry(builtInManifests, new[] { toolsDirectory });
        var recycleBin = new RecycleBinDeleter();
        // One-click AI setup (ai.setup): needs the command catalog for the
        // project-root command-manifest stamp, so the catalog is created first
        // and the same service instance backs both the command and project.create.
        Catalog = new CommandCatalog();
        var aiSetup = new AiSetupService(
            catalogSnapshot: () => Catalog.DescribeAsync().GetAwaiter().GetResult());
        Projects = new ProjectService(Settings, recycleBin, aiSetup);
        SceneSession = new EditorSceneSession(Settings, inputSourceFactory, Dirty);
        ViewportModes = new ViewportToolModeService();
        ViewportFrames = new EditorViewportFrameSource(SceneSession);
        ToolSession = new ToolSession(Tools, Settings, EventBus);
        Func<string, GameObject?> resolveEntity = entityId =>
            SceneSession.TryGetEntity(entityId, out var entity) ? entity : null;
        Properties = new PropertySchemaService(resolveEntity);

        ProjectCommands.Register(Catalog, Projects, CurrentProjectRoot, CloseProject, () => FolderPicker?.Invoke());
        // One-click AI setup: mutating project-level command (writes into the
        // project root only, never the scene).
        AiSetupCommands.Register(Catalog, aiSetup, CurrentProjectRoot);
        SettingsCommands.Register(Catalog, Settings);
        ThemeCssCommands.Register(Catalog, Settings);
        // Theme ColorPicker EyeDropper fallback: one-shot GDI screen snapshot
        // plus normalized sampling from the frozen preview (Windows only; no
        // global input hooks).
        EyeDropperCommands.Register(Catalog, new EyeDropperCaptureService(new GdiScreenCapture()));
        EntityIconCommands.Register(Catalog, EntityIcons, SceneSession);
        HierarchyOrderCommands.Register(Catalog, new HierarchyOrderService(Settings), SceneSession);
        SceneCommands.Register(Catalog, SceneSession);
        var fileCommands = new ProjectFileCommands(SceneSession, recycleBin);
        fileCommands.Register(Catalog);
        _navigationTarget = new AssetNavigationTarget();
        AssetsNavigationCommands.Register(Catalog, fileCommands, EventBus, _navigationTarget);
        SimulationCommands.Register(Catalog, SceneSession);
        HierarchyCommands.Register(Catalog, SceneSession);
        ViewportCommands.Register(Catalog, ViewportModes);
        TransformCommands.Register(Catalog, SceneSession);
        EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.ViewportModeChanged &&
                editorEvent.Payload.ValueKind == JsonValueKind.Object &&
                editorEvent.Payload.TryGetProperty("mode", out var mode) &&
                mode.ValueKind == JsonValueKind.String)
            {
                SceneSession.SetViewportMode(mode.GetString() ?? ViewportToolModes.Translate);
            }
        });
        EntityCommands.Register(Catalog, SceneSession);
        PrefabCommands.Register(Catalog, SceneSession);
        AudioCommands.Register(Catalog, SceneSession);
        // Chiptune tool (Phase 4b): song assets, preview, WAV export.
        SongCommands.Register(Catalog, new SongToolService(SceneSession));
        // Mixer editor (Phase 4b): project .mixer asset load/save.
        MixerCommands.Register(Catalog, new MixerToolService(SceneSession));
        AssetKeyCommands.Register(Catalog, SceneSession);
        ProjectSettingsCommands.Register(Catalog, SceneSession);
        // Project Settings tool: manifest-level get/save over the loaded
        // manifest (load-modify-save projection; see ProjectManifestCommands).
        ProjectManifestCommands.Register(Catalog, SceneSession);
        ComponentCommands.Register(Catalog, SceneSession);
        // NetworkComponent inspector (Networking plan Phase 1): React-only
        // panel over the session's network.component.get/update commands.
        NetworkComponentCommands.Register(Catalog, SceneSession);
        // Multiplayer settings tool (Networking plan Phase 2): manifest-level
        // session settings get/set (React-only; WinForms frozen).
        MultiplayerSettingsCommands.Register(Catalog, SceneSession);
        LifecycleCommands.Register(Catalog, SceneSession);
        _gameplayScripts = new GameplayScriptService(SceneSession, EventBus);
        ScriptCommands.Register(Catalog, SceneSession, _gameplayScripts);
        // Watchers run on FileSystemWatcher threads; dispatching through the host
        // dispatcher mirrors the gizmo edit path (background-thread command
        // dispatch is an accepted pattern in this host).
        void DispatchFromWatcher(string id)
        {
            // The dispatcher is assigned later in the ctor; the local function only
            // ever runs after construction (watcher threads / project open).
            _ = Dispatcher!.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(new { })));
        }

        _scriptWatcher = new GameplayScriptWatcher(DispatchFromWatcher);
        _shaderWatcher = new ShaderSourceWatcher(DispatchFromWatcher);
        SpritesheetCommands.Register(Catalog, new SpritesheetToolService(SceneSession));
        // Pixel art editor (Phase 1): pixelgrid.v1 documents, validation, PNG export.
        PixelArtCommands.Register(Catalog, new PixelArtToolService(SceneSession));
        CurveCommands.Register(Catalog, new CurveToolService(SceneSession));
        TimelineCommands.Register(Catalog, new TimelineToolService(SceneSession));
        GraphCommands.Register(Catalog, new GraphToolService(SceneSession));
        // Scene Graph tool (Phase 1): read-only projection of the active scene.
        // Phase 5 adds the layout sidecar (scenegraph.layout.*), which shares
        // the same projection service for stale-entry filtering.
        var sceneGraphService = new SceneGraphToolService(SceneSession, Properties);
        SceneGraphCommands.Register(Catalog, sceneGraphService);
        SceneGraphLayoutCommands.Register(Catalog, new SceneGraphLayoutService(SceneSession, sceneGraphService));
        NoiseCommands.Register(Catalog, new NoiseToolService(SceneSession));
        AnimTreeCommands.Register(Catalog, new AnimTreeToolService(SceneSession));
        DialogueCommands.Register(Catalog, new DialogueToolService(SceneSession, Properties));
        // Shader bundle (Phase 4): the reload step is pure backend work.
        ShaderCommands.Register(Catalog, new ShaderReloadService(SceneSession, _contentBuildService));
        // The preview renderer has no catalog command of its own (the
        // shader-preview tool was removed); it stays as the shared
        // RenderTarget→PNG render path used by the JuiceFX tool's
        // juicefx.preview command (JuiceFxPreviewCommands) and is pumped on
        // the viewport thread by FrontendGame.
        _shaderPreview = new ShaderPreviewService(SceneSession);
        // JuiceFX tool (P2): graph CRUD through Editor.Backend, preview through
        // the same B4 render path (temp compile → viewport device → data URL).
        var juiceFxService = new JuiceFxShaderService(SceneSession);
        JuiceFxCommands.Register(Catalog, juiceFxService);
        JuiceFxPreviewCommands.Register(Catalog, juiceFxService, _shaderPreview);
        // AI-bridge scene-view screenshots: same RenderTarget→PNG render path
        // as juicefx.preview (ShaderPreviewService), drained by FrontendGame's
        // Draw; PNG bytes are written to a scratch file, never the response.
        ViewportScreenshotCommands.Register(Catalog, _shaderPreview);
        // Inspector Shader Parameters (P3): reads the @juicefx annotation from
        // the .fx source on disk and edits the typed values on the live
        // ShaderComponent (seed/prune against the annotation).
        ShaderParameterCommands.Register(Catalog, new ShaderParameterService(SceneSession));
        // Particles tool (T2): bursts are a List<ParticleBurst> collection, which
        // the token-based property.set cannot edit; the dedicated particles.bursts.*
        // commands read/write the typed list on the live component.
        ParticleCommands.Register(Catalog, new ParticleBurstService(SceneSession));
        // Particles tool (T3): preview playback controls — play/pause/stop/
        // restart/status + scrub seek on the selected emitter's runtime flags
        // (editor-mode-only, never serialized scene state).
        ParticlePlaybackCommands.Register(Catalog, new ParticlePlaybackService(SceneSession));
        // Particles tool (T5): starter preset library — plain JSON files in the
        // bundle folder (ThemePresetService pattern), applied to the selected
        // GameObject (creates the emitter component when absent).
        ParticlePresetCommands.Register(Catalog, new ParticlePresetService(
            Path.Combine(AppContext.BaseDirectory, "Tools", "builtins", "particles", "presets"),
            SceneSession));
        PropertyCommands.Register(Catalog, Properties, (entityId, componentTypeName) =>
            SceneSession.TryGetComponent(entityId, componentTypeName, out var component) ? component : null,
            resolveEntity);
        DatabaseCommands.Register(Catalog, SceneSession, Properties);
        var mapToolService = MapCommands.RegisterCore(Catalog, SceneSession, ToolSession, ViewportModes);
        _paintModeCoordinator = new PaintModeCoordinator(
            EventBus,
            mapToolService,
            ToolSession,
            ViewportModes,
            SceneSession);
        InputActionCommands.Register(Catalog, SceneSession);
        ToolCommands.Register(Catalog, Tools, ToolSession);
        BuildCommands.Register(Catalog, SceneSession, new ProjectBuildService(_contentBuildService), EventBus);
        MultiplayerTestCommands.Register(Catalog, SceneSession);
        LogCommands.Register(Catalog, Logs);
        ProfilerCommands.Register(Catalog);
        TestRunnerCommands.Register(Catalog);
        RuntimeConsoleCommands.Register(Catalog, SceneSession);
        Dispatcher = new CommandDispatcher(
            Catalog,
            EventBus,
            Dirty,
            Undo,
            tools: Tools,
            modeGuard: new EditorModeGuard(
                () => SceneSession.SimulationMode,
                () => SceneSession.IsSceneSwapInProgress));

        var catalogIds = Catalog.DescribeAsync().GetAwaiter().GetResult().Select(metadata => metadata.Id);
        RegisteredCommandIds = Array.AsReadOnly(new[] { DescribeCommandId }.Concat(catalogIds).ToArray());

        _eventSubscription = EventBus.Subscribe(OnEditorEvent);
        _aiBridge = new AiCommandHost(Dispatcher, AiCommandHost.ResolvePipeName());
        _aiBridge.Start();
    }

    public CommandCatalog Catalog { get; }

    public CommandDispatcher Dispatcher { get; }

    public EventBus EventBus { get; }

    public DirtyState Dirty { get; }

    public UndoStack Undo { get; }

    public UserSettingsService Settings { get; }

    public EntityIconService EntityIcons { get; }

    public ProjectService Projects { get; }

    public EditorSceneSession SceneSession { get; }

    public ViewportToolModeService ViewportModes { get; }

    public IEditorViewportFrameSource ViewportFrames { get; }

    public ToolRegistry Tools { get; }

    public ToolSession ToolSession { get; }

    public LogBridge Logs { get; }

    public PropertySchemaService Properties { get; }

    /// <summary>
    /// The shader-preview render service (Phase 4): registered in the command
    /// catalog and pumped per frame by <see cref="FrontendGame"/>, which owns
    /// the only GL context in the process.
    /// </summary>
    public ShaderPreviewService ShaderPreview => _shaderPreview;

    public IReadOnlyList<string> RegisteredCommandIds { get; }

    /// <summary>
    /// Invoked once per distinct project root. The launcher uses this to create the
    /// editor shell; a repeated open of the same project never creates another shell.
    /// </summary>
    public Action<ProjectInfoDto>? EditorShellRequested { get; set; }

    public async Task InitializeAsync()
    {
        Tools.Reload();
        await ToolSession.InitializeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _scriptWatcher.Dispose();
        _shaderWatcher.Dispose();
        _shaderPreview.Dispose();
        _aiBridge.Dispose();
        _paintModeCoordinator.Dispose();
        _eventSubscription.Dispose();
        Logs.Dispose();
    }

    private void OnEditorEvent(EditorEvent editorEvent)
    {
        switch (editorEvent.Type)
        {
            case EditorEventTypes.ProjectOpened:
            case EditorEventTypes.ProjectCreated:
                HandleProjectOpened(editorEvent);
                break;
            case EditorEventTypes.ProjectDeleted:
                HandleProjectDeleted(editorEvent);
                break;
        }
    }

    private void HandleProjectOpened(EditorEvent editorEvent)
    {
        ProjectInfoDto? project;
        try
        {
            project = editorEvent.Payload.Deserialize<ProjectInfoDto>(PayloadOptions);
        }
        catch (JsonException)
        {
            // Malformed project events never break command dispatch.
            return;
        }

        if (project is null || string.IsNullOrWhiteSpace(project.RootPath))
        {
            return;
        }

        var openSucceeded = false;
        try
        {
            // A pending navigation target canonicalized against the OLD project
            // root must never navigate the new one.
            _navigationTarget.Clear();

            // Project-local tool manifests replace the app-directory fallback so
            // the tool wizard writes into <projectRoot>/Tools; a reset (project
            // deletion below) returns the registry to built-ins-only.
            Tools.SetProjectDirectories(new[] { Path.Combine(project.RootPath, "Tools") });

            // Load (and, when stale, first REBUILD) the gameplay assembly before
            // scene reconstruction so user script types (managers/systems/
            // components in the scene file) resolve during the first import
            // (A29 + open-order fix). Previously the rebuild was kicked in the
            // background after the scenes had loaded; the first import skipped
            // the unknown script components and a save inside the recovery
            // window permanently stripped them from the scene file. A corrupt or
            // in-flight DLL must not block opening the project — degrade to a
            // warning and open without script types.
            try
            {
                if (_gameplayScripts.EnsureFreshAssembly(project.RootPath, project.Name))
                {
                    Log.Info(
                        "[EditorBackendHost] Gameplay script assembly loaded for type discovery.",
                        source: "EditorBackendHost",
                        category: "Scripts",
                        data: new Dictionary<string, object?> { ["rootPath"] = project.RootPath });
                }
            }
            catch (Exception assemblyEx)
            {
                Log.Warning(
                    $"[EditorBackendHost] Gameplay assembly load failed; the project opens without script types: {assemblyEx.Message}",
                    source: "EditorBackendHost",
                    category: "Scripts",
                    data: new Dictionary<string, object?>
                    {
                        ["rootPath"] = project.RootPath,
                        ["error"] = assemblyEx.Message,
                    });
            }

            SceneSession.OpenProject(project);
            openSucceeded = true;
        }
        catch (Exception ex)
        {
            // EditorSceneSession already logs the scene failure; the host only records
            // that navigation could not complete so shell creation still proceeds.
            Log.Warning(
                $"[EditorBackendHost] Failed to load scenes for project '{project.RootPath}': {ex.Message}",
                source: "EditorBackendHost",
                category: "Scene",
                data: new Dictionary<string, object?>
                {
                    ["rootPath"] = project.RootPath,
                    ["error"] = ex.Message,
                });
        }

        if (openSucceeded)
        {
            RequestContentBuild(project.RootPath);
            _scriptWatcher.OnProjectOpened(project.RootPath, project.Name);
            _shaderWatcher.OnProjectOpened(project.RootPath);

            // A34 backstop: only reached when the pre-open rebuild in
            // EnsureFreshAssembly FAILED (e.g. a compile error); a successful
            // pre-open rebuild leaves NeedsRebuild false so this no-ops. Kick
            // the same reload command the watcher uses so a build that succeeds
            // once the user fixes the error still re-loads the scene with the
            // types (a few seconds after open).
            try
            {
                if (_gameplayScripts.NeedsRebuild(project.RootPath, project.Name))
                {
                    Log.Info(
                        "[EditorBackendHost] Gameplay scripts newer than the built assembly; rebuilding in background.",
                        source: "EditorBackendHost",
                        category: "Scripts",
                        data: new Dictionary<string, object?> { ["rootPath"] = project.RootPath });
                    // On a worker thread: the reload handler blocks through the
                    // whole dotnet build, and running it on the launcher thread
                    // would freeze the shell before the editor even loads. A
                    // short delay lets the editor finish navigating first, so
                    // the build's CPU/disk load does not compete with the first
                    // paint.
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2));
                        if (_disposed)
                            return;
                        try
                        {
                            await Dispatcher.DispatchAsync(new CommandRequest(
                                "scripts.reloadTypes",
                                JsonSerializer.SerializeToElement(new { })));
                        }
                        catch (Exception dispatchEx)
                        {
                            Log.Warning(
                                $"[EditorBackendHost] Background gameplay rebuild failed: {dispatchEx.Message}",
                                source: "EditorBackendHost",
                                category: "Scripts");
                        }
                    });
                }
            }
            catch (Exception rebuildEx)
            {
                Log.Warning(
                    $"[EditorBackendHost] Gameplay rebuild check failed: {rebuildEx.Message}",
                    source: "EditorBackendHost",
                    category: "Scripts");
            }
        }

        PublishHierarchyChanged();
        NotifyShell(project);
    }

    private void RequestContentBuild(string projectRoot)
    {
        var key = ContentBuildRoot.Canonicalize(projectRoot);
        if (key.Length == 0 || !_buildRequests.TryAdd(key, 0))
            return;

        try
        {
            var build = _contentBuildService.BuildAsync(projectRoot);
            if (build is null)
            {
                _buildRequests.TryRemove(key, out _);
                return;
            }

            // Observe faults and release the per-root slot without disturbing the
            // hierarchy publication or shell notification that follows this call.
            _ = build.ContinueWith(task =>
            {
                _buildRequests.TryRemove(key, out _);
                if (task.IsFaulted)
                {
                    Log.Error(
                        $"[EditorBackendHost] Content build failed for '{projectRoot}': "
                        + $"{task.Exception?.GetBaseException().Message}",
                        source: "EditorBackendHost",
                        category: "Content",
                        data: new Dictionary<string, object?>
                        {
                            ["rootPath"] = projectRoot,
                        });
                }
            }, TaskContinuationOptions.ExecuteSynchronously);
        }
        catch (Exception ex)
        {
            _buildRequests.TryRemove(key, out _);
            Log.Error(
                $"[EditorBackendHost] Failed to start content build for '{projectRoot}': {ex.Message}",
                source: "EditorBackendHost",
                category: "Content",
                data: new Dictionary<string, object?>
                {
                    ["rootPath"] = projectRoot,
                    ["error"] = ex.Message,
                });
        }
    }

    private void HandleProjectDeleted(EditorEvent editorEvent)
    {
        string? rootPath;
        try
        {
            rootPath = editorEvent.Payload.Deserialize<ProjectRootPayload>(PayloadOptions)?.RootPath;
        }
        catch (JsonException)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return;
        }

        var currentRootPath = SceneSession.ListScenes().RootPath;
        if (string.IsNullOrWhiteSpace(currentRootPath) || !RootsMatch(rootPath, currentRootPath))
        {
            return;
        }

        ResetProjectState(currentRootPath);
    }

    /// <summary>
    /// project.close: tears the open project's session down without deleting
    /// anything on disk, so the shell can return to the launcher and open a
    /// (possibly different) project with a fresh session. Throws when no
    /// project is open so the caller sees a command failure.
    /// </summary>
    private void CloseProject()
    {
        var currentRootPath = SceneSession.ListScenes().RootPath;
        if (string.IsNullOrWhiteSpace(currentRootPath))
        {
            throw new InvalidOperationException("No project is open.");
        }

        ResetProjectState(currentRootPath);
    }

    private string? CurrentProjectRoot()
    {
        var rootPath = SceneSession.ListScenes().RootPath;
        return string.IsNullOrWhiteSpace(rootPath) ? null : rootPath;
    }

    /// <summary>
    /// Shared session teardown for project close and project delete: shuts the
    /// scene host down, clears navigation/tool state, unloads the gameplay
    /// assembly, and forgets the shell activation so re-opening the same root
    /// re-runs the editor shell navigation with a fresh session.
    /// </summary>
    private void ResetProjectState(string currentRootPath)
    {
        try
        {
            SceneSession.Clear();
            _navigationTarget.Clear();
            // The closed project's gameplay assembly must not satisfy the next
            // project's type resolution through the preferred-assembly preference.
            _gameplayScripts.UnloadCurrentAssembly();
            // Nothing is open anymore, so the dirty flag must not leak into the
            // next project's unsaved-changes guard.
            Dirty.MarkClean("project.close");
        }
        catch (Exception ex)
        {
            Log.Warning(
                $"[EditorBackendHost] Failed to clear scene session for '{currentRootPath}': {ex.Message}",
                source: "EditorBackendHost",
                category: "Scene",
                data: new Dictionary<string, object?>
                {
                    ["rootPath"] = currentRootPath,
                    ["error"] = ex.Message,
                });
        }

        foreach (var shellRoot in _shellProjects.Where(root => RootsMatch(root, currentRootPath)).ToList())
        {
            _shellProjects.Remove(shellRoot);
        }

        // The closed project's Tools directory must not leak its manifests into
        // the launcher state; built-ins-only is the baseline between projects.
        Tools.SetProjectDirectories(Array.Empty<string>());

        PublishHierarchyChanged();
    }

    private void PublishHierarchyChanged()
    {
        var hierarchy = SceneSession.GetHierarchy();
        EventBus.Publish(new EditorEvent(
            EditorEventTypes.SceneHierarchyChanged,
            JsonSerializer.SerializeToElement(hierarchy, PayloadOptions),
            "scene.session"));
    }

    private static bool RootsMatch(string payloadRoot, string currentRoot)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(payloadRoot)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentRoot)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private void NotifyShell(ProjectInfoDto project)
    {
        if (!_shellProjects.Add(project.RootPath))
            return;

        EditorShellRequested?.Invoke(project);
    }

    private sealed class ProjectRootPayload
    {
        public string? RootPath { get; set; }
    }
}
