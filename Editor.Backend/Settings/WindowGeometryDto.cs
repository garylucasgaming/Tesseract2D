namespace Editor.Backend.Settings;

public sealed record WindowGeometryDto(
    int X,
    int Y,
    int Width,
    int Height,
    bool IsMaximized = false)
{
    /// <summary>
    /// Returns a copy enlarged to the declared tool-window floor. Non-positive
    /// dimensions are ignored so a manifest may constrain either axis independently.
    /// </summary>
    public WindowGeometryDto WithMinimumSize(int minWidth, int minHeight)
    {
        var width = minWidth > 0 ? Math.Max(Width, minWidth) : Width;
        var height = minHeight > 0 ? Math.Max(Height, minHeight) : Height;

        return width == Width && height == Height
            ? this
            : this with { Width = width, Height = height };
    }
}
