using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Deterministic input source for headless hosts and tests.
    /// </summary>
    public sealed class NullInputSource : IInputSource
    {
        public Vector2 MousePosition { get; set; }
        public bool IsLeftButtonDown { get; set; }
        public bool IsRightButtonDown { get; set; }
        public bool IsMiddleButtonDown { get; set; }
        public int ScrollWheelValue { get; set; }
        public KeyboardState KeyboardState { get; set; } = new KeyboardState();
        public GamePadState GamepadState { get; set; } = default;
        public bool HasFocus { get; set; } = true;

        public InputSnapshot Capture()
        {
            return new InputSnapshot(
                MousePosition,
                IsLeftButtonDown,
                KeyboardState,
                IsRightButtonDown,
                IsMiddleButtonDown,
                ScrollWheelValue,
                GamepadState,
                HasFocus);
        }
    }
}
