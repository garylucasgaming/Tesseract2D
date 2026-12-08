using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Raises authored <see cref="GameEvent"/>s when a named gameplay action from the
    /// engine-owned action map is pressed or released. The component is inert outside
    /// play mode; <c>InputActionSystem</c> re-baselines it while editing/stopped so a
    /// held key never fires a new press when Play begins.
    /// </summary>
    public class InputActionComponent : GameComponent
    {
        private string _actionName = string.Empty;

        [Header("Input")]
        public string ActionName
        {
            get => _actionName;
            set => _actionName = value ?? string.Empty;
        }

        public GameEvent OnPressed { get; set; } = new GameEvent();
        public GameEvent OnReleased { get; set; } = new GameEvent();

        [IgnoreAttribute]
        public bool IsDown { get; private set; }

        /// <summary>Sets held state without firing events; the system re-baselines with this.</summary>
        internal void ResetState(bool isDown)
        {
            IsDown = isDown;
        }
    }
}
