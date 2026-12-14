using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Integrates every <see cref="CharacterControllerComponent"/>'s velocity
    /// each frame, accumulating gravity when the component enables it.
    /// Entities WITH a <see cref="PhysicsBodyComponent"/> are velocity-driven:
    /// the controller sets the Aether body's linear velocity (world units) and
    /// <see cref="PhysicsSystem"/>'s post-step sync moves the transform —
    /// contacts resolve floors/ceilings/walls. Writing the transform directly
    /// for a physics-body entity would teleport the body into whatever it
    /// rests on every tick, and the penetration solver only corrects a
    /// fraction of each overlap, so the entity sinks through floors (the
    /// pre-fix fall-through bug).
    /// Entities WITHOUT a physics body move kinematically: the velocity is
    /// applied straight to the <see cref="TransformComponent"/>, with no
    /// collision detection or response (as before).
    /// <para>
    /// Play-mode only (<c>UsedInEditor</c> stays false, the <c>GameSystem</c>
    /// default) so editing/stopping never drifts scene transforms.
    /// </para>
    /// </summary>
    public class CharacterControllerSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        public CharacterControllerSystem()
        {
            RequiredComponents = Query.Has<CharacterControllerComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if(!playing)
                return;

            foreach(var entity in gameObjects)
            {
                var component = entity.GetComponent<CharacterControllerComponent>();
                if(component is null || !component.isEnabled)
                    continue;

                if(component.UseGravity)
                {
                    // Y grows downward: gravity accelerates VelocityY upward until
                    // the terminal fall speed clamps it.
                    component.VelocityY = Math.Min(
                        component.VelocityY + component.Gravity * deltaTime,
                        component.MaxFallSpeed);
                }

                // Velocity-driven path: a physics body converts the controller's
                // pixel velocity into world units and lets the physics step own
                // both the movement and the collision response. The transform
                // follows through PhysicsSystem's post-step sync — never write
                // it here, or the body gets teleported into the floor each tick.
                var bodyComp = entity.GetComponent<PhysicsBodyComponent>();
                var physicsBody = bodyComp?.physicsBody;
                if(physicsBody != null)
                {
                    float ppm = ContextScene?.Physics != null && ContextScene.Physics.PixelsPerMeter > 0f
                        ? ContextScene.Physics.PixelsPerMeter
                        : 64f;
                    physicsBody.LinearVelocity = new Microsoft.Xna.Framework.Vector2(
                        component.VelocityX / ppm,
                        component.VelocityY / ppm);
                    continue;
                }

                // Kinematic path (no physics body): transform-only movement,
                // unchanged — no collision detection or response.
                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null)
                    continue;

                transform.X += component.VelocityX * deltaTime;
                transform.Y += component.VelocityY * deltaTime;
            }
        }
    }
}
