using Engine.Core.ECS;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Doc 35 sec. 3.4: generic focus opt-in. Attach to the GameObject of any
    /// UI element (label, panel, custom element) to make it focusable when
    /// the owning canvas enables focus navigation; buttons, sliders and
    /// toggles are focusable through their own <c>IsFocusable</c> flag
    /// instead. Deliberately NOT a UIElementComponent: a marker subclassing
    /// the element base would itself become a hit-tested canvas child and
    /// could eat pointer presses.
    /// </summary>
    public class UIFocusTargetComponent : GameComponent
    {
        public bool IsFocusable { get; set; } = true;
    }
}
