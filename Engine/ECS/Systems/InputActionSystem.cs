using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Polls the session's <see cref="InputManager"/> action map for every entity with
    /// an <see cref="InputActionComponent"/> and invokes that component's GameEvents.
    /// It also runs while editing/stopped, but only re-baselines component state; events
    /// fire solely while <see cref="IEngineContext.PlayState"/> is true.
    /// </summary>
    public class InputActionSystem : GameSystem
    {
        private readonly InputManager _inputManager;

        public override IComponentQuery RequiredComponents { get; set; }

        public InputActionSystem(InputManager inputManager)
        {
            _inputManager = inputManager;
            RequiredComponents = Query.Has<InputActionComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;

            foreach(var entity in gameObjects)
            {
                var component = entity.GetComponent<InputActionComponent>();
                if(component is null)
                    continue;

                var actionName = component.ActionName;
                var isDown = !string.IsNullOrWhiteSpace(actionName) &&
                    _inputManager.IsActionDown(actionName);

                if(!playing || !component.isEnabled)
                {
                    component.ResetState(isDown);
                    continue;
                }

                component.Evaluate(isDown);
            }
        }
    }
}
