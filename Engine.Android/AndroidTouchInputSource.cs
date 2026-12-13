using System;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;

namespace Engine.Android
{
    /// <summary>
    /// Touch input for the shared <see cref="IInputSource"/> contract: the primary
    /// (first active) touch point maps to the mouse-shaped snapshot — position and
    /// left button. The soft keyboard passthrough stays Keyboard.GetState(); wheel
    /// and middle/right buttons stay neutral since Alpha has no Android bindings
    /// for them yet.
    /// <para>
    /// Touch coordinates are surface pixels; consumers that need authored-project
    /// coordinates must map through the letterbox viewport themselves (same gap the
    /// desktop mouse has before device tuning).
    /// </para>
    /// </summary>
    public sealed class AndroidTouchInputSource : IInputSource
    {
        /// <summary>
        /// Optional focus provider wired by the hosting window; defaults to always
        /// focused when the host does not supply one.
        /// </summary>
        public Func<bool>? IsActiveProvider { get; set; }

        public InputSnapshot Capture()
        {
            var touches = TouchPanel.GetState();

            var position = Vector2.Zero;
            var leftDown = false;
            for(var i = 0; i < touches.Count; i++)
            {
                var touch = touches[i];
                if(touch.State == TouchLocationState.Pressed || touch.State == TouchLocationState.Moved)
                {
                    position = touch.Position;
                    leftDown = true;
                    break;
                }
            }

            return new InputSnapshot(
                position,
                leftDown,
                Keyboard.GetState(),
                rightButtonDown: false,
                middleButtonDown: false,
                scrollWheelValue: 0,
                gamePadState: GamePad.GetState(PlayerIndex.One),
                IsActiveProvider?.Invoke() ?? true);
        }
    }
}
