using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every active <see cref="TimelineChainPlayback"/> on entities
    /// with a <see cref="TimelineComponent"/>, firing Event actions through the
    /// GameEvent reflective-invocation path as accumulated time crosses each
    /// Wait. Play-once: a finished playback is dropped; re-invoking Play
    /// restarts the chain. Runs only in play mode — while editing/stopped the
    /// chains simply hold their position, and starting Play resumes from there.
    /// </summary>
    public class TimelineSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        public TimelineSystem()
        {
            RequiredComponents = Query.Has<TimelineComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if (!playing)
                return;

            foreach (var entity in gameObjects)
            {
                var component = entity.GetComponent<TimelineComponent>();
                if (component is null || !component.isEnabled)
                    continue;

                // Reverse walk so finished playbacks can be removed in place.
                for (var i = component.ActiveChains.Count - 1; i >= 0; i--)
                {
                    var playback = component.ActiveChains[i];
                    var alive = playback.Advance(deltaTime, action => ResolveTarget(action));
                    if (!alive)
                        component.ActiveChains.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Resolves an Event action's target GameObject by its authored id.
        /// Entity lookups run once per action (the bound GameEvent is cached on
        /// the action for the playback's lifetime).
        /// </summary>
        private GameObject? ResolveTarget(TimelineAction action)
        {
            if (action.Kind != TimelineActionKind.Event)
                return null;

            if (action.TargetGameObjectId == Guid.Empty)
                return null;

            return ContextScene?.Entities.Find(action.TargetGameObjectId);
        }
    }
}
