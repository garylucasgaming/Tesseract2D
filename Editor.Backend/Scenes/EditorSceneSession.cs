using System.Reflection;
using Editor.Backend.Projects;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Editor.Backend.Scenes;

/// <summary>
/// Owns the currently open editor project and its one loaded scene. All public
/// results are DTOs; engine scene and object instances stay inside the backend.
/// </summary>
public sealed class EditorSceneSession
{
    private const string NoSceneStatus = "No scene open";

    private readonly object _frameLock = new();
    private readonly UserSettingsService _settings;
    private readonly DirtyState? _dirty;
    private readonly HierarchyOrderService _hierarchyOrder;
    private readonly EditorViewportFrameRenderer _viewportRenderer = new();
    private readonly Func<IInputSource> _inputSourceFactory;
    private string? _rootPath;
    private ProjectInfoDto? _project;
    private SceneCatalog? _catalog;
    private GameHost? _host;
    private string? _activeScenePath;
    private string? _selectedId;
    private string _simulationMode = SimulationModes.Editor;
    private string _viewportMode = ViewportToolModes.Translate;
    private string? _snapshotPath;

    public EditorSceneSession(
        UserSettingsService settings,
        Func<IInputSource>? inputSourceFactory = null,
        DirtyState? dirty = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _hierarchyOrder = new HierarchyOrderService(settings);
        _inputSourceFactory = inputSourceFactory ?? (() => new NullInputSource());
        _dirty = dirty;
    }

    public string? ActiveScenePath
    {
        get { lock (_frameLock) return _activeScenePath; }
    }

    public string SimulationMode
    {
        get { lock (_frameLock) return _simulationMode; }
    }

    public string ViewportMode
    {
        get { lock (_frameLock) return _viewportMode; }
    }

    public void SetViewportMode(string mode)
    {
        lock (_frameLock)
            _viewportMode = string.IsNullOrWhiteSpace(mode) ? ViewportToolModes.Translate : mode;
    }

    public void OpenProject(ProjectInfoDto project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(project.RootPath))
        {
            throw new ArgumentException("A project root path is required.", nameof(project));
        }

        var rootPath = Path.GetFullPath(project.RootPath);
        var catalogEntries = (project.RegisteredScenes ?? Array.Empty<string>())
            .Where(scenePath => !string.IsNullOrWhiteSpace(scenePath))
            .Select(scenePath => new SceneCatalogEntry(
                Path.GetFileNameWithoutExtension(scenePath),
                scenePath))
            .ToList();

        if (catalogEntries.Count == 0)
        {
            throw new InvalidOperationException(
                $"Project '{rootPath}' has no registered scenes.");
        }

        var startupScenePath = ResolveStartupScenePath(project.StartupScenePath, rootPath);
        var catalog = new SceneCatalog(catalogEntries, rootPath, startupScenePath);
        var lastUsed = _settings.GetLastUsedSceneAsync(rootPath).GetAwaiter().GetResult();
        var initial = catalog.ResolveInitial(lastUsed)
            ?? throw new InvalidOperationException(
                $"Startup scene '{project.StartupScenePath}' is not registered in project '{rootPath}'.");

        GameHost host;
        try
        {
            host = LoadHost(rootPath, initial.Path, project.Name);
        }
        catch (Exception ex)
        {
            Log.Error(
                $"[SceneSession] Failed to open initial scene '{initial.Path}': {ex.Message}",
                source: "SceneSession",
                category: "Scene",
                data: new Dictionary<string, object?>
                {
                    ["scenePath"] = initial.Path,
                    ["error"] = ex.Message,
                });
            throw new InvalidOperationException(
                $"[SceneSession] Failed to open initial scene '{initial.Path}'.",
                ex);
        }

        Commit(rootPath, project, catalog, host, initial.Path);
    }

    public void Clear()
    {
        GameHost? previous;
        lock (_frameLock)
        {
            previous = _host;
            _rootPath = null;
            _project = null;
            _catalog = null;
            _host = null;
            _activeScenePath = null;
            _selectedId = null;
            _simulationMode = SimulationModes.Editor;
            _snapshotPath = null;
        }

        previous?.Shutdown();
    }

    public SceneListDto ListScenes()
    {
        if (_rootPath is null || _catalog is null)
        {
            return new SceneListDto(string.Empty, null, Array.Empty<SceneSummaryDto>());
        }

        var summaries = _catalog.Entries
            .Select(entry => new SceneSummaryDto(entry.Name, entry.Path))
            .ToList();
        return new SceneListDto(_rootPath, _activeScenePath, summaries);
    }

    public SceneActivationDto Activate(string scenePath)
    {
        EnsureProjectOpen();
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            throw new ArgumentException("A scene path is required.", nameof(scenePath));
        }

        if (!_catalog!.TryGet(scenePath, out var entry))
        {
            var message = $"[SceneSession] Scene '{scenePath}' is not registered in project '{_rootPath}'.";
            Log.Error(
                message,
                source: "SceneSession",
                category: "Scene",
                data: new Dictionary<string, object?> { ["scenePath"] = scenePath });
            throw new InvalidOperationException(message);
        }

        GameHost host;
        try
        {
            host = LoadHost(_rootPath!, entry.Path, _project!.Name);
        }
        catch (Exception ex)
        {
            Log.Error(
                $"[SceneSession] Failed to open scene '{scenePath}': {ex.Message}",
                source: "SceneSession",
                category: "Scene",
                data: new Dictionary<string, object?>
                {
                    ["scenePath"] = scenePath,
                    ["error"] = ex.Message,
                });
            throw new InvalidOperationException(
                $"[SceneSession] Failed to open scene '{scenePath}'.",
                ex);
        }

        Commit(_rootPath!, _project!, _catalog, host, entry.Path);

        var settings = _settings.LoadAsync().GetAwaiter().GetResult();
        settings.LastUsedSceneByProject[_rootPath!] = entry.Path;
        _settings.SaveAsync(settings).GetAwaiter().GetResult();

        return new SceneActivationDto(_rootPath!, entry.Path, entry.Name);
    }

    public SceneHierarchyDto GetHierarchy()
    {
        if (_host?.Scene is not GameScene scene || _activeScenePath is null)
        {
            return new SceneHierarchyDto(
                null,
                null,
                false,
                NoSceneStatus,
                _selectedId,
                Array.Empty<SceneEntityDto>());
        }

        var entities = new List<SceneEntityDto>();
        var visited = new HashSet<Guid>();
        var roots = scene.Entities.GetSerializableEntities()
            .Where(entity => entity is not null && (entity.Parent is null || entity.ParentId == Guid.Empty))
            .OrderBy(entity => entity.Name, StringComparer.Ordinal)
            .ThenBy(entity => entity.Id.ToString("D"), StringComparer.Ordinal)
            .ToList();

        foreach (var root in roots)
        {
            Emit(root, null, 0);
        }

        var orderedIds = _hierarchyOrder.ApplyOrder(
            _activeScenePath,
            entities.Select(entity => entity.Id).ToArray());
        var ranks = orderedIds
            .Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => pair.index, StringComparer.Ordinal);
        var byParent = entities.ToLookup(entity => entity.ParentId);
        var orderedEntities = new List<SceneEntityDto>();
        var emitted = new HashSet<string>(StringComparer.Ordinal);

        AppendOrdered(null, 0);
        foreach (var entity in entities.Where(entity => !emitted.Contains(entity.Id)))
        {
            emitted.Add(entity.Id);
            orderedEntities.Add(entity);
        }

        var finalEntities = orderedEntities
            .Select((entity, index) => entity with { Order = index })
            .ToArray();

        var sceneName = _catalog?.Entries
                            .FirstOrDefault(entry => string.Equals(
                                entry.Path,
                                _activeScenePath,
                                StringComparison.OrdinalIgnoreCase))
                            ?.Name
                        ?? Path.GetFileNameWithoutExtension(_activeScenePath);

        return new SceneHierarchyDto(
            sceneName,
            _activeScenePath,
            true,
            null,
            _selectedId,
            finalEntities);

        void AppendOrdered(string? parentId, int depth)
        {
            foreach (var entity in byParent[parentId]
                         .OrderBy(entity => ranks.TryGetValue(entity.Id, out var rank) ? rank : int.MaxValue)
                         .ThenBy(entity => entity.Id, StringComparer.Ordinal))
            {
                if (!emitted.Add(entity.Id))
                {
                    continue;
                }

                orderedEntities.Add(entity with { Depth = depth });
                AppendOrdered(entity.Id, depth + 1);
            }
        }

        void Emit(GameObject gameObject, string? parentId, int depth)
        {
            if (gameObject is null || !visited.Add(gameObject.Id))
            {
                return;
            }

            var componentTypeNames = gameObject.Components.Values
                .Where(component => component is not null)
                .Select(component => component.GetType().Name)
                .OrderBy(typeName => typeName, StringComparer.Ordinal)
                .ToList();

            var id = gameObject.Id.ToString("D");
            entities.Add(new SceneEntityDto(
                id,
                gameObject.Name ?? string.Empty,
                parentId,
                entities.Count,
                depth,
                gameObject.isActive,
                componentTypeNames));

            foreach (var child in gameObject.Children)
            {
                Emit(child, id, depth + 1);
            }
        }
    }

    public SelectionDto SetSelection(string? id)
    {
        _selectedId = string.IsNullOrWhiteSpace(id) ? null : id;
        return GetSelection();
    }

    public SelectionDto GetSelection() => new(_selectedId);

    /// <summary>
    /// Lists concrete component types the inspector may attach. This mirrors the
    /// frozen WinForms dropdown's core/gameplay type discovery while excluding the
    /// mandatory TransformComponent and types that cannot be constructed.
    /// </summary>
    public ComponentTypeListDto ListComponentTypes()
    {
        EnsureProjectOpen();

        var types = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(GetLoadableTypes)
            .Where(IsEditableComponentType)
            .GroupBy(type => type.FullName ?? type.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .Select(type => new ComponentTypeDto(type.Name, type.FullName ?? type.Name))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ThenBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();

        return new ComponentTypeListDto(types);
    }

    /// <summary>
    /// Attaches a new component instance to the selected live entity and returns
    /// the refreshed hierarchy DTO consumed by the React inspector.
    /// </summary>
    public SceneHierarchyDto AddComponent(string entityId, string componentType)
    {
        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, entityId);
        var type = ResolveEditableComponentType(componentType);

        if (entity.Components.Values.Any(component => component is not null && component.GetType() == type))
        {
            throw new InvalidOperationException($"Component '{type.Name}' is already attached to '{entity.Name}'.");
        }

        if (Activator.CreateInstance(type) is not GameComponent component)
        {
            throw new InvalidOperationException($"Component type '{type.FullName}' could not be instantiated.");
        }

        entity.AddComponent(component);
        _selectedId = entity.Id.ToString("D");
        return GetHierarchy();
    }

    /// <summary>
    /// Detaches an editable component while preserving the mandatory TransformComponent.
    /// </summary>
    public SceneHierarchyDto RemoveComponent(string entityId, string componentType)
    {
        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, entityId);
        var type = ResolveEditableComponentType(componentType);
        var component = entity.Components.Values
            .FirstOrDefault(candidate => candidate is not null && candidate.GetType() == type)
            ?? throw new InvalidOperationException($"Component '{type.Name}' is not attached to '{entity.Name}'.");

        entity.RemoveComponent(component);
        _selectedId = entity.Id.ToString("D");
        return GetHierarchy();
    }

    /// <summary>
    /// Creates an entity in the active scene. A parented entity inherits the
    /// parent's coordinates through <see cref="GameObject.SetParent"/> exactly as
    /// the frozen WinForms "Create Empty" handler does; a root entity is pinned to
    /// the origin. This is the only place that performs the live mutation.
    /// </summary>
    public SceneHierarchyDto AddEntity(string name, string? parentId)
    {
        var scene = RequireActiveScene();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Entity name cannot be blank.", nameof(name));
        }

        var cleanName = name.Trim();
        var parent = string.IsNullOrWhiteSpace(parentId) ? null : RequireEntity(scene, parentId!);
        var entity = parent is null
            ? scene.Spawn(cleanName)
            : scene.Spawn(cleanName, parent);

        if (parent is null)
        {
            entity.GetComponent<TransformComponent>()!.WorldPosition = new Microsoft.Xna.Framework.Vector2(0f, 0f);
        }

        _selectedId = entity.Id.ToString("D");
        return GetHierarchy();
    }

    /// <summary>
    /// Renames a live entity. Blank names are rejected before mutation, matching
    /// the WinForms label-edit validation.
    /// </summary>
    public SceneHierarchyDto RenameEntity(string id, string name)
    {
        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, id);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Entity name cannot be blank.", nameof(name));
        }

        entity.Name = name.Trim();
        return GetHierarchy();
    }

    /// <summary>
    /// Reparents a live entity. Self-parenting and descendant targets are rejected
    /// before mutation. Coordinates are deliberately left unchanged:
    /// <see cref="GameObject.SetParent"/> recalculates the child's offsets, which
    /// is the behavior the WinForms drag/drop handler relies on.
    /// </summary>
    public SceneHierarchyDto ReparentEntity(string id, string? parentId)
    {
        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, id);
        var parent = string.IsNullOrWhiteSpace(parentId) ? null : RequireEntity(scene, parentId!);

        if (parent is not null && (ReferenceEquals(parent, entity) || IsDescendant(parent, entity)))
        {
            throw new InvalidOperationException("An entity cannot be parented to itself or to one of its descendants.");
        }

        entity.SetParent(parent);
        return GetHierarchy();
    }

    /// <summary>
    /// Destroys an entity and its descendants deepest-first, mirroring the
    /// WinForms cascade. Components are not stripped individually; the mandatory
    /// TransformComponent stays with the removed object.
    /// </summary>
    public SceneHierarchyDto DeleteEntity(string id)
    {
        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, id);

        var ordered = new List<GameObject>();
        var removedIds = new HashSet<string>(StringComparer.Ordinal);
        CollectForDeletion(entity, ordered, removedIds);
        foreach (var target in ordered)
        {
            target.Destroy();
        }

        if (_selectedId is not null && removedIds.Contains(_selectedId))
        {
            _selectedId = null;
        }

        return GetHierarchy();
    }

    public SimulationStateDto GetSimulationState()
    {
        lock (_frameLock)
            return new SimulationStateDto(_simulationMode, _activeScenePath, _snapshotPath);
    }

    /// <summary>
    /// Saves the canonical active scene before entering play mode. Resuming from
    /// pause repeats that save so paused edits become the baseline Stop restores.
    /// </summary>
    public SimulationStateDto Play()
    {
        EnsureProjectOpen();
        if (_host!.Scene is null)
        {
            throw new InvalidOperationException("[SceneSession] No active scene to play.");
        }

        if (_simulationMode == SimulationModes.Playing)
            return GetSimulationState();

        SaveScene("simulation.play");
        _snapshotPath = _activeScenePath;
        SetSimulationMode(SimulationModes.Playing);
        return GetSimulationState();
    }

    /// <summary>
    /// Persists the live scene at its canonical project-relative path in response
    /// to an explicit editor save, including sibling map files written by the
    /// serializer, and clears editor dirty state under the given source.
    /// </summary>
    public void SaveScene(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("A save source is required.", nameof(source));
        }

        EnsureProjectOpen();
        if (_host!.Scene is null)
        {
            throw new InvalidOperationException("[SceneSession] No active scene to save.");
        }

        var fullPath = ResolveFullPath(_rootPath!, _activeScenePath!);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(_host!.Scene!, fullPath);
        _dirty?.MarkClean(source);
    }

    /// <summary>
    /// Suspends play-only systems without changing the live scene or baseline path.
    /// </summary>
    public SimulationStateDto Pause()
    {
        EnsureProjectOpen();
        if (_simulationMode != SimulationModes.Playing)
        {
            throw new InvalidOperationException("Simulation is not running.");
        }

        SetSimulationMode(SimulationModes.Paused);
        return GetSimulationState();
    }

    /// <summary>
    /// Reloads the canonical active scene into a fresh host. A load failure leaves
    /// the current scene and baseline path untouched, matching the WinForms fallback.
    /// </summary>
    public SimulationStateDto Stop()
    {
        EnsureProjectOpen();
        if (_simulationMode == SimulationModes.Editor && _snapshotPath is null)
            return GetSimulationState();

        var restorePath = _activeScenePath;
        if (string.IsNullOrWhiteSpace(restorePath))
        {
            throw new InvalidOperationException("[SceneSession] No recorded scene to restore.");
        }

        GameHost host;
        try
        {
            host = LoadHost(_rootPath!, restorePath, _project!.Name);
        }
        catch (Exception ex)
        {
            Log.Error(
                $"[SceneSession] Failed to restore scene '{restorePath}' on stop: {ex.Message}",
                source: "SceneSession",
                category: "Scene",
                data: new Dictionary<string, object?>
                {
                    ["scenePath"] = restorePath,
                    ["error"] = ex.Message,
                });
            throw new InvalidOperationException(
                $"[SceneSession] Failed to restore scene '{restorePath}' on stop.",
                ex);
        }

        Commit(_rootPath!, _project!, _catalog!, host, _activeScenePath!);
        _snapshotPath = null;
        SetSimulationMode(SimulationModes.Editor);
        return GetSimulationState();
    }

    /// <summary>
    /// Resolves the active scene's database container for backend database commands.
    /// The engine manager itself never leaves the backend.
    /// </summary>
    public DatabaseManager RequireDatabaseManager()
        => _host?.Scene?.Database
           ?? throw new InvalidOperationException("[SceneSession] No active scene database container is available.");

    /// <summary>
    /// Resolves the project root and the manifest-aware databases root for canonical
    /// database save paths. Both are derived from the host-owned context.
    /// </summary>
    public string RequireProjectRootPath()
        => string.IsNullOrWhiteSpace(_rootPath)
            ? throw new InvalidOperationException("No project is open.")
            : _rootPath!;

    public string RequireDatabasesRootPath()
    {
        var rootPath = RequireProjectRootPath();
        return ProjectLayout.GetDatabasesPath(rootPath, _host?.Context.CurrentProjectManifest);
    }

    /// <summary>
    /// Resolves the open project's Prefabs assets folder through the host context
    /// (<see cref="EngineContext.PrefabsPath"/>). The context instance stays
    /// inside the backend; callers only receive the resolved path.
    /// </summary>
    public string RequirePrefabsRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.PrefabsPath;
    }

    /// <summary>
    /// Resolves the open project's Assets root through the host context
    /// (<see cref="EngineContext.AssetsPath"/>), e.g.
    /// <c>Content/Assets</c>. Texture keys resolve under <c>Textures</c>.
    /// </summary>
    public string RequireAssetsRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.AssetsPath;
    }

    /// <summary>
    /// Resolves the open project's Spritesheets assets folder through the host
    /// context (<see cref="EngineContext.SpritesheetsPath"/>).
    /// </summary>
    public string RequireSpritesheetsRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.SpritesheetsPath;
    }

    /// <summary>
    /// Resolves the manifest for the open project from the host-owned context,
    /// falling back to the canonical on-disk manifest when the headless host was
    /// loaded through a direct scene path. The manifest instance stays in the
    /// backend; callers use it only for ProjectLayout path resolution.
    /// </summary>
    public ProjectManifest RequireProjectManifest()
    {
        var rootPath = RequireProjectRootPath();
        return _host?.Context.CurrentProjectManifest
               ?? ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(rootPath));
    }

    /// <summary>
    /// Persists the open project's manifest (rendering settings, registered
    /// scenes, startup selection) to its canonical on-disk path and returns that
    /// path. This is the <c>project.save</c> write.
    /// </summary>
    public string SaveProjectManifest()
    {
        var rootPath = RequireProjectRootPath();
        var manifest = RequireProjectManifest();
        var manifestPath = ProjectLayout.GetManifestPath(rootPath);
        ProjectManifestSerializer.Save(manifestPath, manifest);
        return manifestPath;
    }

    /// <summary>
    /// Replaces the live host context's manifest so engine consumers (viewport
    /// letterbox, asset paths) pick up project settings without reopening the
    /// project. The caller has already persisted the manifest if desired.
    /// </summary>
    public void ApplyProjectManifest(ProjectManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        EnsureProjectOpen();
        _host!.Context.CurrentProjectManifest = manifest;
    }

    /// <summary>
    /// Resolves one consistent host/session/scene/mode tuple for the viewport.
    /// Returns no frame until a project and an active scene are open.
    /// </summary>
    internal bool TryGetViewportFrame(out EditorViewportFrame frame)
    {
        GameHost host;
        SessionGlobals session;
        GameScene scene;
        string rootPath;
        bool playModeActive;
        string? selectedId;
        string gizmoMode;
        lock (_frameLock)
        {
            var candidate = _host;
            if (candidate is null ||
                candidate.Scene is not GameScene activeScene ||
                string.IsNullOrWhiteSpace(_rootPath) ||
                _activeScenePath is null)
            {
                frame = default;
                return false;
            }

            host = candidate;
            session = candidate.Session;
            scene = activeScene;
            rootPath = _rootPath;
            playModeActive = _simulationMode == SimulationModes.Playing;
            selectedId = _selectedId;
            gizmoMode = _viewportMode;
        }

        var manifest = host.Context.CurrentProjectManifest
                       ?? ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(rootPath));
        frame = new EditorViewportFrame(
            host,
            session,
            scene,
            playModeActive,
            Path.Combine(ProjectLayout.GetContentPath(rootPath, manifest), "Bin", "Content"),
            selectedId,
            gizmoMode);
        return true;
    }

    internal void SetViewportRenderer(Action<GameScene, SessionGlobals> handler)
        => _viewportRenderer.SetHandler(handler);

    /// <summary>
    /// Resolves a live entity for backend property commands. The engine instance
    /// itself never leaves the backend.
    /// </summary>
    public bool TryGetEntity(string entityId, out GameObject? entity)
    {
        entity = null;
        if (_host?.Scene is not GameScene scene || !Guid.TryParse(entityId, out var id))
        {
            return false;
        }

        entity = scene.Entities.GetSerializableEntities()
            .FirstOrDefault(candidate => candidate is not null && candidate.Id == id);
        return entity is not null;
    }

    /// <summary>
    /// Resolves a live component for backend property commands. Returns DTOs through
    /// the commands; the engine instance itself never leaves the backend.
    /// </summary>
    public bool TryGetComponent(string entityId, string componentTypeName, out GameComponent? component)
    {
        component = null;
        if (_host?.Scene is not GameScene scene || !Guid.TryParse(entityId, out var id))
        {
            return false;
        }

        var entity = scene.Entities.GetSerializableEntities()
            .FirstOrDefault(candidate => candidate is not null && candidate.Id == id);
        if (entity?.Components is null)
        {
            return false;
        }

        component = entity.Components.Values.FirstOrDefault(candidate => candidate is not null &&
            (string.Equals(candidate.GetType().Name, componentTypeName, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(candidate.GetType().FullName, componentTypeName, StringComparison.OrdinalIgnoreCase)));
        return component is not null;
    }

    private void SetSimulationMode(string mode)
    {
        lock (_frameLock)
            _simulationMode = mode;
    }

    private void EnsureProjectOpen()
    {
        if (_rootPath is null || _project is null || _catalog is null || _host is null)
        {
            throw new InvalidOperationException("No project is open.");
        }
    }

    /// <summary>
    /// Resolves the live scene for backend-only services. Engine scene instances never
    /// leave the backend: commands turn them into DTOs before returning to the frontend.
    /// </summary>
    public GameScene RequireActiveScene()
    {
        EnsureProjectOpen();
        return _host!.Scene ?? throw new InvalidOperationException("[SceneSession] No active scene to edit.");
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(type => type is not null).Select(type => type!);
        }
        catch (Exception)
        {
            // Assemblies that cannot be reflected cannot contribute component types.
            return Array.Empty<Type>();
        }
    }

    private static bool IsEditableComponentType(Type? type)
        => type is not null &&
           type.IsClass &&
           !type.IsAbstract &&
           !type.IsGenericTypeDefinition &&
           type.IsSubclassOf(typeof(GameComponent)) &&
           type != typeof(TransformComponent) &&
           type.GetConstructor(Type.EmptyTypes) is not null;

    private static Type ResolveEditableComponentType(string componentType)
    {
        if (string.IsNullOrWhiteSpace(componentType))
        {
            throw new ArgumentException("A component type is required.", nameof(componentType));
        }

        var type = TypeResolver.FindType(componentType, typeof(GameComponent));
        if (!IsEditableComponentType(type))
        {
            throw new InvalidOperationException($"Unknown or unsupported component type '{componentType}'.");
        }

        return type!;
    }

    private static GameObject RequireEntity(GameScene scene, string id)
    {
        if (!Guid.TryParse(id, out var entityId))
        {
            throw new InvalidOperationException($"Unknown entity id '{id}'.");
        }

        return scene.Entities.GetSerializableEntities()
                   .FirstOrDefault(entity => entity is not null && entity.Id == entityId)
               ?? throw new InvalidOperationException($"Unknown entity id '{id}'.");
    }

    private static bool IsDescendant(GameObject candidate, GameObject ancestor)
    {
        var visited = new HashSet<GameObject>();
        var current = candidate.Parent;
        while (current is not null && visited.Add(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current.Parent;
        }

        return false;
    }

    private static void CollectForDeletion(
        GameObject entity,
        List<GameObject> ordered,
        HashSet<string> removedIds)
    {
        foreach (var child in entity.Children.ToList())
        {
            CollectForDeletion(child, ordered, removedIds);
        }

        ordered.Add(entity);
        removedIds.Add(entity.Id.ToString("D"));
    }

    private void Commit(
        string rootPath,
        ProjectInfoDto project,
        SceneCatalog catalog,
        GameHost host,
        string scenePath)
    {
        GameHost? previous;
        lock (_frameLock)
        {
            previous = _host;
            _rootPath = rootPath;
            _project = project;
            _catalog = catalog;
            _host = host;
            _activeScenePath = scenePath;
            _selectedId = null;
        }

        previous?.Shutdown();
    }

    private GameHost LoadHost(string rootPath, string scenePath, string projectName)
    {
        var fullPath = ResolveFullPath(rootPath, scenePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                $"[SceneSession] Scene file not found: '{scenePath}'.",
                fullPath);
        }

        var context = new EngineContext
        {
            CurrentProjectRoot = rootPath,
            CurrentProjectName = projectName,
            // The host context needs the project manifest so engine consumers read
            // authored project settings (ViewportLayout letterbox target, asset
            // paths). A missing manifest file keeps today's fallback behavior.
            CurrentProjectManifest = TryLoadProjectManifest(rootPath),
        };
        // Ambient engine consumers (AssetManager, Spritesheet fallbacks) read the
        // static current context; the active scene host is the current project.
        EngineContext.Current = context;
        var session = new SessionGlobals(context, _inputSourceFactory());
        var host = new GameHost(context, session, _viewportRenderer);
        try
        {
            _ = host.LoadScene(fullPath);
            return host;
        }
        catch
        {
            host.Shutdown();
            throw;
        }
    }

    private static string ResolveStartupScenePath(string startupScenePath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(startupScenePath))
        {
            return startupScenePath;
        }

        var normalized = SceneCatalog.NormalizePath(startupScenePath);
        if (!Path.IsPathRooted(startupScenePath))
        {
            return normalized;
        }

        var fullPath = Path.GetFullPath(startupScenePath);
        var rootPrefix = Path.TrimEndingDirectorySeparator(rootPath) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        return fullPath[rootPrefix.Length..].Replace('\\', '/');
    }

    private static ProjectManifest? TryLoadProjectManifest(string rootPath)
    {
        try
        {
            return ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(rootPath));
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string ResolveFullPath(string rootPath, string scenePath)    {
        var normalized = SceneCatalog.NormalizePath(scenePath);
        if (Path.IsPathRooted(normalized))
        {
            throw new InvalidOperationException(
                $"[SceneSession] Scene path must be project-relative: '{scenePath}'.");
        }

        return Path.GetFullPath(
            Path.Combine(rootPath, normalized.Replace('/', Path.DirectorySeparatorChar)));
    }
}
