using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Dynamics;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Steers pathfinding agents with an Aether physics body: converts the
    /// direction toward the next waypoint into the body's linear velocity as
    /// direction × (<see cref="PathfinderComponent.MoveSpeed"/> /
    /// PixelsPerMeter). Arrival: velocity damping within
    /// <see cref="PathfinderComponent.StoppingDistance"/> — physics owns
    /// position (planning decision 4; the pathfinder only steers).
    ///
    /// Matching: agents WITH a <see cref="PhysicsBodyComponent"/> whose mode is
    /// <see cref="PathMovementMode.Auto"/> or an explicit
    /// <see cref="PathMovementMode.PhysicsBody"/> override (decision 3). The
    /// query requires the body COMPONENT; an explicit PhysicsBody mode with no
    /// actual Aether body (component present, body never created) fails the
    /// path outright here — no silent fallback.
    ///
    /// <see cref="PathfinderComponent.MoveSpeed"/> is read LIVE every frame
    /// (decision 5) and converted px/s → m/s via PixelsPerMeter (same ppm
    /// conventions and epsilon guard as <c>TileMapColliderSystem</c>).
    ///
    /// Documented deviation from plan decision 12 ("per physics step"): the
    /// steering runs in the per-frame <see cref="Update"/> instead of inside the
    /// physics step. Aether keeps <c>LinearVelocity</c> across sub-steps, so a
    /// per-frame write is equivalent up to one frame of latency — this system
    /// registers right AFTER <c>PhysicsSystem</c>, so the velocity written this
    /// frame is consumed by the next frame's <c>Step</c>. Keeping the system in
    /// the Frame bucket also matches its kinematic sibling.
    /// </summary>
    public class PhysicsPathfindingSystem : PathfindingSystemBase
    {
        public PhysicsPathfindingSystem()
        {
            RequiredComponents = Query.Has<PathfinderComponent>()
                .And<TransformComponent>()
                .And<PhysicsBodyComponent>();

            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            UsedInEditor = false;
        }

        private float PixelsPerMeter =>
            ContextScene?.Physics != null && ContextScene.Physics.PixelsPerMeter > 0f
                ? ContextScene.Physics.PixelsPerMeter
                : 64f;

        protected override void MoveAgents(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var scene = ContextScene;
            if(scene?.Physics == null)
                return;

            float ppm = PixelsPerMeter;

            foreach(var go in gameObjects)
            {
                var pathfinder = go.GetComponent<PathfinderComponent>();
                if(pathfinder == null || !pathfinder.isEnabled)
                    continue; // enabled filtering is manual per system

                // Explicit Kinematic override → the kinematic system's job (it
                // also fails PhysicsBody-mode entities that have no body at all).
                if(pathfinder.MovementMode == PathMovementMode.Kinematic)
                    continue;

                if(pathfinder.State != PathState.Following)
                    continue;

                var body = go.GetComponent<PhysicsBodyComponent>()?.physicsBody;

                // No silent fallback: PhysicsBody mode with no actual body →
                // Failed + event (decision 3).
                if(body == null)
                {
                    pathfinder.SetSystemState(PathState.Failed);
                    pathfinder.RaisePathCompleted();
                    continue;
                }

                // Static bodies ignore LinearVelocity — steering cannot move
                // them. That is an authored-level mistake, not a pathfinding
                // failure: leave the agent be (it never arrives; fix the body).
                if(body.BodyType == BodyType.Static)
                    continue;

                var path = pathfinder.CurrentPath;
                if(path.Count == 0)
                    continue;

                // Physics owns position: steer around the BODY's pose, not the
                // (already-synced) transform.
                var bodyPosition = body.Position * ppm;
                var stopping = MathF.Max(0f, pathfinder.StoppingDistance);
                var finalWaypoint = path[path.Count - 1];

                // Arrival: within StoppingDistance of the final waypoint → damp
                // velocity to a stop and complete. No position snapping — the
                // body decelerates where physics puts it.
                if(Vector2.DistanceSquared(bodyPosition, finalWaypoint) <= stopping * stopping)
                {
                    body.LinearVelocity = new Vector2(0f, 0f);
                    pathfinder.SetSystemState(PathState.Completed);
                    pathfinder.RaisePathCompleted();
                    continue;
                }

                // Advance the cursor over intermediate waypoints the body has
                // effectively reached (reach never below a small epsilon so a
                // zero StoppingDistance still makes progress); the FINAL
                // waypoint is governed by the arrival check above.
                var reach = MathF.Max(stopping, 2f);
                var cursor = pathfinder.WaypointCursor;
                while(cursor < path.Count - 1 &&
                      Vector2.DistanceSquared(bodyPosition, path[cursor]) <= reach * reach)
                {
                    cursor++;
                }
                pathfinder.WaypointCursor = cursor;

                var target = path[cursor];
                var direction = target - bodyPosition;
                if(direction.LengthSquared() <= 0.0001f)
                {
                    body.LinearVelocity = new Vector2(0f, 0f);
                    continue;
                }

                direction.Normalize();

                // MoveSpeed is read LIVE every frame (decision 5); px/s → m/s.
                body.LinearVelocity = direction * (pathfinder.MoveSpeed / ppm);
            }
        }
    }
}
