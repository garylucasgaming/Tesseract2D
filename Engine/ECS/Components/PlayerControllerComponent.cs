using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Maps named gameplay actions from the engine-owned action map onto movement
    /// and authored <see cref="GameEvent"/>s. Axis actions (<c>HorizontalAction</c>/
    /// <c>VerticalAction</c>) are read through the same per-action deadzone/invert/
    /// sensitivity math the static <see cref="Input"/> façade exposes; this component
    /// then applies its own radial <see cref="Deadzone"/> and diagonal normalization
    /// so keyboard 2-axis input is not faster diagonally. Button actions fire their
    /// GameEvent on the press edge only.
    /// <para>
    /// The component holds no edge state of its own (press edges are consumed within
    /// the frame), so a Play/Stop transition needs no re-baselining. When the entity
    /// also has a <see cref="CharacterControllerComponent"/>, input drives that
    /// controller's velocity; otherwise movement applies to the
    /// <see cref="TransformComponent"/> directly.
    /// </para>
    /// </summary>
    public class PlayerControllerComponent : GameComponent
    {
        private string _horizontalAction = string.Empty;
        private string _verticalAction = string.Empty;
        private string _jumpAction = string.Empty;
        private string _fireAction = string.Empty;
        private string _interactAction = string.Empty;

        [Header("Input")]
        public string HorizontalAction
        {
            get => _horizontalAction;
            set => _horizontalAction = value ?? string.Empty;
        }

        public string VerticalAction
        {
            get => _verticalAction;
            set => _verticalAction = value ?? string.Empty;
        }

        [Header("Movement")]
        public float Speed { get; set; } = 300f;

        /// <summary>
        /// Radial deadzone applied to the combined move vector after the action
        /// map's own per-action deadzone: magnitudes below it snap to zero.
        /// </summary>
        public float Deadzone { get; set; } = 0.15f;

        [Header("Button Actions")]
        public string JumpAction
        {
            get => _jumpAction;
            set => _jumpAction = value ?? string.Empty;
        }

        public GameEvent OnJumpPressed { get; set; } = new GameEvent();

        public string FireAction
        {
            get => _fireAction;
            set => _fireAction = value ?? string.Empty;
        }

        public GameEvent OnFirePressed { get; set; } = new GameEvent();

        public string InteractAction
        {
            get => _interactAction;
            set => _interactAction = value ?? string.Empty;
        }

        public GameEvent OnInteractPressed { get; set; } = new GameEvent();

        /// <summary>
        /// Optional StateComponent bindings, applied by the system on the same
        /// press edge as the GameEvents above: when a binding names a state the
        /// same GameObject's <see cref="StateComponent"/> has registered, it
        /// transitions there after the GameEvent fires. Empty disables the
        /// binding; unregistered names no-op (strict <c>SetState</c>).
        /// </summary>
        [Header("State Bindings")]
        [HelpBox("Optional: on the action's press edge, this object's StateComponent transitions to this registered state (after the GameEvent fires). Empty disables the binding.")]
        public string JumpState { get; set; } = string.Empty;

        [HelpBox("Optional: on the action's press edge, this object's StateComponent transitions to this registered state (after the GameEvent fires). Empty disables the binding.")]
        public string FireState { get; set; } = string.Empty;

        [HelpBox("Optional: on the action's press edge, this object's StateComponent transitions to this registered state (after the GameEvent fires). Empty disables the binding.")]
        public string InteractState { get; set; } = string.Empty;

        /// <summary>Last deadzone/normalized move vector computed by the system; debug/tests only, never serialized.</summary>
        [IgnoreAttribute]
        public Vector2 MoveInput { get; internal set; }

        /// <summary>
        /// Deadzone + diagonal normalization for a combined axis pair: magnitudes
        /// under <see cref="Deadzone"/> snap to zero, and a magnitude above 1 is
        /// scaled back down to 1. Per-action deadzone/invert/sensitivity has already
        /// been applied by the action map (<c>Input.GetAxis</c>) before this runs.
        /// </summary>
        public Vector2 ResolveMoveVector(float horizontal, float vertical)
        {
            var vector = new Vector2(horizontal, vertical);
            var magnitude = vector.Length();

            if(magnitude < Deadzone)
                return Vector2.Zero;

            if(magnitude > 1f)
                vector /= magnitude;

            return vector;
        }
    }
}
