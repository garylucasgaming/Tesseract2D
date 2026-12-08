using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Runs the <see cref="GraphComponent"/> bound to each entity when play
    /// mode starts: the graph evaluates once from its entry nodes and stops.
    /// This is the graph framework's Play trigger contract, matching the
    /// Timeline shape — a play-state edge, not a per-frame tick — so every
    /// consumer (Dialogue, Noise, Animation Tree, Shader Forge) gets the same
    /// lifecycle. Components can also be evaluated directly through
    /// <see cref="GraphComponent.Run"/> for manual/scripted triggering.
    /// </summary>
    public class GraphSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        private bool _playedThisSession;

        public GraphSystem()
        {
            RequiredComponents = Query.Has<GraphComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if (!playing)
            {
                _playedThisSession = false;
                return;
            }

            if (_playedThisSession)
                return;

            _playedThisSession = true;

            foreach (var entity in gameObjects)
            {
                var component = entity.GetComponent<GraphComponent>();
                if (component is null || !component.isEnabled)
                    continue;

                component.Run(ContextScene?.Context);
            }
        }
    }
}
