using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Minimal named-state machine for a GameObject. Designers register state
    /// names per use (idle, jump, crouch, attack, locked, open, ...) and script
    /// or event logic calls <see cref="SetState"/> to transition between them.
    /// States are authored strings rather than an enum so each component
    /// instance defines its own vocabulary. Fires <see cref="OnStateChanged"/>
    /// after every successful transition.
    /// </summary>
    public class StateComponent : GameComponent
    {
        /// <summary>Registered state names. Serialized so authored states survive save/load.</summary>
        public List<string> States { get; set; } = new List<string>();

        /// <summary>State the parameterless <see cref="SetState()"/> GameEvent form transitions to; empty does nothing.</summary>
        [HelpBox("State the parameterless SetState() GameEvent form transitions to, e.g. \"Idle\".")]
        public string DefaultState { get; set; } = string.Empty;

        /// <summary>Fired after the current state changes to a different registered state.</summary>
        public GameEvent OnStateChanged { get; set; } = new GameEvent();

        /// <summary>Currently active state; runtime-only and not serialized.</summary>
        [HideInInspector]
        public string? CurrentState { get; private set; }

        /// <summary>
        /// Registers a state name. Returns false when the name is null/empty
        /// or already registered. Matching is ordinal (exact string).
        /// </summary>
        public bool AddState(string state)
        {
            if(string.IsNullOrWhiteSpace(state) || States.Contains(state))
                return false;

            States.Add(state);
            return true;
        }

        /// <summary>
        /// Removes a registered state. Returns false when it was not registered.
        /// Clears <see cref="CurrentState"/> when the removed state was active.
        /// </summary>
        public bool RemoveState(string state)
        {
            if(!States.Remove(state))
                return false;

            if(IsState(state))
                CurrentState = null;

            return true;
        }

        /// <summary>
        /// Transitions to a registered state. Returns false (no change, no
        /// event) when the name is null/empty, not registered, or already the
        /// current state.
        /// </summary>
        public bool SetState(string state)
        {
            if(string.IsNullOrWhiteSpace(state) || IsState(state) || !States.Contains(state))
                return false;

            CurrentState = state;
            OnStateChanged.Invoke();
            return true;
        }

        /// <summary>Parameterless GameEvent-callable form: transitions to <see cref="DefaultState"/> (empty does nothing).</summary>
        public void SetState() => SetState(DefaultState);

        /// <summary>True when the name is registered on this component.</summary>
        public bool HasState(string state) =>
            !string.IsNullOrWhiteSpace(state) && States.Contains(state);

        /// <summary>True when the name matches the current state exactly (ordinal).</summary>
        public bool IsState(string state) =>
            !string.IsNullOrWhiteSpace(state) &&
            string.Equals(CurrentState, state, StringComparison.Ordinal);
    }
}
