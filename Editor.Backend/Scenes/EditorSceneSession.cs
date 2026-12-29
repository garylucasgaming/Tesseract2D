using System.Reflection;
using System.Text.RegularExpressions;
using Editor.Backend.Projects;
using Editor.Backend.Serialization;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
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
    /// <summary>
    /// Per-entity attach order of component type names, recorded when this
    /// session's component add/remove commands mutate an entity. Entities the
    /// editor never touched fall back to the GameObject's component-table order
    /// at read time. Keyed by entity id ("D" format); entries die with the
    /// entity or the scene (see <see cref="Commit"/>).
    /// </summary>
    private readonly Dictionary<string, List<string>> _componentAttachOrder = new(StringComparer.Ordinal);
    private string _simulationMode = SimulationModes.Editor;
    private string _viewportMode = ViewportToolModes.Translate;
    private string? _snapshotPath;

    /// <summary>
    /// Recovery records of lenient opens (scene files, sibling map files,
    /// database files). Retained until the recovered file is backed up as
    /// <c>&lt;file&gt;.bak</c> (original bytes) before its next save, or a clean
    /// reload of the same scene replaces the record.
    /// </summary>
    private readonly RecoveredLoadRegistry _recoveredLoads = new();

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

    /// <summary>
    /// Registry the scene/database save paths consult to back up recovered
    /// files before overwriting them; also where lenient opens retain their
    /// recovery reports.
    /// </summary>
    public RecoveredLoadRegistry RecoveredLoads => _recoveredLoads;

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
            _componentAttachOrder.Clear();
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

            // Attach order: tracked when this session added/removed components
            // on the entity, otherwise the component-table order — which on
            // disk-loaded scenes is the file order the deserializer inserted
            // (GameObjectSerializer imports components in file order).
            var attachOrder = _componentAttachOrder.TryGetValue(
                gameObject.Id.ToString("D"),
                out var tracked)
                ? tracked.ToList()
                : gameObject.Components.Values
                    .Where(component => component is not null)
                    .Select(component => component.GetType().Name)
                    .ToList();

            var id = gameObject.Id.ToString("D");
            entities.Add(new SceneEntityDto(
                id,
                gameObject.Name ?? string.Empty,
                parentId,
                entities.Count,
                depth,
                gameObject.isActive,
                componentTypeNames,
                attachOrder));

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

        var order = GetOrSeedAttachOrder(entity, type.Name);

        if (Activator.CreateInstance(type) is not GameComponent component)
        {
            throw new InvalidOperationException($"Component type '{type.FullName}' could not be instantiated.");
        }

        entity.AddComponent(component);
        order.Remove(type.Name);
        order.Add(type.Name);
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

        var order = GetOrSeedAttachOrder(entity, type.Name);
        entity.RemoveComponent(component);
        order.Remove(type.Name);
        _selectedId = entity.Id.ToString("D");
        return GetHierarchy();
    }

    /// <summary>
    /// Reads the entity's NetworkComponent for the React inspector's network
    /// section (Networking plan Phase 1). Returns null when no NetworkComponent
    /// is attached — the command layer serializes that as JSON null and the
    /// section shows an attach-first hint instead of fields.
    /// </summary>
    public NetworkComponentDto? GetNetworkComponent(string entityId)
    {
        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, entityId);
        RequireNetworkComponentType();
        var component = FindNetworkComponent(entity);
        if (component is null)
        {
            return null;
        }

        return ReadNetworkDto(component);
    }

    /// <summary>
    /// Writes the three inspector-managed fields on the entity's NetworkComponent
    /// and returns the refreshed DTO. Names are stored as plain component type
    /// names (the picklist's currency, matching <see cref="ListComponentTypes"/>);
    /// a null sync interval clears the override so the session default applies.
    /// </summary>
    public NetworkComponentDto UpdateNetworkComponent(
        string entityId,
        IReadOnlyList<string> syncedComponentTypeNames,
        string? ownership,
        float? syncIntervalOverride)
    {
        ArgumentNullException.ThrowIfNull(syncedComponentTypeNames);

        var scene = RequireActiveScene();
        var entity = RequireEntity(scene, entityId);
        var component = FindNetworkComponent(entity)
            ?? throw new InvalidOperationException(DescribeNetworkAvailability(entity, requireType: true));

        var names = syncedComponentTypeNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (string.IsNullOrWhiteSpace(ownership))
        {
            throw new ArgumentException(
                "A network ownership value is required. Use 'Server' or 'PlayerOwner'.",
                nameof(ownership));
        }

        var ownershipProperty = component.GetType().GetProperty(OwnershipPropertyName, InstancePublic)
            ?? throw new InvalidOperationException($"NetworkComponent does not expose a writable '{OwnershipPropertyName}' property.");
        if (!Enum.TryParse(ownershipProperty.PropertyType, ownership, ignoreCase: true, out var parsedOwnership) ||
            parsedOwnership is null)
        {
            throw new ArgumentException(
                $"Unknown network ownership '{ownership}'. Use 'Server' or 'PlayerOwner'.",
                nameof(ownership));
        }

        if (syncIntervalOverride.HasValue && syncIntervalOverride.Value < 0f)
        {
            throw new ArgumentException(
                "Sync interval cannot be negative; leave the field empty to use the session default.",
                nameof(syncIntervalOverride));
        }

        SetNetworkProperty(component, SyncedNamesPropertyName, names);
        ownershipProperty.SetValue(component, parsedOwnership);
        SetNetworkProperty(component, SyncIntervalPropertyName, syncIntervalOverride);

        return new NetworkComponentDto(names, parsedOwnership.ToString()!, syncIntervalOverride);
    }

    private static NetworkComponentDto ReadNetworkDto(object component)
    {
        var type = component.GetType();
        var names = type.GetProperty(SyncedNamesPropertyName, InstancePublic)?.GetValue(component) as IEnumerable<string>
            ?? Array.Empty<string>();
        var ownership = type.GetProperty(OwnershipPropertyName, InstancePublic)?.GetValue(component)?.ToString()
            ?? nameof(NetworkOwnershipValue.Server);
        var interval = type.GetProperty(SyncIntervalPropertyName, InstancePublic)?.GetValue(component) as float?;

        return new NetworkComponentDto(
            names.ToList(),
            ownership,
            interval);
    }

    /// <summary>
    /// Locates the NetworkComponent on an entity through the session's existing
    /// type-resolution mechanism: <see cref="TypeResolver"/> scans the loaded
    /// AppDomain assemblies, exactly like scene reconstruction and the Add
    /// Component picker do. Returns null both when the Engine.Networking
    /// assembly is not loaded in the editor process and when the entity simply
    /// has no such component; callers disambiguate via
    /// <see cref="DescribeNetworkAvailability"/>.
    /// </summary>
    private static object? FindNetworkComponent(GameObject entity)
    {
        var networkType = TypeResolver.FindType(NetworkComponentTypeName, typeof(GameComponent));
        if (networkType is null)
        {
            return null;
        }

        return entity.Components.Values
            .FirstOrDefault(component => component is not null && networkType.IsInstanceOfType(component));
    }

    private static void SetNetworkProperty(object component, string propertyName, object? value)
    {
        var property = component.GetType().GetProperty(propertyName, InstancePublic)
            ?? throw new InvalidOperationException($"NetworkComponent does not expose a writable '{propertyName}' property.");
        property.SetValue(component, value);
    }

    /// <summary>
    /// Human-facing explanation for a missing NetworkComponent target: the
    /// Engine.Networking assembly may not even be loadable in the editor yet
    /// (it must compile and be referenced by the game host project), vs the
    /// entity just lacking the component.
    /// </summary>
    private string DescribeNetworkAvailability(GameObject entity, bool requireType)
    {
        if (requireType && TypeResolver.FindType(NetworkComponentTypeName, typeof(GameComponent)) is null)
        {
            return "NetworkComponent is unavailable in this editor: the Engine.Networking assembly is not loaded. It must compile and be referenced by the game project before the inspector can configure replication.";
        }

        return $"NetworkComponent is not attached to '{entity.Name}'. Attach it before configuring replication.";
    }

    /// <summary>
    /// Guard for the read command: the type must be resolvable for the panel to
    /// render at all, so a missing assembly surfaces as a clear error instead
    /// of a silent "not attached" hint.
    /// </summary>
    private static void RequireNetworkComponentType()
    {
        if (TypeResolver.FindType(NetworkComponentTypeName, typeof(GameComponent)) is null)
        {
            throw new InvalidOperationException(
                "NetworkComponent is unavailable in this editor: the Engine.Networking assembly is not loaded. It must compile and be referenced by the game project before the inspector can configure replication.");
        }
    }

    private const string NetworkComponentTypeName = "NetworkComponent";
    private const string SyncedNamesPropertyName = "SyncedComponentTypeNames";
    private const string OwnershipPropertyName = "Ownership";
    private const string SyncIntervalPropertyName = "SyncIntervalOverride";
    private const BindingFlags InstancePublic = BindingFlags.Public | BindingFlags.Instance;

    /// <summary>Naming mirror of NetworkComponent.NetworkOwnership for the default label.</summary>
    private enum NetworkOwnershipValue
    {
        Server,
        PlayerOwner,
    }

    /// <summary>
    /// Returns the tracked attach-order list for an entity, seeding it from the
    /// live component table on first mutation so the baseline preserves the
    /// load (file) order. <paramref name="requiredType"/> is the component the
    /// caller is about to add/remove, guaranteed to be present in the seed so
    /// the following list update is well-defined.
    /// </summary>
    private List<string> GetOrSeedAttachOrder(GameObject entity, string requiredType)
    {
        var id = entity.Id.ToString("D");
        if (!_componentAttachOrder.TryGetValue(id, out var order))
        {
            order = entity.Components.Values
                .Where(component => component is not null)
                .Select(component => component.GetType().Name)
                .ToList();
            if (!order.Contains(requiredType))
            {
                order.Add(requiredType);
            }

            _componentAttachOrder[id] = order;
        }

        return order;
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

        foreach (var removedId in removedIds)
        {
            _componentAttachOrder.Remove(removedId);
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
        ProtectRecoveredFiles(fullPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(_host!.Scene!, fullPath);
        _dirty?.MarkClean(source);
    }

    /// <summary>
    /// Persists one live map to its sibling sidecar file — the same canonical
    /// <c>&lt;Scene&gt;_&lt;Map&gt;.yaml</c> path <see cref="SceneSerializer.SaveScene"/>
    /// writes — without touching the scene file, dirty state, or the undo
    /// journal. Map mutations call this save-on-mutation (mirroring how database
    /// commands auto-save their asset), so a mid-session crash loses at most the
    /// last edit instead of everything since the last scene.save.
    ///
    /// Crash-safe: the YAML is written to a <c>.autosave.tmp</c> file first and
    /// only then atomically replaces the sidecar, so a failed or interrupted
    /// write never truncates the previous file; <c>TileMapSerializer.SaveMap</c>
    /// swallows serialization failures, so the temp write is verified before the
    /// swap. A sidecar with a pending lenient-load recovery record is backed up
    /// as <c>&lt;file&gt;.bak</c> first, exactly like an explicit scene.save.
    /// A pending tile-data-grid rebuild (a command.batch deferral) is flushed
    /// before serializing so the persisted grid is current.
    ///
    /// A map no longer in the scene (map.delete) writes nothing: its last
    /// sidecar stays on disk because the stale scene file still references it,
    /// keeping a crash-reload loadable until the next scene.save drops it.
    /// </summary>
    public void SaveMapSidecar(Map map)
    {
        ArgumentNullException.ThrowIfNull(map);
        EnsureProjectOpen();
        var scene = _host?.Scene;
        if (scene is null || string.IsNullOrWhiteSpace(_activeScenePath))
        {
            throw new InvalidOperationException("[SceneSession] No active scene to persist a map sidecar for.");
        }

        if (!scene.SceneMaps.Contains(map))
        {
            return;
        }

        var sceneFullPath = ResolveFullPath(_rootPath!, _activeScenePath!);
        var sceneDir = Path.GetDirectoryName(sceneFullPath)!;
        var mapPath = Path.Combine(sceneDir, SceneSerializer.GetMapFileName(scene.SceneName, map.MapName));
        _recoveredLoads.PrepareSave(mapPath);

        map.FlushPendingTileDataGridRebuild();

        var tempPath = mapPath + ".autosave.tmp";
        TileMapSerializer.SaveMap(map, tempPath);
        var tempInfo = new FileInfo(tempPath);
        if (!tempInfo.Exists || tempInfo.Length == 0)
        {
            TryDelete(tempPath);
            throw new InvalidOperationException(
                $"[SceneSession] Map sidecar save for '{map.MapName}' did not produce a file; the existing sidecar was left untouched.");
        }

        try
        {
            if (File.Exists(mapPath))
            {
                // Atomic swap on the same volume: the live sidecar is only
                // replaced by a fully written temp file.
                File.Replace(tempPath, mapPath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, mapPath);
            }
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>
    /// Retires the orphaned pre-rename sidecar after a map rename persisted the
    /// new <c>&lt;Scene&gt;_&lt;New&gt;.yaml</c>: rewrites the stale on-disk scene
    /// file's <c>TileMapFiles</c> entry from the old derived file name to the new
    /// one, then deletes the old <c>&lt;Scene&gt;_&lt;Old&gt;.yaml</c> file.
    /// Best-effort by design: when the scene file is absent nothing references
    /// the old name, so the old sidecar is retired directly; when the renamed
    /// sidecar is not on disk (a failed command.batch flush), when the old file
    /// name is not present exactly once as a <c>TileMapFiles</c> list entry, or
    /// when the rewrite cannot be swapped in safely, the old sidecar is KEPT,
    /// so a crash-reload still finds the pre-rename data (the previous
    /// no-cleanup behavior) until the next <c>scene.save</c> normalizes the
    /// references.
    /// </summary>
    public void RetireRenamedMapSidecar(string oldMapName, string newMapName)
    {
        EnsureProjectOpen();
        var scene = _host?.Scene;
        if (scene is null || string.IsNullOrWhiteSpace(_activeScenePath))
        {
            throw new InvalidOperationException("[SceneSession] No active scene to retire a renamed map sidecar for.");
        }

        var sceneFullPath = ResolveFullPath(_rootPath!, _activeScenePath!);
        var sceneDir = Path.GetDirectoryName(sceneFullPath)!;
        var oldFileName = SceneSerializer.GetMapFileName(scene.SceneName, oldMapName);
        var newFileName = SceneSerializer.GetMapFileName(scene.SceneName, newMapName);
        if (string.Equals(oldFileName, newFileName, StringComparison.OrdinalIgnoreCase))
        {
            // The derived file name did not change (e.g. "My Map" -> "My_Map").
            return;
        }

        var oldPath = Path.Combine(sceneDir, oldFileName);
        if (!File.Exists(oldPath))
        {
            return;
        }

        // M1 guard: only retire when the renamed sidecar actually reached disk.
        // Inside a command.batch the flush is what writes it, and a failing
        // flush is swallowed (logged) while the retires still run — deleting
        // the old sidecar then would leave neither file on disk.
        var newPath = Path.Combine(sceneDir, newFileName);
        if (!File.Exists(newPath))
        {
            Log.Warning(
                $"[SceneSession] Kept the pre-rename map sidecar '{oldFileName}': the renamed sidecar '{newFileName}' is not on disk (the flush may have failed). The next scene.save or map mutation retries the cleanup.",
                source: "SceneSession",
                category: "Scene");
            return;
        }

        if (!TryPatchTileMapFilesEntry(sceneFullPath, oldFileName, newFileName))
        {
            Log.Warning(
                $"[SceneSession] Kept the pre-rename map sidecar '{oldFileName}': the scene file does not reference it exactly once as a TileMapFiles entry. The next scene.save normalizes the references.",
                source: "SceneSession",
                category: "Scene");
            return;
        }

        // Same recovery contract as SaveMapSidecar: a sidecar with a pending
        // lenient-load recovery record is backed up as '<file>.bak' first.
        _recoveredLoads.PrepareSave(oldPath);
        TryDelete(oldPath);
        Log.Info(
            $"[SceneSession] Retired the orphaned pre-rename map sidecar '{oldFileName}' and rewrote the scene file's TileMapFiles entry to '{newFileName}'.",
            source: "SceneSession",
            category: "Scene");
    }

    /// <summary>
    /// Rewrites the scene file's <c>TileMapFiles</c> list entry for
    /// <paramref name="oldFileName"/> to <paramref name="newFileName"/>,
    /// matching the exact quoted or unquoted list-item line only, and only
    /// after the <c>TileMapFiles:</c> key line so a same-named string elsewhere
    /// in the file cannot count. Line anchors never span newlines
    /// (<c>[ \t]</c> indent + newline-lookahead tails), so blank lines and CRLF
    /// layouts cannot merge lines. Returns false (and writes nothing) unless
    /// the old file name appears exactly once as such a list item. The rewrite
    /// is crash-safe: a verified temp file is swapped in atomically, mirroring
    /// <see cref="SaveMapSidecar"/>.
    /// </summary>
    private static bool TryPatchTileMapFilesEntry(string sceneFullPath, string oldFileName, string newFileName)
    {
        if (!File.Exists(sceneFullPath))
        {
            // Nothing on disk references the old name (the scene was never
            // saved): retiring the old sidecar cannot orphan a reference.
            return true;
        }

        var text = File.ReadAllText(sceneFullPath);
        var keyIndex = text.IndexOf("TileMapFiles:", StringComparison.Ordinal);
        if (keyIndex < 0)
        {
            // Not a serializer-written scene file; do not guess.
            return false;
        }

        var tail = text.Substring(keyIndex);
        var quoted = new Regex(
            @"(?m)^(?<indent>[ \t]*-[ \t]*)""" + Regex.Escape(oldFileName) + @"""[ \t]*(?=\r?\n?$)",
            RegexOptions.CultureInvariant);
        var unquoted = new Regex(
            @"(?m)^(?<indent>[ \t]*-[ \t]*)" + Regex.Escape(oldFileName) + @"[ \t]*(?=\r?\n?$)",
            RegexOptions.CultureInvariant);
        var quotedMatches = quoted.Matches(tail);
        var unquotedMatches = unquoted.Matches(tail);
        if (quotedMatches.Count + unquotedMatches.Count != 1)
        {
            return false;
        }

        var match = quotedMatches.Count == 1 ? quotedMatches[0] : unquotedMatches[0];
        var replacement = match.Groups["indent"].Value + "\"" + newFileName + "\"";
        var patchIndex = keyIndex + match.Index;
        var patched = text.Substring(0, patchIndex) + replacement + text.Substring(patchIndex + match.Length);

        // Atomic swap, mirroring SaveMapSidecar: the live scene file is only
        // replaced by a fully written temp file.
        var tempPath = sceneFullPath + ".autosave.tmp";
        File.WriteAllText(tempPath, patched);
        var tempInfo = new FileInfo(tempPath);
        if (!tempInfo.Exists || tempInfo.Length == 0)
        {
            TryDelete(tempPath);
            return false;
        }

        try
        {
            if (File.Exists(sceneFullPath))
            {
                File.Replace(tempPath, sceneFullPath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, sceneFullPath);
            }
        }
        catch
        {
            TryDelete(tempPath);
            return false;
        }

        return true;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best effort; a leftover .autosave.tmp never affects loads.
        }
    }

    /// <summary>
    /// The open project's name, resolved from the open <see cref="ProjectInfoDto"/>.
    /// Used by gameplay-script consumers that compose manifest-aware paths
    /// (<see cref="ProjectPaths.GetGameplayProjectPath"/>).
    /// </summary>
    public string RequireProjectName()
    {
        EnsureProjectOpen();
        return _project!.Name;
    }

    /// <summary>
    /// True when an active engine scene is loaded (and therefore saveable/reloadable).
    /// </summary>
    public bool HasActiveScene
        => _host?.Scene is not null && !string.IsNullOrWhiteSpace(_activeScenePath);

    /// <summary>
    /// Saves the canonical active scene, then loads it fresh into a new host — the
    /// automatic scene refresh after a gameplay-assembly hot reload (author
    /// decision, 2026-12-01): live instances always come from the currently loaded
    /// script assembly. Selection is preserved because entity GUIDs survive the
    /// save/reload round trip. Callers must not be inside play mode; script reload
    /// commands carry RequiresEditorMode and are dispatcher-gated.
    /// While the swap runs, <see cref="IsSceneSwapInProgress"/> is true and the
    /// dispatcher rejects other mutating commands, so an edit cannot mutate the
    /// outgoing host and be silently lost. Accepted residual (A12 plain-collection
    /// model): a mutating command whose handler already passed the dispatcher's
    /// gate check before the flag was set can still run its body during the swap.
    /// </summary>
    public void SaveAndReloadScene(string source)
    {
        EnsureProjectOpen();
        if (_host!.Scene is null || string.IsNullOrWhiteSpace(_activeScenePath))
        {
            throw new InvalidOperationException("[SceneSession] No active scene to reload.");
        }

        // Playing must not auto-save: the live scene is mid-simulation, and
        // serializing it would bake runtime state (hasStarted, gameplay
        // mutations) over the pre-play baseline that Stop restores. While
        // playing, the swap reloads the last-saved file instead.
        if (_simulationMode != SimulationModes.Playing)
        {
            SaveScene(source);
        }

        ReloadActiveSceneHost();
    }

    /// <summary>
    /// Loads the canonical active scene file fresh into a new host WITHOUT saving
    /// the live scene first — the variant used when the live scene was
    /// reconstructed with skipped components (<see
    /// cref="HasUnresolvedComponentRecoveries"/>). Saving such a scene would
    /// permanently strip the unresolved script components from disk; the intact
    /// file re-resolves against the freshly loaded gameplay assembly instead.
    /// </summary>
    public void ReloadSceneWithoutSave()
    {
        EnsureProjectOpen();
        if (_host!.Scene is null || string.IsNullOrWhiteSpace(_activeScenePath))
        {
            throw new InvalidOperationException("[SceneSession] No active scene to reload.");
        }

        ReloadActiveSceneHost();
    }

    /// <summary>
    /// Shared body of <see cref="SaveAndReloadScene"/> and <see
    /// cref="ReloadSceneWithoutSave"/>: swaps the scene host for a fresh load of
    /// <c>_activeScenePath</c>, preserving selection across the round trip. The
    /// caller decides whether the live scene was saved first; neither the swap
    /// gate nor the reload semantics depend on that choice.
    /// </summary>
    private void ReloadActiveSceneHost()
    {
        lock (_swapGate)
        {
            _sceneSwapInProgress = true;
        }

        try
        {
            var host = LoadHost(_rootPath!, _activeScenePath!, _project!.Name);
            var preserveSelection = _selectedId;
            Commit(_rootPath!, _project!, _catalog!, host, _activeScenePath!);
            _selectedId = preserveSelection;
        }
        finally
        {
            lock (_swapGate)
            {
                _sceneSwapInProgress = false;
            }
        }
    }

    /// <summary>
    /// True when the ACTIVE scene was loaded leniently and its pending recovery
    /// report contains skipped components — the signature of a degraded
    /// reconstruction (e.g. the project reopened before its gameplay assembly
    /// was available, so every user script component was dropped at import,
    /// <c>GameObjectSerializer</c>). A scene in this
    /// state must never be saved: the save would remove the unresolved
    /// components from disk permanently. The marker matches the loader's note
    /// verbatim ("Skipped component: …") — "Skipped property" notes are ordinary
    /// recoveries and do not degrade the component set.
    /// </summary>
    public bool HasUnresolvedComponentRecoveries
    {
        get
        {
            if (_host?.Scene is null || string.IsNullOrWhiteSpace(_activeScenePath) || _rootPath is null)
            {
                return false;
            }

            var report = _recoveredLoads.Peek(ResolveFullPath(_rootPath, _activeScenePath));
            return report is not null && report.Notes.Any(note =>
                note.Contains("Skipped component:", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// True while a scene host swap (save + reload) is in progress; observed by
    /// the dispatcher through <see cref="EditorModeGuard"/>.
    /// </summary>
    public bool IsSceneSwapInProgress
    {
        get { lock (_swapGate) return _sceneSwapInProgress; }
    }

    private readonly object _swapGate = new();
    private bool _sceneSwapInProgress;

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

        // Flip out of Play before the host swap becomes visible to the frame
        // loop; otherwise a frame can observe the fresh host with PlayModeActive
        // still true and run Update before Render wires the ContentManager.
        SetSimulationMode(SimulationModes.Editor);
        Commit(_rootPath!, _project!, _catalog!, host, _activeScenePath!);
        _snapshotPath = null;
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
    /// Resolves the open project's Curves assets folder through the host
    /// context (<see cref="EngineContext.CurvesPath"/>).
    /// </summary>
    public string RequireCurvesRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.CurvesPath;
    }

    /// <summary>
    /// Resolves the open project's Graphs assets folder through the host
    /// context (<see cref="EngineContext.GraphsPath"/>).
    /// </summary>
    public string RequireGraphsRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.GraphsPath;
    }

    /// <summary>
    /// Resolves the open project's Timelines assets folder through the host
    /// context (<see cref="EngineContext.TimelinesPath"/>).
    /// </summary>
    public string RequireTimelinesRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.TimelinesPath;
    }

    /// <summary>
    /// Resolves the open project's AnimTrees assets folder through the host
    /// context (<see cref="EngineContext.AnimTreesPath"/>).
    /// </summary>
    public string RequireAnimTreesRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.AnimTreesPath;
    }

    /// <summary>
    /// Resolves the open project's Noises assets folder through the host
    /// context (<see cref="EngineContext.NoisesPath"/>).
    /// </summary>
    public string RequireNoisesRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.NoisesPath;
    }

    /// <summary>
    /// Resolves the open project's Audio assets folder through the host
    /// context (<see cref="EngineContext.AudioPath"/>) — the root for
    /// <c>.song</c> chiptune assets and exported WAV files (Phase 4b).
    /// </summary>
    public string RequireAudioRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.AudioPath;
    }

    /// <summary>
    /// Resolves the open project's TileRules assets folder through the host
    /// context (<see cref="EngineContext.TileRulesPath"/>) — the default save
    /// root for smart-tiling ruleset assets (Phase 4b).
    /// </summary>
    public string RequireTileRulesRootPath()
    {
        EnsureProjectOpen();
        return _host!.Context.TileRulesPath;
    }

    /// <summary>
    /// Exposes the host-owned engine context to backend tool services that
    /// need engine asset resolution at evaluation time (the noise preview
    /// resolves <c>.curve</c> references through it, matching
    /// <see cref="NoiseGraph"/>). The context never reaches the frontend:
    /// commands turn results into DTOs before returning.
    /// </summary>
    public IEngineContext RequireEngineContext()
    {
        EnsureProjectOpen();
        return _host!.Context;
    }

    /// <summary>
    /// Non-throwing variant of <see cref="RequireProjectManifest"/> for commands
    /// that must also work with no project open (the launcher's build target
    /// catalog). Resolves the manifest for the open project from the host-owned
    /// context, falling back to the canonical on-disk manifest when the headless
    /// host was loaded through a direct scene path. The manifest instance stays
    /// in the backend; callers use it only for ProjectLayout path resolution.
    /// </summary>
    public bool TryGetProjectManifest(out ProjectManifest? manifest)
    {
        if (string.IsNullOrWhiteSpace(_rootPath))
        {
            manifest = null;
            return false;
        }

        manifest = _host?.Context.CurrentProjectManifest
                   ?? ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(_rootPath));
        return true;
    }

    /// <summary>
    /// Resolves the manifest for the open project from the host-owned context,
    /// falling back to the canonical on-disk manifest when the headless host was
    /// loaded through a direct scene path. The manifest instance stays in the
    /// backend; callers use it only for ProjectLayout path resolution.
    /// </summary>
    public ProjectManifest RequireProjectManifest()
        => TryGetProjectManifest(out var manifest)
            ? manifest!
            : throw new InvalidOperationException("No project is open.");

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
            ProjectPaths.GetContentRuntimeRoot(rootPath, manifest),
            selectedId,
            gizmoMode);
        return true;
    }

    internal void SetViewportRenderer(Action<GameScene, SessionGlobals> handler)
        => _viewportRenderer.SetHandler(handler);

    /// <summary>
    /// Lists the managers and systems registered in the active scene plus the
    /// available (addable) types. Mirrors the frozen WinForms Managers/Systems
    /// tabs: core systems cannot be removed, and the available lists exclude
    /// already-registered types.
    /// </summary>
    public SceneLifecycleListDto ListLifecycle()
    {
        if (_host?.Scene is not GameScene scene)
        {
            return new SceneLifecycleListDto(
                null,
                Array.Empty<LifecycleManagerDto>(),
                Array.Empty<LifecycleSystemDto>(),
                Array.Empty<LifecycleTypeDto>(),
                Array.Empty<LifecycleTypeDto>(),
                "No scene open");
        }

        var managers = scene.Managers.GetRegisteredManagers()
            .Where(manager => manager is not null)
            .Select(manager => new LifecycleManagerDto(
                manager.GetType().Name,
                manager.GetType().FullName ?? manager.GetType().Name,
                manager.GetType().Assembly.GetName().Name ?? string.Empty))
            .OrderBy(manager => manager.Name, StringComparer.Ordinal)
            .ToList();

        var systems = scene.Systems.GetRegisteredSystems()
            .Where(system => system is not null)
            .Select(system => new LifecycleSystemDto(
                system.GetType().Name,
                system.GetType().FullName ?? system.GetType().Name,
                system.UpdatePolicy.ToString(),
                IsRemovableSystemType(system.GetType())))
            .OrderBy(system => system.Name, StringComparer.Ordinal)
            .ToList();

        var availableManagers = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(GetLoadableTypes)
            .Where(type => IsInstantiableSubclass(type, typeof(GameManager)))
            .GroupBy(type => type.FullName ?? type.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .Select(type => new LifecycleTypeDto(
                type.Name,
                type.FullName ?? type.Name,
                managers.Any(registered => registered.FullName == (type.FullName ?? type.Name))))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

        var availableSystems = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(GetLoadableTypes)
            .Where(type => IsInstantiableSubclass(type, typeof(GameSystem)) && !IsCoreSystemType(type))
            .GroupBy(type => type.FullName ?? type.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .Select(type => new LifecycleTypeDto(
                type.Name,
                type.FullName ?? type.Name,
                systems.Any(registered => registered.FullName == (type.FullName ?? type.Name))))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

        return new SceneLifecycleListDto(
            _activeScenePath,
            managers,
            systems,
            availableManagers,
            availableSystems,
            null);
    }

    /// <summary>
    /// Instantiates a <see cref="GameManager"/> subclass by type name and registers
    /// it with the active scene. Rejects unknown, abstract, or duplicate types —
    /// the React equivalent of the WinForms "Add Manager" dropdown.
    /// </summary>
    public SceneLifecycleListDto AddManager(string typeName)
    {
        var scene = RequireActiveScene();
        var type = ResolveLifecycleType(typeName, typeof(GameManager));
        if (scene.Managers.GetRegisteredManagers().Any(manager => manager.GetType() == type))
        {
            throw new InvalidOperationException($"Manager '{type.Name}' is already registered in the scene.");
        }

        if (Activator.CreateInstance(type) is not GameManager manager)
        {
            throw new InvalidOperationException($"Manager type '{type.FullName}' could not be instantiated.");
        }

        // Set the context eagerly like the serializer's load path does
        // (SceneSerializer reconstructs managers the same way); the scene registry
        // also rebinds it during InitializeSceneManagers, so this is symmetry, not
        // a required initialization step.
        manager.ContextScene = scene;
        scene.Managers.AddManager(manager);
        return ListLifecycle();
    }

    /// <summary>
    /// Removes a registered <see cref="GameManager"/> from the active scene by
    /// type name. The engine registry itself rejects unknown instances.
    /// </summary>
    public SceneLifecycleListDto RemoveManager(string typeName)
    {
        var scene = RequireActiveScene();
        var type = ResolveLifecycleType(typeName, typeof(GameManager));
        var registered = scene.Managers.GetRegisteredManagers()
            .FirstOrDefault(manager => manager is not null && manager.GetType() == type)
            ?? throw new InvalidOperationException($"Manager '{type.Name}' is not registered in the scene.");

        scene.Managers.RemoveManager(registered);
        return ListLifecycle();
    }

    /// <summary>
    /// Instantiates a <see cref="GameSystem"/> subclass by type name and registers
    /// it with the active scene. The seven built-in core systems cannot be added
    /// (they are created by <see cref="SystemsManager"/>'s constructor) and
    /// duplicates are rejected, mirroring the WinForms "Add System" dropdown.
    /// </summary>
    public SceneLifecycleListDto AddSystem(string typeName)
    {
        var scene = RequireActiveScene();
        var type = ResolveLifecycleType(typeName, typeof(GameSystem));
        if (IsCoreSystemType(type))
        {
            throw new InvalidOperationException(
                $"System '{type.Name}' is a core system; core systems cannot be added or removed.");
        }

        if (scene.Systems.GetRegisteredSystems().Any(system => system.GetType() == type))
        {
            throw new InvalidOperationException($"System '{type.Name}' is already registered in the scene.");
        }

        if (Activator.CreateInstance(type) is not GameSystem system)
        {
            throw new InvalidOperationException($"System type '{type.FullName}' could not be instantiated.");
        }

        scene.Systems.AddSystem(system);
        return ListLifecycle();
    }

    /// <summary>
    /// Removes a registered non-core <see cref="GameSystem"/> from the active scene
    /// by type name. Core systems (Transform, SpriteRender, Physics, ScriptComponent,
    /// UIInput, UILayout, UIRender) are protected, matching the WinForms tabs and
    /// the scene serializer's custom-system list.
    /// </summary>
    public SceneLifecycleListDto RemoveSystem(string typeName)
    {
        var scene = RequireActiveScene();
        var type = ResolveLifecycleType(typeName, typeof(GameSystem));
        if (IsCoreSystemType(type))
        {
            throw new InvalidOperationException(
                $"System '{type.Name}' is a core system; core systems cannot be added or removed.");
        }

        var registered = scene.Systems.GetRegisteredSystems()
            .FirstOrDefault(system => system is not null && system.GetType() == type)
            ?? throw new InvalidOperationException($"System '{type.Name}' is not registered in the scene.");

        scene.Systems.RemoveSystem(registered);
        return ListLifecycle();
    }

    private static bool IsInstantiableSubclass(Type? type, Type baseType)
        => type is not null &&
           type.IsClass &&
           !type.IsAbstract &&
           !type.IsGenericTypeDefinition &&
           type.IsSubclassOf(baseType) &&
           type.GetConstructor(Type.EmptyTypes) is not null;

    private static Type ResolveLifecycleType(string typeName, Type baseType)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            throw new ArgumentException("A type name is required.", nameof(typeName));
        }

        var type = TypeResolver.FindType(typeName, baseType);
        if (!IsInstantiableSubclass(type, baseType))
        {
            throw new InvalidOperationException($"Unknown or unsupported type '{typeName}'.");
        }

        return type!;
    }

    // Every system auto-created by SystemsManager's constructor is core: the
    // scene always owns exactly these instances, so none may be added or
    // removed from the Managers & Systems tool. Keep in sync with the
    // SystemsManager ctor registration order (SystemsManager.cs).
    private static readonly Type[] CoreSystemTypes =
    {
        typeof(TransformSystem),
        typeof(SpriteRenderSystem),
        typeof(PhysicsSystem),
        typeof(ScriptComponentSystem),
        typeof(UIInputSystem),
        typeof(UILayoutSystem),
        typeof(UIRenderSystem),
        typeof(AudioSystem),
        typeof(CameraSystem),
        typeof(AnimationSystem),
        typeof(InputActionSystem),
        typeof(AnimTreeSystem),
        typeof(CharacterControllerSystem),
        typeof(GraphSystem),
        typeof(KinematicPathfindingSystem),
        typeof(LightingSystem),
        typeof(PhysicsPathfindingSystem),
        typeof(PlayerControllerSystem),
        typeof(global::Engine.Core.Gameplay.TileMapColliderSystem),
        typeof(TimelineSystem),
    };

    private static bool IsCoreSystemType(Type type)
        => CoreSystemTypes.Any(coreType => coreType == type);

    private static bool IsRemovableSystemType(Type type)
        => !IsCoreSystemType(type);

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
            // A fresh host means a fresh scene load: tracked attach orders from
            // the previous scene must not leak into the new entity ids.
            _componentAttachOrder.Clear();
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
            var scene = host.LoadScene(fullPath, database: null, out var recoveries);
            RetainSceneRecoveries(fullPath, recoveries);
            // Editor hosts always start un-run: clear any hasStarted flag that a
            // pre-[Ignore] serializer build persisted into the scene file (the
            // flag gates ScriptComponent.Start, so a persisted "true" made the
            // next play session skip script startup entirely).
            scene.ResetScriptLifecycle();
            return host;
        }
        catch
        {
            host.Shutdown();
            throw;
        }
    }

    /// <summary>
    /// Retains the recovery reports of a lenient scene open (scene file, sibling
    /// map files, scene-loaded databases) and reports the recovery to the user
    /// through the built-in Log — the React console receives it as
    /// LogEntryReceived events via the LogBridge. The per-note messages were
    /// already logged by the loaders during the load; this adds one summary line
    /// per recovered file. A clean (non-recovered) reload drops any stale record
    /// for the scene file.
    /// </summary>
    private void RetainSceneRecoveries(string sceneFullPath, List<LoadRecoveryReport>? recoveries)
    {
        if (recoveries is { Count: > 0 })
        {
            _recoveredLoads.Retain(recoveries);
            foreach (var report in recoveries)
            {
                Log.Warning(
                    $"[SceneSession] '{report.SourcePath}' loaded with {report.Notes.Count} recovery note(s); the original file will be backed up as '<file>.bak' before its next save.",
                    source: "SceneSession",
                    category: "Scene",
                    data: new Dictionary<string, object?>
                    {
                        ["sourcePath"] = report.SourcePath,
                        ["recoveryNotes"] = report.Notes,
                    });
            }
        }
        else
        {
            _recoveredLoads.Clear(sceneFullPath);
        }
    }

    /// <summary>
    /// Before the upcoming save overwrites the scene file and the sibling map
    /// files the serializer rewrites, backs up every file that still has a
    /// pending recovery record with its ORIGINAL load-time bytes.
    /// </summary>
    private void ProtectRecoveredFiles(string sceneFullPath)
    {
        _recoveredLoads.PrepareSave(sceneFullPath);

        var scene = _host?.Scene;
        var sceneDir = Path.GetDirectoryName(sceneFullPath);
        if (scene is null || string.IsNullOrEmpty(sceneDir))
        {
            return;
        }

        foreach (var map in scene.SceneMaps)
        {
            var mapPath = Path.Combine(sceneDir, SceneSerializer.GetMapFileName(scene.SceneName, map.MapName));
            _recoveredLoads.PrepareSave(mapPath);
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
