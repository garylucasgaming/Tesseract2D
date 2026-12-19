using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Components
{
    /// <summary>How the path repeats after the final waypoint (planning for template moving platforms).</summary>
    public enum PathLoopMode
    {
        /// <summary>Stop at the last waypoint; <see cref="PathFollowerComponent.Completed"/> flips true.</summary>
        Once,

        /// <summary>After the last waypoint, wrap to the first (a hard jump back unless the path is a closed loop).</summary>
        Loop,

        /// <summary>Reverse direction at both ends (elevator / patrol feel).</summary>
        PingPong,
    }

    /// <summary>
    /// Waypoint path follower for kinematic movers — moving platforms, patrol
    /// routes, elevators. <c>PathFollowerSystem</c> advances the entity's
    /// <see cref="TransformComponent"/> along <see cref="Waypoints"/> at
    /// <see cref="MoveSpeed"/> px/s each frame; when the entity also carries a
    /// Kinematic <see cref="PhysicsBodyComponent"/>, the transform is applied to
    /// the body by <c>PhysicsSystem</c>'s pre-step sync as a one-tick carry
    /// velocity, so the solver's friction carries standing riders (the same
    /// contract as the kinematic pathfinding system — entities moved this way
    /// must not have a Dynamic Aether body, or the post-step sync would
    /// overwrite the movement).
    /// <para>
    /// Waypoints are scene-space offsets from the entity's position at play
    /// start by default (<see cref="AbsolutePath"/> = false), so authoring is
    /// drag-free: place the entity, list the deltas. Getter-only state
    /// (<see cref="CurrentWaypointIndex"/>, <see cref="IsMoving"/>,
    /// <see cref="Completed"/>) is system-owned; scripts read, the system
    /// writes — the reflection serializer auto-skips it.
    /// </para>
    /// </summary>
    public class PathFollowerComponent : GameComponent
    {
        [Header("Path")]
        public List<Vector2> Waypoints = new();

        /// <summary>True: waypoints are absolute scene-space positions. False: offsets from the position captured at play start.</summary>
        public bool AbsolutePath = false;

        [EnumButtons]
        public PathLoopMode LoopMode = PathLoopMode.Loop;

        [Header("Motion")]
        [Min(0)]
        [Step(1)]
        [Unit("px/s")]
        public float MoveSpeed = 60f;

        /// <summary>Seconds to dwell at each reached waypoint before moving on (elevator doors, patrol pauses).</summary>
        [Min(0)]
        [Step(0.1)]
        [Unit("s")]
        public float PauseAtWaypoint = 0f;

        /// <summary>Distance to a waypoint within which it counts as reached (px).</summary>
        [Min(0)]
        [Step(1)]
        [Unit("px")]
        public float ArrivalEpsilon = 1f;

        // ------------------------------------------------------------------
        // System-owned state (getter-only; scripts read, PathFollowerSystem writes)
        // ------------------------------------------------------------------

        private int _waypointIndex;
        private int _direction = 1;
        private bool _moving;
        private bool _completed;
        private float _pauseTimer;
        private Vector2 _origin;
        private bool _originCaptured;

        /// <summary>Index of the waypoint currently targeted (or the last reached one, in <see cref="PathLoopMode.Once"/> after completion).</summary>
        public int CurrentWaypointIndex => _waypointIndex;

        /// <summary>False while dwelling at a waypoint, idle (empty path) or completed.</summary>
        public bool IsMoving => _moving;

        /// <summary>True after the final waypoint in <see cref="PathLoopMode.Once"/>.</summary>
        public bool Completed => _completed;

        /// <summary>Scene-space origin the relative waypoints resolve against (captured at play start / re-enable).</summary>
        public Vector2 PathOrigin => _origin;

        // ------------------------------------------------------------------
        // Engine.Core-internal mutation surface for PathFollowerSystem (same assembly)
        // ------------------------------------------------------------------

        internal bool OriginCaptured => _originCaptured;

        /// <summary>Dwell clock at the current waypoint (system-owned; read by <c>PathFollowerSystem</c>).</summary>
        internal float PauseTimer => _pauseTimer;

        internal void CaptureOrigin(Vector2 scenePosition)
        {
            _origin = scenePosition;
            _originCaptured = true;
        }

        internal void SetSystemState(int waypointIndex, int direction, bool moving, bool completed, float pauseTimer)
        {
            _waypointIndex = waypointIndex;
            _direction = direction;
            _moving = moving;
            _completed = completed;
            _pauseTimer = pauseTimer;
        }

        internal ref int DirectionRef => ref _direction;

        /// <summary>Scene-space target of <see cref="CurrentWaypointIndex"/> under the current path space.</summary>
        internal Vector2 ResolveWaypoint(int index)
        {
            var point = Waypoints[index];
            return AbsolutePath ? point : _origin + point;
        }

        /// <summary>
        /// Re-enabling restarts the path: re-capture the origin, reset the
        /// cursor. Fired by AddComponent (which enables right after
        /// registration) and by play-mode enable toggles — a Play/Stop
        /// transition therefore re-baselines for free.
        /// </summary>
        public override void OnEnabled()
        {
            base.OnEnabled();
            _originCaptured = false;
            SetSystemState(0, 1, false, false, 0f);
        }
    }
}
