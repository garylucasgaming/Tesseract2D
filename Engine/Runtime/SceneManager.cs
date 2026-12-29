using Engine.Core.ECS;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Host-owned registry of named scenes. Registration is additive; activation
    /// controls which registered scenes receive updates and renders. Manager
    /// lifecycle is tracked here so deactivation and host shutdown do not shut a
    /// manager down twice.
    /// </summary>
    public sealed class SceneManager
    {
        private sealed class Registration
        {
            public Registration(string name, GameScene scene, int loadOrder)
            {
                Name = name;
                Scene = scene;
                LoadOrder = loadOrder;
            }

            public string Name { get; }
            public GameScene Scene { get; }
            public int LoadOrder { get; }
            public bool IsActive { get; set; }
            public string? SourcePath { get; set; }
            public DatabaseManager? Database { get; set; }
        }

        private readonly Dictionary<string, Registration> _registrations = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<GameManager> _initializedManagers = new();
        private readonly HashSet<GameManager> _shutdownManagers = new();
        private IReadOnlyList<GameScene>? _activeScenes;

        public SceneManager(IEngineContext context, SessionGlobals? session = null)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Session = session;
        }

        public IEngineContext Context { get; }
        public SessionGlobals? Session { get; }

        public GameScene? PrimaryActiveScene => GetActiveScenes().FirstOrDefault();

        public string? PrimaryActiveSceneName => ActiveRegistrations().FirstOrDefault()?.Name;

        public void Register(string name, GameScene scene, int loadOrder)
        {
            if(string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("A scene name is required.", nameof(name));

            if(scene == null)
                throw new ArgumentNullException(nameof(scene));

            if(_registrations.ContainsKey(name))
                throw new InvalidOperationException($"[SceneManager] Scene '{name}' is already registered.");

            if(_registrations.Values.Any(registration => registration.LoadOrder == loadOrder))
                throw new InvalidOperationException(
                    $"[SceneManager] Load order {loadOrder} is already used by scene '{NameForLoadOrder(loadOrder)}'.");

            _registrations.Add(name, new Registration(name, scene, loadOrder));
            InvalidateActiveScenes();
        }

        public void Activate(string name)
        {
            var registration = Require(name);
            if(registration.IsActive)
                return;

            registration.IsActive = true;
            InvalidateActiveScenes();
        }

        public void Deactivate(string name)
        {
            var registration = Require(name);
            if(!registration.IsActive)
                return;

            registration.IsActive = false;
            InvalidateActiveScenes();
            ShutdownSceneManagers(registration.Scene);
        }

        public void Unload(string name)
        {
            var registration = Require(name);
            ShutdownSceneManagers(registration.Scene);
            _registrations.Remove(name);
            InvalidateActiveScenes();
        }

        public void Clear()
        {
            foreach(var name in _registrations.Keys.ToList())
                Unload(name);
        }

        /// <summary>Deactivates every active scene, shutting down its managers once.</summary>
        public void DeactivateAll()
        {
            foreach(var registration in _registrations.Values.Where(r => r.IsActive).ToList())
                Deactivate(registration.Name);
        }

        /// <summary>Returns the canonical registered name for a case-insensitive lookup, or null.</summary>
        public string? FindRegisteredName(string name)
        {
            return _registrations.TryGetValue(name, out var registration)
                ? registration.Name
                : null;
        }

        /// <summary>Returns a load order greater than every registered scene's order.</summary>
        public int GetNextLoadOrder()
        {
            return _registrations.Count == 0
                ? 0
                : _registrations.Values.Max(registration => registration.LoadOrder) + 1;
        }

        public bool IsActive(string name)
        {
            return _registrations.TryGetValue(name, out var registration) && registration.IsActive;
        }

        public bool IsRegistered(string name)
        {
            return _registrations.ContainsKey(name);
        }

        /// <summary>
        /// Active scenes in load order. The list is cached and rebuilt only
        /// when the active set changes. A read-only wrapper is cached alongside
        /// it so callers cannot cast-mutate the shared list, and rebuilds
        /// allocate a new list so lists already held by callers remain stable
        /// snapshots. Callers only read it; none hold it past the frame.
        /// </summary>
        public IReadOnlyList<GameScene> GetActiveScenes()
        {
            if(_activeScenes == null)
            {
                _activeScenes = ActiveRegistrations()
                    .Select(registration => registration.Scene)
                    .ToList()
                    .AsReadOnly();
            }

            return _activeScenes;
        }

        /// <summary>
        /// All registered scenes (active and inactive) in load order. The BF35
        /// asset sweep uses this to drop dangling cached instances in inactive
        /// scenes after a boundary sweep.
        /// </summary>
        public IReadOnlyList<GameScene> GetRegisteredScenes()
        {
            return _registrations.Values
                .OrderBy(registration => registration.LoadOrder)
                .ThenBy(registration => registration.Name, StringComparer.OrdinalIgnoreCase)
                .Select(registration => registration.Scene)
                .ToList();
        }

        public int GetLoadOrder(string name)
        {
            return Require(name).LoadOrder;
        }

        public string? GetSourcePath(string name)
        {
            return _registrations.TryGetValue(name, out var registration)
                ? registration.SourcePath
                : null;
        }

        public void SetSourcePath(string name, string? path)
        {
            Require(name).SourcePath = path;
        }

        public DatabaseManager? GetDatabase(string name)
        {
            return _registrations.TryGetValue(name, out var registration)
                ? registration.Database
                : null;
        }

        public void SetDatabase(string name, DatabaseManager? database)
        {
            Require(name).Database = database;
        }

        internal void InitializeSceneManagers(GameScene scene)
        {
            foreach(var manager in scene.Managers.GetRegisteredManagers())
            {
                if(!manager.IsActive)
                    continue;

                manager.ContextScene = scene;
                if(!_initializedManagers.Add(manager))
                    continue;

                _shutdownManagers.Remove(manager);
                manager.Initialize();
            }
        }

        internal void UpdateSceneManagers(GameScene scene, float deltaTime)
        {
            foreach(var manager in scene.Managers.GetRegisteredManagers())
            {
                if(manager.IsActive)
                    manager.Update(deltaTime);
            }
        }

        internal void ShutdownSceneManagers(GameScene scene)
        {
            // Scene-boundary physics teardown (runs on the host's
            // deactivate/unload path, outside Step): prune bodies bare-removed
            // since the last tick — EntityManager.RemoveEntity never touches
            // the Aether world, so without this pass they would linger in a
            // scene being torn down.
            scene.Systems.physicsSystem?.PruneStalePairs();

            foreach(var manager in scene.Managers.GetRegisteredManagers())
            {
                if(!_shutdownManagers.Add(manager))
                    continue;

                _initializedManagers.Remove(manager);
                manager.Shutdown();
            }

            // Releases unmanaged system-owned resources (e.g. audio voices);
            // idempotent, so the deactivate/unload/shutdown call path can repeat it.
            scene.Systems.ShutdownAll();
        }

        internal void ShutdownAllSceneManagers()
        {
            foreach(var registration in _registrations.Values.ToList())
                ShutdownSceneManagers(registration.Scene);
        }

        private IEnumerable<Registration> ActiveRegistrations()
        {
            return _registrations.Values
                .Where(registration => registration.IsActive)
                .OrderBy(registration => registration.LoadOrder)
                .ThenBy(registration => registration.Name, StringComparer.OrdinalIgnoreCase);
        }

        private void InvalidateActiveScenes()
        {
            _activeScenes = null;
        }

        private Registration Require(string name)
        {
            if(!_registrations.TryGetValue(name, out var registration))
                throw new KeyNotFoundException($"[SceneManager] Scene '{name}' is not registered.");

            return registration;
        }

        private string? NameForLoadOrder(int loadOrder)
        {
            return _registrations.Values
                .FirstOrDefault(registration => registration.LoadOrder == loadOrder)
                ?.Name;
        }
    }
}
