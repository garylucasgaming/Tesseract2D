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

    /// <summary>
    /// Crops this placement to <paramref name="bounds"/> (the shell's client
    /// rectangle in the same screen space). The viewport is an owned top-level
    /// window, so Windows never clips it to the editor; if the shell shrinks and
    /// the last slot report is stale, the viewport would otherwise keep painting
    /// outside the editor window until a fresh slot arrives.
    /// </summary>
    public ViewportPlacement ClampTo(Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return this;

        var current = ToRectangle();
        if (bounds.Contains(current))
            return this;

        var left = Math.Clamp(X, bounds.Left, bounds.Right - 1);
        var top = Math.Clamp(Y, bounds.Top, bounds.Bottom - 1);
        var width = Math.Min(X + Width, bounds.Right) - left;
        var height = Math.Min(Y + Height, bounds.Bottom) - top;
        if (width <= 0 || height <= 0)
            return this;

        return new ViewportPlacement(left, top, width, height);
    }

    public Rectangle ToRectangle() => new(X, Y, Width, Height);
}
