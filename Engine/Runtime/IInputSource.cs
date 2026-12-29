using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// A single frame of input captured by a session's input source.
    /// Mouse buttons, the wheel and one gamepad are captured once here so the
    /// viewport, gameplay systems and tests all read the same snapshot.
    /// </summary>
    public readonly struct InputSnapshot
    {
        public InputSnapshot(
            Vector2 mousePosition,
            bool leftButtonDown,
            KeyboardState keyboardState,
            bool rightButtonDown = false,
            bool middleButtonDown = false,
            int scrollWheelValue = 0,
            GamePadState gamePadState = default,
            bool hasFocus = true,
            string? textInput = null)
        {
            MousePosition = mousePosition;
            LeftButtonDown = leftButtonDown;
            KeyboardState = keyboardState;
            RightButtonDown = rightButtonDown;
            MiddleButtonDown = middleButtonDown;
            ScrollWheelValue = scrollWheelValue;
            GamePadState = gamePadState;
            HasFocus = hasFocus;
            TextInput = textInput ?? string.Empty;
        }

        public Vector2 MousePosition { get; }
        public bool LeftButtonDown { get; }
        public KeyboardState KeyboardState { get; }
        public bool RightButtonDown { get; }
        public bool MiddleButtonDown { get; }

        /// <summary>Absolute MonoGame wheel position; consumers diff against the previous frame.</summary>
        public int ScrollWheelValue { get; }

        /// <summary>Player-one gamepad state. One pad is the Alpha contract.</summary>
        public GamePadState GamePadState { get; }

        /// <summary>
        /// Whether the host window had input focus when this frame was captured.
        /// The action map clears all held/edge states on focus loss.
        /// </summary>
        public bool HasFocus { get; }

        /// <summary>
        /// Text delivered through an input source (for example browser paste
        /// events forwarded by the editor WebView) for this frame's focused text
        /// field. Empty when the source only reports keys/pointers.
        /// </summary>
        public string TextInput { get; }
    }

    /// <summary>
    /// Supplies input to an <see cref="InputManager"/>. Hosts choose the source so
    /// headless sessions and the MonoGame window can run the same engine code.
    /// </summary>
    public interface IInputSource
    {
        InputSnapshot Capture();
    }
}
