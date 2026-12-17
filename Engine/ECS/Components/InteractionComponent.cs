using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Makes an entity interactable: an interactor (the nearest enabled
    /// <see cref="PlayerControllerComponent"/> entity) inside
    /// <see cref="Radius"/> of the target pressing the interact action fires
    /// <see cref="OnInteract"/> (a GameEvent aimed at this or any entity —
    /// the usual target is this one). Resolution lives in
    /// <c>InteractionSystem</c> (small dedicated system, registered right
    /// after <c>PlayerControllerSystem</c>).
    /// <para>
    /// <see cref="InteractAction"/> left empty falls back to the interactor's
    /// own <c>PlayerControllerComponent.InteractAction</c>, so a scene needs
    /// no action-name duplication for the default flow; set it explicitly for
    /// per-target keys ("Talk" vs "Loot"). <see cref="Prompt"/> is authored
    /// display text — scripts render it (there is no built-in HUD).
    /// <see cref="OneShot"/> consumes the interaction after the first trigger
    /// (pickups, one-time switches).
    /// </para>
    /// <para>
    /// Getter-only state (<see cref="InRange"/>, <see cref="LastInteractor"/>)
    /// is system-owned for prompt rendering; the reflection serializer
    /// auto-skips it.
    /// </para>
    /// </summary>
    public class InteractionComponent : GameComponent
    {
        [Header("Interaction")]
        [Min(0)]
        [Step(1)]
        [Unit("px")]
        public float Radius = 48f;

        /// <summary>Input action name that triggers the interaction; empty = the interactor's own interact action.</summary>
        public string InteractAction
        {
            get => _interactAction;
            set => _interactAction = value ?? string.Empty;
        }
        private string _interactAction = string.Empty;

        /// <summary>Authored prompt text (scripts read it for HUD display; never rendered by the engine).</summary>
        public string Prompt
        {
            get => _prompt;
            set => _prompt = value ?? string.Empty;
        }
        private string _prompt = string.Empty;

        /// <summary>Fire <see cref="OnInteract"/> exactly once, then go dormant (until re-enabled).</summary>
        public bool OneShot = false;

        [Header("Event")]
        public GameEvent? OnInteract { get; set; } = new GameEvent();

        // ------------------------------------------------------------------
        // System-owned state (getter-only; InteractionSystem writes)
        // ------------------------------------------------------------------

        private bool _inRange;
        private GameObject? _lastInteractor;
        private bool _consumed;

        /// <summary>Proximity state from the latest frame: the nearest interactor sits within <see cref="Radius"/>.</summary>
        [Browsable(false)]
        public bool InRange => _inRange;

        /// <summary>The interactor that triggered the latest interaction (null while none has).</summary>
        [Browsable(false)]
        public GameObject? LastInteractor => _lastInteractor;

        internal bool IsConsumed => _consumed;

        internal void SetSystemRange(bool inRange, GameObject? interactor)
        {
            _inRange = inRange;
            _lastInteractor = interactor;
        }

        internal void MarkConsumed() => _consumed = true;

        /// <summary>Re-enabling re-arms a <see cref="OneShot"/> interaction and clears the range state.</summary>
        public override void OnEnabled()
        {
            base.OnEnabled();
            _consumed = false;
            _inRange = false;
            _lastInteractor = null;
        }
    }
}
