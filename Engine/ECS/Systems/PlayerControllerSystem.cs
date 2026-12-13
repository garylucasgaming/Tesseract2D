using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System.Collections.Generic;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Reads the session's <see cref="InputManager"/> action map — the exact values
    /// the static <see cref="Input"/> façade exposes via <c>GetAxis</c>/<c>WasPressed</c>
    /// — for every entity with a <see cref="PlayerControllerComponent"/> and maps them
    /// onto movement and authored GameEvents. Axis actions flow through the component's
    /// own radial deadzone and diagonal normalization; button actions fire their
    /// GameEvent on the press edge only, and an optional per-action StateComponent
    /// binding transitions the same GameObject's state on that same edge.
    /// <para>
    /// Play-mode only (<c>UsedInEditor</c> stays false, the <c>GameSystem</c> default):
    /// movement must never run while editing, and the component keeps no edge state,
    /// so a Play/Stop transition needs no re-baselining — press edges are cleared by
    /// every <c>InputManager.Update</c>.
    /// </para>
    /// <para>
    /// Movement writes into the entity's <see cref="CharacterControllerComponent"/>
    /// when present (velocity-level control, so gravity can keep applying);
    /// otherwise the move is applied to the <see cref="TransformComponent"/> directly.
    /// </para>
    /// </summary>
    public class PlayerControllerSystem : GameSystem
    {
        private readonly InputManager _inputManager;

        public override IComponentQuery RequiredComponents { get; set; }

        public PlayerControllerSystem(InputManager inputManager)
        {
            _inputManager = inputManager;
            RequiredComponents = Query.Has<PlayerControllerComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if(!playing)
                return;

            foreach(var entity in gameObjects)
            {
                var component = entity.GetComponent<PlayerControllerComponent>();
                if(component is null || !component.isEnabled)
                    continue;

                var moveInput = component.ResolveMoveVector(
                    GetActionAxis(component.HorizontalAction),
                    GetActionAxis(component.VerticalAction));
                component.MoveInput = moveInput;

                HandleButtonPress(entity, component.JumpAction, component.OnJumpPressed, component.JumpState);
                HandleButtonPress(entity, component.FireAction, component.OnFirePressed, component.FireState);
                HandleButtonPress(entity, component.InteractAction, component.OnInteractPressed, component.InteractState);

                ApplyMovement(entity, component, moveInput, deltaTime);
            }
        }

        /// <summary>Axis value through the façade-equivalent path; unknown/empty actions read zero.</summary>
        private float GetActionAxis(string actionName) =>
            string.IsNullOrWhiteSpace(actionName) ? 0f : _inputManager.GetActionAxis(actionName);

        /// <summary>
        /// Press-edge handling for one button action: fires the authored
        /// GameEvent, then — when a state binding is set — transitions the same
        /// GameObject's <see cref="StateComponent"/>. The binding runs after
        /// the GameEvent so scripted reactions get the first say and the
        /// declarative binding has the final one.
        /// </summary>
        private void HandleButtonPress(GameObject entity, string actionName, GameEvent gameEvent, string stateBinding)
        {
            if(string.IsNullOrWhiteSpace(actionName) || !_inputManager.WasActionPressed(actionName))
                return;

            // Press edge only: releases intentionally fire nothing here.
            gameEvent.Invoke();
            ApplyStateBinding(entity, stateBinding);
        }

        /// <summary>
        /// Optional action → state binding: an empty binding is a no-op. Uses
        /// strict <c>SetState</c>, matching how <c>AnimTreeSystem</c> consumes
        /// states — unregistered names no-op rather than silently registering
        /// states the StateComponent's authored vocabulary never declared.
        /// </summary>
        private static void ApplyStateBinding(GameObject entity, string stateBinding)
        {
            if(string.IsNullOrWhiteSpace(stateBinding))
                return;

            entity.GetComponent<StateComponent>()?.SetState(stateBinding);
        }

        private static void ApplyMovement(
            GameObject entity,
            PlayerControllerComponent component,
            Vector2 moveInput,
            float deltaTime)
        {
            var character = entity.GetComponent<CharacterControllerComponent>();
            if(character is not null)
            {
                // Velocity-level control: horizontal always follows the input so the
                // entity stops when the stick/keys release. Vertical input takes over
                // VelocityY only when a VerticalAction is bound — for top-down control
                // disable the character controller's UseGravity, otherwise gravity
                // accumulates underneath the input.
                character.VelocityX = moveInput.X * component.Speed;

                if(!string.IsNullOrWhiteSpace(component.VerticalAction))
                    character.VelocityY = moveInput.Y * component.Speed;

                return;
            }

            var transform = entity.GetComponent<TransformComponent>();
            if(transform is null || moveInput == Vector2.Zero)
                return;

            transform.X += moveInput.X * component.Speed * deltaTime;
            transform.Y += moveInput.Y * component.Speed * deltaTime;
        }
    }
}
