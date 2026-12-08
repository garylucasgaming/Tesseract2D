using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Integrates every <see cref="CharacterControllerComponent"/>'s velocity onto
    /// its <see cref="TransformComponent"/> each frame, accumulating gravity when
    /// the component enables it. Transform-based movement only: this system never
    /// touches Aether bodies (<c>PhysicsSystem</c>/<c>PhysicsManager</c> own their
    /// own world positions) and performs no collision detection or response.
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

                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null)
                    continue;

                transform.X += component.VelocityX * deltaTime;
                transform.Y += component.VelocityY * deltaTime;
            }
        }
    }
}
