namespace Editor.Backend.Settings;

/// <summary>
/// Seam for the EyeDropper fallback's screen capture, so the pipeline around it
/// (preview encoding, cache TTL/eviction, sampling math) is testable without a
/// real screen. The production implementation (<see cref="GdiScreenCapture"/>)
/// grabs the virtual screen once per capture; it is Windows-only, which
/// <see cref="IsSupported"/> reports so the command layer can fail structured.
/// </summary>
public interface IScreenCapture
{
    /// <summary>Whether screen capture works on the current OS (Windows only).</summary>
    bool IsSupported { get; }

    IScreenCaptureBitmap Capture();
}

/// <summary>
/// An opaque full-resolution screen snapshot. Coordinates run over the whole
/// virtual screen with the origin already baked in, so (0, 0) is the top-left
/// pixel of the captured area.
/// </summary>
public interface IScreenCaptureBitmap
{
    int Width { get; }

    int Height { get; }

    ScreenPixel PixelAt(int x, int y);
}

/// <summary>An 8-bit sRGB screen pixel; the screen is opaque, so no alpha.</summary>
public readonly record struct ScreenPixel(byte R, byte G, byte B);
