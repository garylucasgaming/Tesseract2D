using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Session-backed implementation of <see cref="IViewportCameraInput"/>.
/// Builds the same snapshot as the former direct MonoGame reader, but reads the
/// engine's once-per-frame <see cref="InputManager"/> capture so the viewport,
/// gizmos and gameplay share one device read and one previous-state record.
/// </summary>
public sealed class SessionViewportCameraInput : IViewportCameraInput
{
    private readonly Func<InputManager?> _input;

    public SessionViewportCameraInput(InputManager input)
        : this(() => input)
    {
    }

    public SessionViewportCameraInput(Func<InputManager?> input)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
    }

    public ViewportCameraInputSnapshot Read()
    {
        var input = _input();
        if (input is null)
            return Empty();

        var keyboard = input.KeyboardState;
        return new ViewportCameraInputSnapshot(
            RightButtonDown: input.IsRightButtonDown,
            MousePosition: ToPoint(input.MousePosition),
            PreviousMousePosition: ToPoint(input.PreviousMousePosition),
            W: keyboard.IsKeyDown(Keys.W),
            A: keyboard.IsKeyDown(Keys.A),
            S: keyboard.IsKeyDown(Keys.S),
            D: keyboard.IsKeyDown(Keys.D),
            Up: keyboard.IsKeyDown(Keys.Up),
            Down: keyboard.IsKeyDown(Keys.Down),
            Left: keyboard.IsKeyDown(Keys.Left),
            ArrowRight: keyboard.IsKeyDown(Keys.Right),
            MiddleButtonDown: input.IsMiddleButtonDown,
            ScrollWheelDelta: input.ScrollWheelDelta);
    }

    private static Point ToPoint(Vector2 value) => new((int)value.X, (int)value.Y);

    private static ViewportCameraInputSnapshot Empty() => new(
        RightButtonDown: false,
        MousePosition: Point.Zero,
        PreviousMousePosition: Point.Zero,
        W: false,
        A: false,
        S: false,
        D: false,
        Up: false,
        Down: false,
        Left: false,
        ArrowRight: false);
}
