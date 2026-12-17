using Engine.Core.ECS.Attributes;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// How an agent with a <see cref="PathfinderComponent"/> moves along its
    /// path (planning decision 3).
    /// </summary>
    public enum PathMovementMode
    {
        /// <summary>Infer from <see cref="PhysicsBodyComponent"/> presence: no body → kinematic transform movement, body → physics velocity steering.</summary>
        Auto,

        /// <summary>Force kinematic movement — the system writes <see cref="TransformComponent.WorldPosition"/> directly.</summary>
        Kinematic,

        /// <summary>Force physics steering of the Aether body's linear velocity; no actual body → Failed, no silent fallback.</summary>
        PhysicsBody,
    }

    /// <summary>
    /// System-owned lifecycle state of a <see cref="PathfinderComponent"/>.
    /// Scripts read; only the pathfinding systems write.
    /// </summary>
    public enum PathState
    {
        /// <summary>No request, nothing to do.</summary>
        Idle,

        /// <summary>A request is queued; the pathfinding system will process it on an upcoming frame ("next frame" contract).</summary>
        Pending,

        /// <summary>A path exists and the movement system is advancing along it.</summary>
        Following,

        /// <summary>The final waypoint was reached within <see cref="PathfinderComponent.StoppingDistance"/>.</summary>
        Completed,

        /// <summary>The last request failed (unreachable goal, no route, no body in PhysicsBody mode, ...).</summary>
        Failed,
    }

    /// <summary>
    /// Per-agent pathfinding request + movement settings + read-only state
    /// (planning decision 2: one component, two movement systems — the
    /// kinematic/physics split lives in <c>PathfindingSystemBase</c> and its
    /// concrete subclasses; the physics side is detected via the existing
    /// <see cref="PhysicsBodyComponent"/>, not a second component).
    ///
    /// Contract: a user script handles a click, decides by <see cref="State"/>,
    /// and calls <see cref="RequestPath"/>; the system notices the pending
    /// request on the next frame, builds the path from tilemap walkability and
    /// moves the entity. <see cref="PathCompleted"/> fires whenever a request
    /// finishes — successfully or not.
    /// </summary>
    public class PathfinderComponent : GameComponent
    {
        // ------------------------------------------------------------------
        // Agent settings (inspector-editable; the pathfinding systems re-read
        // these EVERY frame — never cached at path start — so scripts can drive
        // walk/run state machines or mode switches live without re-pathing).
        // ------------------------------------------------------------------

        /// <summary>Waypoint-following speed in px/s (converted to m/s in physics mode via PixelsPerMeter).</summary>
        [Min(0)]
        [Step(1)]
        [Unit("px/s")]
        public float MoveSpeed = 100f;

        [EnumButtons]
        public PathMovementMode MovementMode = PathMovementMode.Auto;

        /// <summary>8-neighbor A* with corner-cutting prevention when true; 4-neighbor otherwise.</summary>
        public bool AllowDiagonals = true;

        /// <summary>Distance to the final waypoint within which the agent counts as arrived (px).</summary>
        [Min(0)]
        [Step(1)]
        [Unit("px")]
        public float StoppingDistance = 4f;

        /// <summary>Bresenham LOS string-pulling pass over the raw A* cell path.</summary>
        public bool PathSmoothing = true;

        /// <summary>
        /// When false, the system treats cells occupied by OTHER pathfinding
        /// agents as blocked for this agent's A* queries. Honest caveats
        /// (decision 8): no cell reservations — simultaneous movers can still
        /// touch for a frame — and an agent standing ON the goal keeps it
        /// reachable (nearest-walkable fallback applies). Real avoidance
        /// (steering/reservation tables) is out of scope for v1.
        /// </summary>
        public bool AllowAgentOverlap = true;

        /// <summary>
        /// Name (<see cref="Map.MapName"/>) of the scene map this agent paths
        /// on. Empty/whitespace selects the scene's ActiveMap (backward-
        /// compatible default). Agents on a non-active map resolve their grid
        /// and cell math against this map; an unknown name fails the request
        /// gracefully.
        /// </summary>
        public string NavMapName = string.Empty;

        // ------------------------------------------------------------------
        // Request (script-written, system-consumed)
        // ------------------------------------------------------------------

        private Vector2 _targetPosition;
        private int _requestId;

        /// <summary>Scene-space target of the latest <see cref="RequestPath"/> call.</summary>
        public Vector2 TargetPosition => _targetPosition;

        /// <summary>Monotonic id bumped by every <see cref="RequestPath"/>; the systems compare it against the consumed cursor to detect pending work.</summary>
        public int RequestId => _requestId;

        /// <summary>
        /// Latest request id the pathfinding system has already processed.
        /// Engine.Core-internal plumbing between the systems and this component
        /// (same assembly); not serialized, not inspector-visible.
        /// </summary>
        internal int LastProcessedRequestId;

        // ------------------------------------------------------------------
        // State (system-owned; scripts read-only). True getter-only members so
        // the reflection serializer auto-skips them (ComponentSerializer's
        // CanWrite check) — this state has no meaning in a saved scene.
        // ------------------------------------------------------------------

        private PathState _state = PathState.Idle;
        private IReadOnlyList<Vector2> _currentPath = Array.Empty<Vector2>();
        private PathResult _lastResult = PathResult.Failed();

        /// <summary>Next waypoint index the movement systems steer toward (system-owned cursor; reset whenever a new path is stored).</summary>
        internal int WaypointCursor;

        public PathState State => _state;

        /// <summary>Remaining world-space waypoints (cell centers in scene space), start → goal inclusive. Empty when idle/failed.</summary>
        public IReadOnlyList<Vector2> CurrentPath => _currentPath;

        /// <summary>
        /// Fired whenever a path request finishes — successfully
        /// (<see cref="PathResult.IsSuccess"/>) or not (empty <see cref="PathResult.Cells"/>).
        /// </summary>
        public event Action<PathResult>? PathCompleted;

        /// <summary>Queues a path request to the scene-space target; processed by the pathfinding system on the next frame.</summary>
        public void RequestPath(Vector2 worldTarget)
        {
            _targetPosition = worldTarget;
            _requestId++;
            SetSystemState(PathState.Pending);
        }

        /// <summary>Drops any target/path and consumes a still-pending request so it can no longer fire → <see cref="PathState.Idle"/>.</summary>
        public void ClearTarget()
        {
            LastProcessedRequestId = _requestId;
            SetSystemPath(Array.Empty<Vector2>(), PathResult.Failed());
            SetSystemState(PathState.Idle);
        }

        // ------------------------------------------------------------------
        // Engine.Core-internal mutation surface for PathfindingSystemBase and
        // the concrete movement systems (same assembly).
        // ------------------------------------------------------------------

        internal void SetSystemState(PathState state) => _state = state;

        internal void SetSystemPath(IReadOnlyList<Vector2> waypoints, PathResult result)
        {
            _currentPath = waypoints;
            _lastResult = result;
            WaypointCursor = 0;
        }

        internal void RaisePathCompleted() => PathCompleted?.Invoke(_lastResult);
    }
}
