using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every <see cref="PathFollowerComponent"/> along its waypoints
    /// each frame, writing <see cref="TransformComponent"/> directly (the
    /// kinematic-mover contract: entities with a Dynamic Aether body must not
    /// use this component — <c>PhysicsSystem</c>'s post-step sync would
    /// overwrite the movement; Kinematic bodies are carried by the pre-step
    /// velocity sync (and carry riders), while Static movers teleport via
    /// SetTransform and do not.
    /// <para>
    /// Play-mode only (<c>UsedInEditor</c> stays false, the <c>GameSystem</c>
    /// default) so authoring never drifts scene transforms. Registered
    /// directly after the pathfinding pair so transform writes land before
    /// <c>ScriptComponentSystem</c> reads them in the same frame.
    /// </para>
    /// </summary>
    public class PathFollowerSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        public PathFollowerSystem()
        {
            RequiredComponents = Query.Has<PathFollowerComponent>().And<TransformComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if(!playing)
                return;

            foreach(var entity in gameObjects)
            {
                var follower = entity.GetComponent<PathFollowerComponent>();
                if(follower is null || !follower.isEnabled || follower.Waypoints.Count == 0)
                    continue;

                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null)
                    continue;

                // Capture the path origin on the first play tick (or after a
                // re-enable): relative waypoints resolve against the authored
                // start position, not against wherever the mover currently is.
                if(!follower.OriginCaptured)
                    follower.CaptureOrigin(transform.WorldPosition);

                // Completed (Once mode): idle forever.
                if(follower.Completed)
                {
                    follower.SetSystemState(follower.CurrentWaypointIndex, follower.DirectionRef, false, true, 0f);
                    continue;
                }

                var state = StepFollower(follower, transform, deltaTime);
                follower.SetSystemState(state.Index, state.Direction, state.Moving, state.Completed, state.PauseTimer);
            }
        }

        private static (int Index, int Direction, bool Moving, bool Completed, float PauseTimer) StepFollower(
            PathFollowerComponent follower, TransformComponent transform, float deltaTime)
        {
            int index = follower.CurrentWaypointIndex;
            int direction = follower.DirectionRef;

            var target = follower.ResolveWaypoint(Math.Clamp(index, 0, follower.Waypoints.Count - 1));
            var position = transform.WorldPosition;
            float distance = Vector2.Distance(position, target);

            // At the waypoint (arrived this frame, or dwelling): honor the
            // dwell timer, then advance. The timer lives in the component's
            // system-owned state and survives across frames.
            if(distance <= follower.ArrivalEpsilon)
            {
                transform.WorldPosition = target;
                if(follower.PauseAtWaypoint <= 0f)
                    return AdvanceWaypoint(follower, index, direction);

                float timer = follower.PauseTimer + deltaTime;
                if(timer >= follower.PauseAtWaypoint)
                    return AdvanceWaypoint(follower, index, direction);

                return (index, direction, false, false, timer);
            }

            // Move toward the current waypoint; snap when this frame would
            // overshoot it (the dwell, if any, starts from zero next frame).
            float step = follower.MoveSpeed * deltaTime;
            if(step >= distance)
            {
                transform.WorldPosition = target;
                if(follower.PauseAtWaypoint > 0f)
                    return (index, direction, false, false, 0f);

                return AdvanceWaypoint(follower, index, direction);
            }

            var offset = target - position;
            offset /= distance; // distance > ArrivalEpsilon ≥ 0 → safe
            transform.WorldPosition = position + offset * step;
            return (index, direction, true, false, 0f);
        }

        private static (int Index, int Direction, bool Moving, bool Completed, float PauseTimer) AdvanceWaypoint(
            PathFollowerComponent follower, int index, int direction)
        {
            int count = follower.Waypoints.Count;

            switch(follower.LoopMode)
            {
                case PathLoopMode.Once:
                    if(index >= count - 1)
                        return (index, direction, false, true, 0f);
                    return (index + 1, direction, true, false, 0f);

                case PathLoopMode.PingPong:
                    int next = index + direction;
                    if(next < 0 || next > count - 1)
                    {
                        direction = -direction;
                        next = index + direction;
                        // Single-waypoint paths would oscillate forever; stop.
                        if(next < 0 || next > count - 1)
                            return (index, direction, false, true, 0f);
                    }
                    return (next, direction, true, false, 0f);

                default: // PathLoopMode.Loop
                    return ((index + 1) % count, direction, true, false, 0f);
            }
        }
    }
}
