using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Host-owned, game-wide runtime container (BF33). Lives above scenes:
    /// it is created with the host, survives every scene transition by
    /// construction (no scene-lifetime coupling), and drives the
    /// <see cref="GlobalManager"/> registry with the same
    /// Initialize / Update / Shutdown lifecycle the host applies to scene
    /// managers. Instances are owned and injected by the host (no statics, no
    /// static singleton — that design was explicitly rejected for violating the
    /// no-static-globals boundary).
    /// </summary>
    public sealed class GameRuntime
    {
        private readonly List<GlobalManager> _managers = new();
        private readonly HashSet<GlobalManager> _initialized = new();
        private readonly HashSet<GlobalManager> _shutdown = new();

        /// <summary>
        /// The global, game-owned state store (BF34). Shared across every scene
        /// transition because the runtime itself outlives them.
        /// </summary>
        public GlobalStateStore GlobalState { get; } = new();

        /// <summary>
        /// Registers a game-wide manager. Duplicate concrete types are rejected
        /// (mirroring <c>ManagersManager.AddManager</c>).
        /// </summary>
        public void Register(GlobalManager managerInstance)
        {
            if(managerInstance == null)
                return;

            Type managerType = managerInstance.GetType();
            if(_managers.Any(m => m.GetType() == managerType))
            {
                throw new ArgumentException(
                    $"A global manager of type {managerType.Name} is already registered to the GameRuntime.");
            }

            managerInstance.Runtime = this;
            _managers.Add(managerInstance);
        }

        /// <summary>
        /// Unregisters a game-wide manager. If it is currently initialized it
        /// is shut down exactly once before removal, so it never keeps running
        /// while unregistered.
        /// </summary>
        public bool Unregister(GlobalManager managerInstance)
        {
            if(managerInstance == null)
                return false;

            if(!_managers.Remove(managerInstance))
                return false;

            if(_initialized.Remove(managerInstance))
            {
                _shutdown.Add(managerInstance);
                managerInstance.Shutdown();
            }

            return true;
        }

        /// <summary>
        /// Retrieves a global manager by its derived subclass type.
        /// </summary>
        public T? GetManager<T>() where T : GlobalManager
        {
            return _managers.OfType<T>().FirstOrDefault();
        }

        /// <summary>Exposes the flat list of registered global managers.</summary>
        public IReadOnlyList<GlobalManager> GetRegisteredManagers()
        {
            return _managers;
        }

        /// <summary>
        /// Initializes every registered active global manager once. Idempotent:
        /// managers already initialized (or inactive) are skipped, and a
        /// manager shut down earlier is re-initialized on the next call.
        /// </summary>
        public void Initialize()
        {
            // Snapshot: a manager lifecycle hook may register/unregister (e.g.
            // NetworkSession.Initialize lazily registers its helper managers).
            foreach(var manager in _managers.ToArray())
            {
                if(!_managers.Contains(manager))
                    continue;

                if(!manager.IsActive)
                    continue;

                if(!_initialized.Add(manager))
                    continue;

                _shutdown.Remove(manager);
                manager.Initialize();
            }
        }

        /// <summary>
        /// Runs one game-wide update tick: lazily initializes new managers,
        /// then updates every active one. Called by the host next to the scene
        /// updates — including on frames with zero active scenes, because
        /// global managers are not scene-bound.
        /// </summary>
        public void Update(float deltaTime)
        {
            Initialize();

            // Iterate a snapshot so a manager can unregister itself or another
            // manager during Update (e.g. a NetworkSession ServerDisconnected
            // subscriber detaching the session while its Poll runs inside this
            // loop). Removed managers are skipped even if they appear later in
            // the snapshot; managers registered mid-tick start next tick.
            foreach(var manager in _managers.ToArray())
            {
                if(!_managers.Contains(manager))
                    continue;

                if(manager.IsActive)
                    manager.Update(deltaTime);
            }
        }

        /// <summary>
        /// Shuts down every registered global manager exactly once (inactive
        /// ones included, mirroring how scene managers are torn down), so
        /// subscriptions are always released. Managers stay registered so a
        /// later Initialize re-runs their lifecycle (mirroring how scene
        /// managers behave across scene re-activation).
        /// </summary>
        public void Shutdown()
        {
            foreach(var manager in _managers.ToArray())
            {
                if(!_managers.Contains(manager))
                    continue;

                if(!_shutdown.Add(manager))
                    continue;

                _initialized.Remove(manager);
                manager.Shutdown();
            }
        }
    }
}
