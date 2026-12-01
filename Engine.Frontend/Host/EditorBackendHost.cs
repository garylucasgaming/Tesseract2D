using System.Collections.Concurrent;
using System.Text.Json;
using Editor.Backend.Audio;
using Editor.Backend.Assets;
using Editor.Backend.Commands;
using Editor.Backend.Content;
using Editor.Backend.Databases;
using Editor.Backend.Events;
using Editor.Backend.Files;
using Editor.Backend.Input;
using Editor.Backend.Logging;
using Editor.Backend.Maps;
using Editor.Backend.Properties;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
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
    private bool _disposed;

    public EditorBackendHost(string settingsPath)
        : this(new UserSettingsService(settingsPath), null, null)
    {
    }

    public EditorBackendHost(
        Func<IInputSource>? inputSourceFactory = null,
        IContentBuildService? contentBuildService = null)
        : this(new UserSettingsService(), inputSourceFactory, contentBuildService)
    {
    }

    private EditorBackendHost(
        UserSettingsService settings,
        Func<IInputSource>? inputSourceFactory,
        IContentBuildService? contentBuildService)
    {
        _contentBuildService = contentBuildService ?? new EditorContentBuildService();
        Settings = settings;
        EntityIcons = new EntityIconService(Settings);
        EventBus = new EventBus();
        Dirty = new DirtyState(EventBus);
        Undo = new UndoStack();
        Logs = new LogBridge(EventBus);

        var toolsDirectory = Path.Combine(AppContext.BaseDirectory, "Tools");
        var builtInDirectory = Path.Combine(toolsDirectory, "builtins");
        Tools = new ToolRegistry(ToolManifestLoader.LoadDirectory(builtInDirectory), new[] { toolsDirectory });
        var recycleBin = new RecycleBinDeleter();
        Projects = new ProjectService(Settings, recycleBin);
        SceneSession = new EditorSceneSession(Settings, inputSourceFactory, Dirty);
        ViewportModes = new ViewportToolModeService();
        ViewportFrames = new EditorViewportFrameSource(SceneSession);
        ToolSession = new ToolSession(Tools, Settings, EventBus);
        Func<string, GameObject?> resolveEntity = entityId =>
            SceneSession.TryGetEntity(entityId, out var entity) ? entity : null;
        Properties = new PropertySchemaService(resolveEntity);

        Catalog = new CommandCatalog();
        ProjectCommands.Register(Catalog, Projects);
        SettingsCommands.Register(Catalog, Settings);
        EntityIconCommands.Register(Catalog, EntityIcons, SceneSession);
        HierarchyOrderCommands.Register(Catalog, new HierarchyOrderService(Settings), SceneSession);
        SceneCommands.Register(Catalog, SceneSession);
        new ProjectFileCommands(SceneSession, recycleBin).Register(Catalog);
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
        AssetKeyCommands.Register(Catalog, SceneSession);
        ProjectSettingsCommands.Register(Catalog, SceneSession);
        ComponentCommands.Register(Catalog, SceneSession);
        SpritesheetCommands.Register(Catalog, new SpritesheetToolService(SceneSession));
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
        LogCommands.Register(Catalog, Logs);
        Dispatcher = new CommandDispatcher(
            Catalog,
            EventBus,
            Dirty,
            Undo,
            tools: Tools,
            modeGuard: new EditorModeGuard(() => SceneSession.SimulationMode));

        var catalogIds = Catalog.DescribeAsync().GetAwaiter().GetResult().Select(metadata => metadata.Id);
        RegisteredCommandIds = Array.AsReadOnly(new[] { DescribeCommandId }.Concat(catalogIds).ToArray());

        _eventSubscription = EventBus.Subscribe(OnEditorEvent);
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
            RequestContentBuild(project.RootPath);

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

        try
        {
            SceneSession.Clear();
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
