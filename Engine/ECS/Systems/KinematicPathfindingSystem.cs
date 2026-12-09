using Engine.Core.ECS.Components;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Moves pathfinding agents by advancing them along their waypoints at
    /// <see cref="PathfinderComponent.MoveSpeed"/> * deltaTime, writing
    /// <see cref="TransformComponent.WorldPosition"/> directly (v1 kinematic
    /// movement contract, planning decision 4). Arrival: final waypoint within
    /// <see cref="PathfinderComponent.StoppingDistance"/> → snap, Completed +
    /// <see cref="PathfinderComponent.PathCompleted"/>.
    ///
    /// Matching: agents WITHOUT a <see cref="PhysicsBodyComponent"/> in
    /// <see cref="PathMovementMode.Auto"/>, or ANY agent explicitly set to
    /// <see cref="PathMovementMode.Kinematic"/> (explicit override, decision 3).
    /// The explicit-mode override is per-entity runtime state no component
    /// query can express, so the warm cache takes the broad
    /// Pathfinder+Transform query and the per-entity guard in
    /// <see cref="MoveAgents"/> does the kinematic/physics split.
    ///
    /// Caveat (decision 4, documented incompatible combination): an explicit
    /// Kinematic-mode entity WITH a physics body has its transform overwritten
    /// by <c>PhysicsSystem</c>'s post-step body→transform sync for Dynamic and
    /// Kinematic Aether bodies — such an entity is only meaningful with a
    /// Static or deliberately unused body. Kept conservative for v1.
    /// </summary>
    public class KinematicPathfindingSystem : PathfindingSystemBase
    {
        public KinematicPathfindingSystem()
        {
            // Broad on purpose — see class doc: the explicit-Kinematic override
            // (Auto with a body vs. Kinematic with a body) is decided per entity.
            RequiredComponents = Query.Has<PathfinderComponent>().And<TransformComponent>();

            // Kinematic transform movement must run per rendered frame, not on
            // the fixed physics tick (decision 12).
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            UsedInEditor = false;
        }

        protected override void MoveAgents(HashSet<GameObject> gameObjects, float deltaTime)
        {
            foreach(var go in gameObjects)
            {
                var pathfinder = go.GetComponent<PathfinderComponent>();
                if(pathfinder == null || !pathfinder.isEnabled)
                    continue; // enabled filtering is manual per system

                var body = go.GetComponent<PhysicsBodyComponent>();

                // Mode split: Auto agents only when they have NO physics body
                // (Auto-with-body is the physics system's job); an explicit
                // PhysicsBody override is out too — except that this system is
                // the only one that SEES a PhysicsBody-mode entity without any
                // PhysicsBodyComponent, and it must fail loudly (decision 3:
                // no silent fallback), not strand the agent in Following.
                if(pathfinder.MovementMode == PathMovementMode.PhysicsBody)
                {
                    if(body == null && pathfinder.State == PathState.Following)
                    {
                        // Same semantics as PathfindingSystemBase.Fail: clear
                        // the path, raise PathCompleted with the FAILED result.
                        pathfinder.SetSystemPath(Array.Empty<Vector2>(), PathResult.Failed());
                        pathfinder.SetSystemState(PathState.Failed);
                        pathfinder.RaisePathCompleted();
                    }
                    continue;
                }

                if(body != null && pathfinder.MovementMode != PathMovementMode.Kinematic)
                    continue; // Auto + body → physics steering

                if(pathfinder.State != PathState.Following)
                    continue;

                var transform = go.GetComponent<TransformComponent>();
                if(transform == null)
                    continue; // guaranteed by the query, guarded anyway

                MoveAlongPath(pathfinder, transform, deltaTime);
            }
        }

        private static void MoveAlongPath(PathfinderComponent pathfinder, TransformComponent transform, float deltaTime)
        {
            var path = pathfinder.CurrentPath;
            if(path.Count == 0)
                return;

            var stopping = MathF.Max(0f, pathfinder.StoppingDistance);
            var stoppingSquared = stopping * stopping;
            var position = transform.WorldPosition;
            var finalWaypoint = path[path.Count - 1];

            // Arrival: final waypoint within StoppingDistance → snap + complete
            // (checked before moving, so a request to the current cell completes
            // on the same frame it starts following).
            if(Vector2.DistanceSquared(position, finalWaypoint) <= stoppingSquared)
            {
                transform.WorldPosition = finalWaypoint;
                pathfinder.SetSystemState(PathState.Completed);
                pathfinder.RaisePathCompleted();
                return;
            }

            // Advance as far as this frame's movement budget allows. MoveSpeed
            // is read LIVE here (decision 5): scripts can change it mid-path.
            var budget = MathF.Max(0f, pathfinder.MoveSpeed) * deltaTime;
            var cursor = pathfinder.WaypointCursor;
            while(budget > 0f && cursor < path.Count)
            {
                var target = path[cursor];
                var toTarget = target - position;
                var distance = toTarget.Length();

                if(distance <= budget)
                {
                    position = target;
                    budget -= distance;
                    cursor++;
                }
                else
                {
                    position += toTarget * (budget / distance);
                    budget = 0f;
                }
            }
            pathfinder.WaypointCursor = cursor;

            transform.WorldPosition = position;

            // Consumed the whole path this frame (position == final waypoint).
            if(cursor >= path.Count)
            {
                pathfinder.SetSystemState(PathState.Completed);
                pathfinder.RaisePathCompleted();
            }
        }
    }
}
