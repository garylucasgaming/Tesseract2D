using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using System;

namespace Engine.Core.ECS.Components
{
    /// <summary>System-owned lifecycle state of a <see cref="FlowFieldComponent"/>.</summary>
    public enum FlowFieldState
    {
        /// <summary>No target, not moving.</summary>
        Idle,

        /// <summary>A target is queued; the flow-field system resolves/builds it on the next frame.</summary>
        Pending,

        /// <summary>A field exists and the system is advancing the agent down the gradient.</summary>
        Following,

        /// <summary>The agent reached the target cell's centre.</summary>
        Completed,

        /// <summary>No walkable route reaches the target.</summary>
        Failed,
    }

    /// <summary>
    /// Per-agent membership in the shared group movement system: many agents
    /// targeting the same cell subscribe to one <c>FlowField</c> built by
    /// <c>FlowFieldPathfindingSystem</c> instead of issuing individual A*
    /// requests. Kinematic transform movement, same contract as the A*
    /// pathfinder pair (no Dynamic Aether body on followers).
    /// </summary>
    public class FlowFieldComponent : GameComponent
    {
        [Min(0)]
        [Step(1)]
        [Unit("px/s")]
        public float MoveSpeed = 100f;

        /// <summary>Distance to the target cell centre within which the agent counts as arrived (px).</summary>
        [Min(0)]
        [Step(1)]
        [Unit("px")]
        public float StoppingDistance = 4f;

        /// <summary>8-neighbor field directions with corner-cutting prevention when true.</summary>
        public bool AllowDiagonals = true;

        /// <summary>When true (the default), agents sharing a target cell share one cached field.</summary>
        public bool FieldsShared = true;

        /// <summary>Serialized logical target cell X (also used when <see cref="HasWorldTarget"/> is false).</summary>
        public int TargetCellX;

        /// <summary>Serialized logical target cell Y.</summary>
        public int TargetCellY;

        /// <summary>Logical cell target; world targets are resolved to this cell by the system each frame.</summary>
        [Ignore]
        public Point TargetCell
        {
            get => new(TargetCellX, TargetCellY);
            set
            {
                TargetCellX = value.X;
                TargetCellY = value.Y;
            }
        }

        // ------------------------------------------------------------------
        // Request state (script-written, system-consumed)
        // ------------------------------------------------------------------

        private Vector2 _worldTarget;
        private bool _hasWorldTarget;
        private int _requestId;

        /// <summary>Latest scene-space target passed to <see cref="RequestWorldTarget"/>.</summary>
        public Vector2 WorldTarget => _worldTarget;

        /// <summary>True when the latest request was a world-space target (resolved against the live navigation grid).</summary>
        public bool HasWorldTarget => _hasWorldTarget;

        /// <summary>Monotonic request id bumped by every request call.</summary>
        public int RequestId => _requestId;

        internal int LastProcessedRequestId;

        /// <summary>Current system-owned state.</summary>
        public FlowFieldState State => _state;

        /// <summary>Last resolved walkable target cell the agent is following (set by the system).</summary>
        public Point ResolvedTargetCell { get; private set; }

        /// <summary>Debug: direction vector sampled from the active field on the last movement frame.</summary>
        public Vector2 CurrentDirection { get; private set; }

        private FlowFieldState _state = FlowFieldState.Idle;

        /// <summary>Queues movement toward a logical grid cell; processed by the system on the next frame.</summary>
        public void RequestField(Point targetCell)
        {
            TargetCellX = targetCell.X;
            TargetCellY = targetCell.Y;
            _hasWorldTarget = false;
            _requestId++;
            _state = FlowFieldState.Pending;
        }

        /// <summary>Queues movement toward a scene-space point (resolved to a walkable cell by the system).</summary>
        public void RequestWorldTarget(Vector2 worldTarget)
        {
            _worldTarget = worldTarget;
            _hasWorldTarget = true;
            _requestId++;
            _state = FlowFieldState.Pending;
        }

        /// <summary>Drops any target/field membership and consumes a pending request → <see cref="FlowFieldState.Idle"/>.</summary>
        public void ClearTarget()
        {
            LastProcessedRequestId = _requestId;
            _hasWorldTarget = false;
            CurrentDirection = Vector2.Zero;
            _state = FlowFieldState.Idle;
        }

        // Engine.Core-internal mutation surface for FlowFieldPathfindingSystem (same assembly).
        internal void SetSystemState(FlowFieldState state) => _state = state;

        internal void SetResolvedTarget(Point cell, Vector2 direction)
        {
            ResolvedTargetCell = cell;
            CurrentDirection = direction;
            if(!_hasWorldTarget)
            {
                TargetCellX = cell.X;
                TargetCellY = cell.Y;
            }
            else
            {
                TargetCellX = cell.X;
                TargetCellY = cell.Y;
            }
        }

        internal void SetDirection(Vector2 direction) => CurrentDirection = direction;

        internal void ResetResolvedTarget()
        {
            ResolvedTargetCell = TargetCell;
            CurrentDirection = Vector2.Zero;
        }
    }
}
