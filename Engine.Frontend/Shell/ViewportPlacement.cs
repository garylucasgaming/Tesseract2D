using System.Drawing;

namespace Engine.Frontend.Shell;

public readonly record struct ViewportPlacement(int X, int Y, int Width, int Height)
{
    public static ViewportPlacement From(Point shellLocation, ViewportSlotMessage slot) =>
        new(shellLocation.X + slot.X, shellLocation.Y + slot.Y, slot.Width, slot.Height);

    /// <summary>
    /// Converts a webview-relative slot to screen coordinates. React's bounding
    /// rectangle is relative to the WebView2 client area, so the shell's client
    /// origin is the correct base; its outer window location includes the title
    /// bar and invisible resize borders.
    /// </summary>
    public static ViewportPlacement FromShellGeometry(
        Point shellOuterLocation,
        Point webviewClientOrigin,
        ViewportSlotMessage slot)
    {
        _ = shellOuterLocation;
        return From(webviewClientOrigin, slot);
    }

    public Rectangle ToRectangle() => new(X, Y, Width, Height);
}
