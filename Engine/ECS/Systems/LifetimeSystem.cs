using Engine.Core.ECS.Components;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every enabled <see cref="LifetimeComponent"/> countdown and
    /// executes expiry DEFERRED (doc 35 §4.5): the scan only collects expired
    /// components; <see cref="LifetimeComponent.Expired"/> fires and the
    /// <see cref="LifetimeExpiryAction.DestroyEntity"/> destroy runs after the
    /// scan, so a handler destroying entities (its own included) cannot
    /// re-enter the iteration or skip other expiring components that frame.
    ///
    /// Expiry order: the component is marked expired and stops counting
    /// BEFORE <see cref="LifetimeComponent.Expired"/> fires (handlers observe
    /// consistent state), then <see cref="LifetimeExpiryAction.DestroyEntity"/>
    /// destroys the owning entity. An entity already destroyed by an earlier
    /// handler in the same queue is skipped, but its event still fires first.
    ///
    /// Pausing (play mode off) freezes the countdown because the system's
    /// update is gated. Play-mode only (<c>UsedInEditor</c> stays false, the
    /// <c>GameSystem</c> default). Registered in the gameplay band before the
    /// UI/script bands, so expiry events land in the same frame scripts read
    /// them.
    /// </summary>
    public class LifetimeSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        private readonly List<(GameObject Entity, LifetimeComponent Lifetime)> _expiredThisFrame = new();

        public LifetimeSystem()
        {
            RequiredComponents = Query.Has<LifetimeComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if(!playing)
                return;

            // Pass 1 — advance countdowns, collect expiries (no events, no
            // destroys here).
            foreach(var entity in gameObjects)
            {
                var lifetime = entity.GetComponent<LifetimeComponent>();
                if(lifetime is null || !lifetime.isEnabled || lifetime.IsExpired)
                    continue;

                lifetime.Tick(deltaTime);
                if(lifetime.Elapsed >= lifetime.Seconds)
                    _expiredThisFrame.Add((entity, lifetime));
            }

            // Pass 2 — deferred expiry. The component settles first, then the
            // event fires, then the authored teardown action runs.
            foreach(var (entity, lifetime) in _expiredThisFrame)
            {
                if(lifetime.IsExpired)
                    continue; // an earlier handler in this queue already expired it

                lifetime.MarkExpired();

                lifetime.RaiseExpired();

                if(lifetime.ExpiryAction == LifetimeExpiryAction.DestroyEntity &&
                    entity.ContextScene != null && !entity._isDestroyed)
                {
                    entity.Destroy();
                }
            }

            _expiredThisFrame.Clear();
        }
    }
}
