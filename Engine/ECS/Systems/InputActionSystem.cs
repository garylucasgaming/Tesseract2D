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
    /// <para>
    /// Press/release events come from the manager's own edge sets — the exact flags
    /// the static <see cref="Input"/> façade reads — so both paths share semantics,
    /// including the focus-loss guard, action contexts and rebind re-baselining.
    /// </para>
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
                var hasAction = !string.IsNullOrWhiteSpace(actionName);
                var isDown = hasAction && _inputManager.IsActionDown(actionName);

                // While stopped or disabled only mirror held state; a play/stop
                // transition re-baselines so a held key never fires a new press.
                if(!playing || !component.isEnabled)
                {
                    component.ResetState(isDown);
                    continue;
                }

                component.ResetState(isDown);
                if(!hasAction)
                    continue;

                if(_inputManager.WasActionPressed(actionName))
                    component.OnPressed.Invoke();

                if(_inputManager.WasActionReleased(actionName))
                    component.OnReleased.Invoke();
            }
        }
    }
}
