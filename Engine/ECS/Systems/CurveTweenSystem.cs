using Engine.Core.ECS.Components;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every enabled <see cref="CurveTweenComponent"/> once per
    /// play-mode frame before scripts update, so gameplay scripts can read the
    /// fresh <see cref="CurveTweenComponent.Value"/>. Auto-starts components
    /// with <see cref="CurveTweenComponent.PlayOnStart"/> the first time the
    /// system sees them; paused/stopped tweens hold their state.
    /// </summary>
    public class CurveTweenSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        public CurveTweenSystem()
        {
            RequiredComponents = Query.Has<CurveTweenComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (ContextScene?.Context.PlayState != true)
                return;

            foreach (var entity in gameObjects)
            {
                if (entity == null || !entity.isActive)
                    continue;

                var tween = entity.GetComponent<CurveTweenComponent>();
                if (tween is null || !tween.isEnabled)
                    continue;

                if (tween.PlayOnStart && !tween.AutoPlayConsumed)
                {
                    tween.AutoPlayConsumed = true;
                    tween.Play();
                }

                tween.Advance(deltaTime);
            }
        }

        /// <summary>Resets all tracked tweens for the simulation-stop hook.</summary>
        public void ResetPlayback()
        {
            if (ContextScene?.Entities == null)
                return;

            foreach (var entity in ContextScene.Entities.GetSerializableEntities())
            {
                if (entity == null)
                    continue;
                entity.GetComponent<CurveTweenComponent>()?.ResetPlayback();
            }
        }
    }
}
