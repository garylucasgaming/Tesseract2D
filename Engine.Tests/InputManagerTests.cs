using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Tests;

public sealed class InputManagerTests
{
    private static GamePadState PadWithA() => new(
        new GamePadThumbSticks(new Vector2(0.5f, -0.25f), Vector2.Zero),
        new GamePadTriggers(0.75f, 0.1f),
        new GamePadButtons(Buttons.A),
        new GamePadDPad());

    [Fact]
    public void CapturesMouseButtonsWheelKeyboardAndGamepad()
    {
        var gamePad = PadWithA();
        var source = new NullInputSource
        {
            MousePosition = new Vector2(12, 34),
            IsLeftButtonDown = true,
            IsRightButtonDown = true,
            IsMiddleButtonDown = true,
            ScrollWheelValue = 240,
            KeyboardState = new KeyboardState(Keys.W),
            GamepadState = gamePad,
        };
        var input = new InputManager(source);

        input.Update();

        Assert.Equal(new Vector2(12, 34), input.MousePosition);
        Assert.True(input.IsLeftButtonDown);
        Assert.True(input.IsRightButtonDown);
        Assert.True(input.IsMiddleButtonDown);
        Assert.Equal(240, input.ScrollWheelValue);
        Assert.Equal(240, input.ScrollWheelDelta);
        Assert.True(input.KeyboardState.IsKeyDown(Keys.W));
        Assert.Equal(ButtonState.Pressed, input.PadState.Buttons.A);
        Assert.Equal(0.5f, input.PadState.ThumbSticks.Left.X, 4);
        Assert.Equal(0.75f, input.PadState.Triggers.Left, 4);
        Assert.False(input.PreviousLeftButtonDown);
    }

    [Fact]
    public void PreviousStateTracksMouseWheelAndButtons()
    {
        var source = new NullInputSource
        {
            MousePosition = new Vector2(5, 6),
            IsLeftButtonDown = true,
            IsRightButtonDown = true,
            ScrollWheelValue = 120,
        };
        var input = new InputManager(source);

        input.Update();
        source.MousePosition = new Vector2(9, 10);
        source.IsLeftButtonDown = false;
        source.IsRightButtonDown = false;
        source.ScrollWheelValue = 180;
        input.Update();

        Assert.Equal(new Vector2(9, 10), input.MousePosition);
        Assert.Equal(new Vector2(5, 6), input.PreviousMousePosition);
        Assert.True(input.PreviousLeftButtonDown);
        Assert.False(input.IsLeftButtonDown);
        Assert.False(input.IsRightButtonDown);
        Assert.Equal(60, input.ScrollWheelDelta);

        source.ScrollWheelValue = 180;
        input.Update();
        Assert.Equal(0, input.ScrollWheelDelta);
    }

    [Fact]
    public void MouseMoveDeltaUsesPreviousSnapshot()
    {
        var source = new NullInputSource { MousePosition = new Vector2(10, 20) };
        var input = new InputManager(source);
        Vector2? observed = null;
        input.OnMouseMoved += (_, delta) => observed = delta;

        input.Update();
        source.MousePosition = new Vector2(14, 18);
        input.Update();

        Assert.Equal(new Vector2(4, -2), observed);
    }
}
