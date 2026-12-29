using Engine.Core.ECS;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Unity-flavoured toggle group: toggles that reference this component via
    /// <see cref="UIToggleComponent.Group"/> are mutually exclusive. With
    /// <see cref="AllowSwitchOff"/> false (default) the active toggle cannot be
    /// turned off by clicking/submitting it again; with true the group may be
    /// left with no checked toggle. Toggles without a group behave exactly as
    /// before.
    /// </summary>
    public class UIToggleGroupComponent : GameComponent
    {
        private readonly List<UIToggleComponent> _toggles = new();
        private bool _isNotifying;

        /// <summary>When true, the currently checked toggle may be unchecked, leaving the group empty.</summary>
        public bool AllowSwitchOff { get; set; } = false;

        /// <summary>Toggles that currently reference this group.</summary>
        [Browsable(false)]
        public IReadOnlyList<UIToggleComponent> Toggles => _toggles;

        /// <summary>The first checked toggle in this group, if any.</summary>
        [Browsable(false)]
        public UIToggleComponent? ActiveToggle
        {
            get
            {
                foreach(var toggle in _toggles)
                {
                    if(toggle != null && toggle.Checked)
                        return toggle;
                }

                return null;
            }
        }

        /// <summary>True when at least one toggle in this group is checked.</summary>
        [Browsable(false)]
        public bool AnyTogglesOn => ActiveToggle != null;

        /// <summary>Makes <paramref name="toggle"/> participate in this group (sets its Group reference).</summary>
        public void RegisterToggle(UIToggleComponent? toggle)
        {
            if(toggle == null)
                return;

            toggle.Group = this;
        }

        /// <summary>Removes <paramref name="toggle"/> from this group if it references it.</summary>
        public void UnregisterToggle(UIToggleComponent? toggle)
        {
            if(toggle == null)
                return;

            if(ReferenceEquals(toggle.Group, this))
                toggle.Group = null;
        }

        internal void Register(UIToggleComponent toggle)
        {
            if(toggle == null || _toggles.Contains(toggle))
                return;

            _toggles.Add(toggle);
        }

        internal void Unregister(UIToggleComponent toggle)
        {
            if(toggle == null)
                return;

            _toggles.Remove(toggle);
        }

        internal bool CanSetChecked(UIToggleComponent toggle, bool value)
        {
            if(value)
                return true;

            if(AllowSwitchOff)
                return true;

            // Without AllowSwitchOff, at least one toggle must stay on: only
            // allow turning a toggle off if another group member is checked.
            foreach(var other in _toggles)
            {
                if(other != null && !ReferenceEquals(other, toggle) && other.Checked)
                    return true;
            }

            return false;
        }

        internal void NotifyToggleChanged(UIToggleComponent toggle)
        {
            if(_isNotifying || toggle == null || !toggle.Checked)
                return;

            _isNotifying = true;
            try
            {
                // Snapshot: unchecked toggles fire Toggled, whose handlers may
                // mutate membership or state.
                var snapshot = _toggles.ToArray();
                foreach(var other in snapshot)
                {
                    if(other == null || ReferenceEquals(other, toggle))
                        continue;

                    if(other.Checked)
                        other.SetChecked(false);
                }
            }
            finally
            {
                _isNotifying = false;
            }
        }
    }
}
