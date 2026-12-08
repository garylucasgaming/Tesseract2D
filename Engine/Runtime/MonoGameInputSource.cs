using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Reads the current MonoGame keyboard, mouse and player-one gamepad state.
    /// </summary>
    public sealed class MonoGameInputSource : IInputSource
    {
        /// <summary>
        /// Optional focus provider wired by the hosting window; defaults to always
        /// focused when the host does not supply one.
        /// </summary>
        public Func<bool>? IsActiveProvider { get; set; }

        public InputSnapshot Capture()
        {
            var mouse = Mouse.GetState();
            return new InputSnapshot(
                new Vector2(mouse.X, mouse.Y),
                mouse.LeftButton == ButtonState.Pressed,
                Keyboard.GetState(),
                mouse.RightButton == ButtonState.Pressed,
                mouse.MiddleButton == ButtonState.Pressed,
                mouse.ScrollWheelValue,
                GamePad.GetState(PlayerIndex.One),
                IsActiveProvider?.Invoke() ?? true);
        }
    }
}
