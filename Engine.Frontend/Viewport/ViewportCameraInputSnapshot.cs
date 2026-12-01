using Microsoft.Xna.Framework;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Snapshot of viewport camera input state captured each frame.
/// </summary>
public sealed record ViewportCameraInputSnapshot
{
    public bool RightButtonDown { get; init; }
    public Point MousePosition { get; init; }
    public Point PreviousMousePosition { get; init; }
    public bool W { get; init; }
    public bool A { get; init; }
    public bool S { get; init; }
    public bool D { get; init; }
    public bool Up { get; init; }
    public bool Down { get; init; }
    public bool Left { get; init; }
    public bool ArrowRight { get; init; }
    public bool MiddleButtonDown { get; init; }
    public int ScrollWheelDelta { get; init; }

    public ViewportCameraInputSnapshot(
        bool RightButtonDown,
        Point MousePosition,
        Point PreviousMousePosition,
        bool W,
        bool A,
        bool S,
        bool D,
        bool Up,
        bool Down,
        bool Left,
        bool ArrowRight,
        bool MiddleButtonDown = false,
        int ScrollWheelDelta = 0)
    {
        this.RightButtonDown = RightButtonDown;
        this.MousePosition = MousePosition;
        this.PreviousMousePosition = PreviousMousePosition;
        this.W = W;
        this.A = A;
        this.S = S;
        this.D = D;
        this.Up = Up;
        this.Down = Down;
        this.Left = Left;
        this.ArrowRight = ArrowRight;
        this.MiddleButtonDown = MiddleButtonDown;
        this.ScrollWheelDelta = ScrollWheelDelta;
    }
}
