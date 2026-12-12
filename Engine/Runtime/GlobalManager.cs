using System;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Base class for game-wide (non-scene) managers (BF33). The lifecycle
    /// contract mirrors <see cref="GameManager"/>, but there is no
    /// <c>ContextScene</c>: a global manager is not registered on any scene, so
    /// it cannot be shut down by a scene deactivation. The host-owned
    /// <see cref="GameRuntime"/> drives <see cref="Initialize"/> once, then
    /// <see cref="Update"/> every frame next to the scene updates, and
    /// <see cref="Shutdown"/> once on host shutdown (or explicit unregister).
    /// </summary>
    public abstract class GlobalManager
    {
        /// <summary>
        /// Dictates whether this manager should execute its internal logic
        /// updates. Inactive managers are never initialized or updated.
        /// </summary>
        public bool IsActive { get; set; } = true;

        /// <summary>
        /// The <see cref="GameRuntime"/> this manager is registered on; set at
        /// registration time so the manager can reach the shared runtime (for
        /// example the global state store) before its first update.
        /// </summary>
        public GameRuntime Runtime { get; set; } = null!;

        /// <summary>
        /// Lifecycle initialization hook. GameRuntime calls this once before the
        /// first update (and again only after an explicit Shutdown).
        /// </summary>
        public abstract void Initialize();

        /// <summary>
        /// The high-level execution tick. Runs once per frame, before scene
        /// updates, regardless of how many scenes are active.
        /// </summary>
        /// <param name="deltaTime">Time elapsed in seconds since the last frame tick.</param>
        public abstract void Update(float deltaTime);

        /// <summary>
        /// Lifecycle shutdown hook. Called once on host shutdown or when the
        /// manager is unregistered, so subscriptions can be released.
        /// </summary>
        public abstract void Shutdown();
    }
}
