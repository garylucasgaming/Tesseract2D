using Engine.Core.ECS.Components;
using Engine.Core.ECS.Managers;
using Engine.Core.Gameplay;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using nkast.Aether.Physics2D.Dynamics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS
{
    public class GameScene : Object
    {
        private int _loadOrder;
        private int _activeMapIndex = 0;
        private string? _pendingSceneChange;

        private readonly TileMapRenderSystem _tileMapRenderer = new TileMapRenderSystem();

        /// <summary>
        /// Requests a host-owned scene switch by manifest/registered scene name.
        /// The request is consumed by <see cref="GameHost"/> at the end of the
        /// update pass; <see cref="SceneManager"/> itself remains disk-free.
        /// </summary>
        public bool RequestSceneChange(string? sceneName)
        {
            if(string.IsNullOrWhiteSpace(sceneName))
                return false;

            _pendingSceneChange = sceneName.Trim();
            return true;
        }

        internal string? ConsumeSceneChangeRequest()
        {
            var requested = _pendingSceneChange;
            _pendingSceneChange = null;
            return requested;
        }

        // Identification properties for the Editor UI to read
        public string SceneName { get; set; } = "Untitled Scene";

        public string ProjectPath { get; set; } = string.Empty;

        // Core Data Entities
        public EntityManager Entities { get; private set; } = null!;
        public SystemsManager Systems { get; private set; } = null!;
        public ManagersManager Managers { get; private set; } = null!;
        public PhysicsManager Physics { get; private set; } = null!;

        private BindingList<Map> _sceneMaps = new BindingList<Map>();
        public Map ActiveMap
        {
            get => _sceneMaps.ElementAtOrDefault(_activeMapIndex) ?? _sceneMaps.FirstOrDefault() ?? new Map(25, 19);
        }
        public BindingList<Map> SceneMaps
        {
            get => _sceneMaps;
            set => _sceneMaps = value ?? new BindingList<Map>();
        }

        public int ActiveMapIndex
        {
            get => _activeMapIndex;
            set => _activeMapIndex = Math.Clamp(value, 0, Math.Max(0, _sceneMaps.Count - 1));
        }

        public int LoadOrder
        {
            get => _loadOrder;
            set => _loadOrder = value;
        }

        /// <summary>
        /// This scene's runtime camera output, driven by <see cref="Systems.CameraSystem"/>
        /// while the simulation plays with an authored camera component. Never the
        /// shared <see cref="SessionGlobals.EditorCamera"/>; renderers select
        /// play-mode-active scenes' ActiveCamera and fall back to the editor camera
        /// while editing or when no camera is authored (<see cref="HasActiveCamera"/>).
        /// </summary>
        public Camera2D ActiveCamera { get; } = new();

        /// <summary>True only while CameraSystem drove <see cref="ActiveCamera"/> this play session.</summary>
        public bool HasActiveCamera { get; internal set; }

        public DatabaseManager Database { get; private set; } = null!;

        public IEngineContext Context { get; }

        public SessionGlobals Session { get; }

        public Guid Id { get; set; } = Guid.NewGuid();

        private bool _managerEventsInitialized;
        private bool _databasesLoaded;
        private readonly bool _databaseExternallyOwned;

        public GameScene(
            IEngineContext? context = null,
            DatabaseManager? database = null,
            SessionGlobals? session = null)
        {
            Context = context ?? session?.Context ?? EngineContext.Current;
            Session = session ?? SessionGlobals.Current;
            Database = database ?? new DatabaseManager();
            _databaseExternallyOwned = database != null;
            InitializeManagers();

            // Ensure there is always at least one map initialized in the scene
            if(_sceneMaps.Count == 0)
            {
                _sceneMaps.Add(new Map(25, 19));
            }
        }

        public void InitializeManagerEvents()
        {
            if(_managerEventsInitialized)
                return;

            Entities.OnEntityCreated += entity => Systems.OnEntityChanged(entity);
            Entities.OnComponentAdded += (entity, comp) => Systems.OnEntityChanged(entity);
            Entities.OnComponentRemoved += (entity, comp) => Systems.OnEntityChanged(entity);
            Entities.OnEntityRemoved += entity => Systems.OnEntityDestroyed(entity);
            Entities.OnEntityActiveChanged += entity => Systems.OnEntityChanged(entity);
            _managerEventsInitialized = true;
        }

        public void InitializeManagers()
        {
            if(Entities == null)
            {
                Entities = new EntityManager() { ContextScene = this };
                Systems = new SystemsManager(Session) { ContextScene = this };
                Physics = new PhysicsManager() { ContextScene = this };
                Managers = new ManagersManager() { ContextScene = this };
            }

            InitializeManagerEvents();

            if(!_databasesLoaded && !_databaseExternallyOwned)
            {
                Database.LoadAllDatabasesFromFolder(Context.DatabasePath);
                _databasesLoaded = true;
            }

            FinalizeInitialization();
        }

        /// <summary>
        /// Canonical "scene is ready" step. Rebinds context pointers and rebuilds
        /// derived system caches without duplicating event subscriptions or managers.
        /// </summary>
        public void FinalizeInitialization()
        {
            Entities.ContextScene = this;
            Physics.ContextScene = this;
            Managers.ContextScene = this;
            Database.ContextScene = this;
            Systems.SetContextScene(this);
        }

        public void CleanupRuntimeEntities()
        {
            var allEntities = Entities.GetSerializableEntities();
            var runtimeEntities = allEntities.Where(e => e.IsRuntimeCreated).ToList();

            foreach(var entity in runtimeEntities)
            {
                entity.Destroy();
            }

            Log.Info($"[Scene] Cleaned up {runtimeEntities.Count} runtime-spawned GameObjects.");
        }

        /// <summary>
        /// Resets per-run script lifecycle state: every ScriptComponent's
        /// <c>hasStarted</c> goes back to false so the next run calls
        /// <c>Start()</c> again (ScriptComponentSystem gates Start on the flag).
        /// Call at a scene/host boundary — editor scene load, simulation stop —
        /// so a lifecycle flag that leaked into a saved file (older serializer
        /// builds wrote the field despite [HideInInspector]) or a live scene
        /// cannot carry "already started" into the next run and silently skip
        /// script startup. Mirrors the per-object reset in
        /// <see cref="GameObject.OnDisable"/>/Destroy.
        /// </summary>
        public void ResetScriptLifecycle()
        {
            foreach(var entity in Entities.GetSerializableEntities())
            {
                foreach(var component in entity.Components.Values)
                {
                    if(component is ScriptComponent script && script.hasStarted)
                    {
                        script.hasStarted = false;
                    }
                }
            }
        }

        /// <summary>
        /// BF35: adds every content key this scene's components, systems, and
        /// tilemap renderer currently expect to stay alive into
        /// <paramref name="keys"/>. The host's scene-boundary sweep marks these
        /// and disposes/evicts everything else in the tracked ContentManager.
        /// Only call at a scene boundary — never mid-scene.
        /// </summary>
        public void CollectAssetKeys(HashSet<string> keys)
        {
            ArgumentNullException.ThrowIfNull(keys);

            foreach (var entity in Entities.GetSerializableEntities())
            {
                foreach (var component in entity.Components.Values)
                {
                    if (component is not IAssetUser user)
                        continue;

                    foreach (var key in user.EnumerateAssetKeys())
                    {
                        if (!string.IsNullOrEmpty(key))
                            keys.Add(key);
                    }
                }
            }

            foreach (var system in Systems.GetRegisteredSystems())
            {
                if (system is not IAssetUser user)
                    continue;

                foreach (var key in user.EnumerateAssetKeys())
                {
                    if (!string.IsNullOrEmpty(key))
                        keys.Add(key);
                }
            }

            foreach (var key in _tileMapRenderer.EnumerateAssetKeys())
            {
                if (!string.IsNullOrEmpty(key))
                    keys.Add(key);
            }
        }

        /// <summary>
        /// BF35: drops cached asset instances and resets lazy-load flags so the
        /// next load pass re-reads through the ContentManager. Called after a
        /// sweep for registered-but-inactive scenes: their assets may have been
        /// disposed and evicted, and re-activation must reload rather than
        /// serve dangling GPU/audio instances.
        /// </summary>
        public void ReleaseAssetCaches()
        {
            foreach (var entity in Entities.GetSerializableEntities())
            {
                foreach (var component in entity.Components.Values)
                {
                    if (component is IAssetUser user)
                        user.ReleaseLoadedAssets();
                }
            }

            foreach (var system in Systems.GetRegisteredSystems())
            {
                if (system is IAssetUser user)
                    user.ReleaseLoadedAssets();
            }

            _tileMapRenderer.ReleaseLoadedAssets();
        }

        // Centralized factory
        private GameObject CreateEntityInstance(string name, bool isRuntimeCreated = false)
        {
            var entity = new GameObject
            {
                Name = name,
                ContextScene = this,
                IsRuntimeCreated = isRuntimeCreated
            };

            return entity;
        }

        public GameObject Spawn(string name)
        {
            return Spawn(name, false);
        }

        public GameObject Spawn(string name, bool isRuntimeCreated)
        {
            var entity = CreateEntityInstance(name, isRuntimeCreated);
            Entities.AddEntity(entity);
            return entity;
        }

        public GameObject Spawn(string name, params GameComponent[] components)
        {
            var entity = CreateEntityInstance(name);
            Entities.AddEntity(entity);

            foreach(var component in components)
            {
                entity.AddComponent(component);
            }

            return entity;
        }

        public GameObject Spawn(string name, float initialX, float initialY, bool isRuntimeCreated = false)
        {
            var entity = CreateEntityInstance(name, isRuntimeCreated);

            var transform = entity.AddComponent<TransformComponent>();
            transform.X = initialX;
            transform.Y = initialY;

            Entities.AddEntity(entity);
            return entity;
        }

        public GameObject Spawn(string name, GameObject parentEntity, bool isRuntimeCreated = false)
        {
            var entity = CreateEntityInstance(name, isRuntimeCreated);

            var childTransform = entity.AddComponent<TransformComponent>();
            var parentTransform = parentEntity?.GetComponent<TransformComponent>();

            if(childTransform != null && parentTransform != null)
            {
                childTransform.X = parentTransform.X;
                childTransform.Y = parentTransform.Y;
            }

            if(parentEntity != null)
            {
                entity.SetParent(parentEntity);
            }

            Entities.AddEntity(entity);
            return entity;
        }

        public void AddGameObject(GameObject go)
        {
            go.ContextScene = this;
            Entities.AddEntity(go);
        }

        /// <summary>
        /// Retrieves a map by its display name (case-insensitive search).
        /// </summary>
        public Map? GetMapByName(string mapName)
        {
            if(string.IsNullOrEmpty(mapName))
                return null;
            return _sceneMaps.FirstOrDefault(m => m.MapName.Equals(mapName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Adds a new map to the scene's map collection and switches the active index to it.
        /// </summary>
        public Map AddNewMap(int width, int height)
        {
            var newMap = new Map(width, height);
            newMap.ContextScene = this;
            _sceneMaps.Add(newMap);
            _activeMapIndex = _sceneMaps.Count - 1;
            return newMap;
        }

        /// <summary>
        /// Removes a map from the scene, ensuring at least one map remains.
        /// </summary>
        public void RemoveMap(Map mapToRemove)
        {
            if(_sceneMaps.Count > 1 && _sceneMaps.Contains(mapToRemove))
            {
                _sceneMaps.Remove(mapToRemove);
                if(_activeMapIndex >= _sceneMaps.Count)
                {
                    _activeMapIndex = _sceneMaps.Count - 1;
                }
            }
        }

        #region Main Loop Execution

        public void Update(float deltaTime, bool playModeActive = false)
        {
            // Phase 5: feed the tilemap render system's global animation clock
            // the same delta the other time-dependent systems get, in BOTH edit
            // and play mode so animated tiles preview live while authoring.
            _tileMapRenderer.AdvanceAnimation(deltaTime);
            Systems.Update(deltaTime, playModeActive);
        }

        public void TickUpdate(float fixeddeltaTime, bool playModeActive = false)
        {
            Systems.TickUpdate(fixeddeltaTime, playModeActive);
        }

        public void Render(SpriteBatch sb, ContentManager cm)
        {
            // Raycast override (doc 29 §3): while the simulation plays and a
            // RaycastRenderSystem with an active RaycastViewComponent resolves
            // a textured square map, the flat tile pass is skipped — the
            // raycast wall strips drawn in SystemsManager.Render replace it.
            // The override is false in edit mode, so authoring keeps the
            // standard 2D grid view of the same map.
            if(Systems.RaycastRenderOverrideActive)
                return;

            // Iso entity-vs-tile depth merge (doc 27 §4): the tile pass queues
            // iso cells for the sprite pass only when that pass will actually
            // run and drain (same gates SystemsManager.Render uses); otherwise
            // iso maps draw directly and nothing changes.
            _tileMapRenderer.SetIsoMergeDrain(Systems.spriteRenderSystem is { IsEnabled: true, shouldUpdate: true });
            _tileMapRenderer.Render(sb, cm, _sceneMaps);
        }

        /// <summary>
        /// Iso entity-vs-tile depth merge handoff (doc 27 §4): the sprite pass
        /// takes the iso cells queued by this frame's tile pass and interleaves
        /// them with world sprites by the shared painter key. Empty list when
        /// no merge ran (no iso maps, or the sprite pass was not expected).
        /// </summary>
        internal List<Engine.Core.Gameplay.TileMapRenderSystem.IsoTileDraw> DrainIsoTileMerge()
            => _tileMapRenderer.DrainIsoMergeQueue();

        #endregion

        public void resetContextSceneInManagers()
        {
            FinalizeInitialization();
        }
    }
}

