using System.Runtime.InteropServices;

namespace Editor.Backend.Settings;

/// <summary>
/// Windows-only GDI screen capture for the EyeDropper fallback: one BitBlt of
/// the virtual screen into a top-down 32bpp DIB section per capture. This adds
/// no image dependency to Editor.Backend (the preview PNG is encoded by
/// <c>NoisePng.EncodeRgb24</c>) and uses no global input hooks — the frontend
/// picks colors from the frozen snapshot through <c>eyedropper.sampleAt</c>.
/// Non-Windows runtimes report <see cref="IsSupported"/> false and never reach
/// the P/Invoke layer.
/// </summary>
internal sealed class GdiScreenCapture : IScreenCapture
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint DIB_RGB_COLORS = 0;

    public bool IsSupported => OperatingSystem.IsWindows();

    public IScreenCaptureBitmap Capture()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Screen capture is only supported on Windows.");

        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Screen capture failed: no virtual-screen metrics.");

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            throw new InvalidOperationException("Screen capture failed: GetDC returned no device context.");

        try
        {
            var memoryDc = CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero)
                throw new InvalidOperationException("Screen capture failed: CreateCompatibleDC returned no device context.");

            try
            {
                var info = new BitmapInfo
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfo>(),
                    Width = width,
                    // Negative height = top-down rows, matching PixelAt's (0, 0) = top-left.
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BI_RGB,
                };
                var dib = CreateDIBSection(memoryDc, in info, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                    throw new InvalidOperationException("Screen capture failed to allocate a DIB section.");

                try
                {
                    var previous = SelectObject(memoryDc, dib);
                    try
                    {
                        if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SRCCOPY))
                            throw new InvalidOperationException("Screen capture BitBlt failed.");

                        var bgra = new byte[width * height * 4];
                        Marshal.Copy(bits, bgra, 0, bgra.Length);
                        return new BgraScreenBitmap(width, height, bgra);
                    }
                    finally
                    {
                        SelectObject(memoryDc, previous);
                    }
                }
                finally
                {
                    DeleteObject(dib);
                }
            }
            finally
            {
                DeleteDC(memoryDc);
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private const uint BI_RGB = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr dc,
        in BitmapInfo bitmapInfo,
        uint usage,
        out IntPtr bits,
        IntPtr fileMapping,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr destinationDc,
        int destinationX,
        int destinationY,
        int width,
        int height,
        IntPtr sourceDc,
        int sourceX,
        int sourceY,
        uint rasterOperation);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    /// <summary>Adapter from the DIB's BGRA byte buffer to the seam. The alpha
    /// byte is ignored because the screen is always opaque.</summary>
    private sealed class BgraScreenBitmap : IScreenCaptureBitmap
    {
        private readonly byte[] _bgra;

        public BgraScreenBitmap(int width, int height, byte[] bgra)
        {
            Width = width;
            Height = height;
            _bgra = bgra;
        }

        public int Width { get; }

        public int Height { get; }

        public ScreenPixel PixelAt(int x, int y)
        {
            var index = (y * Width + x) * 4;
            return new ScreenPixel(_bgra[index + 2], _bgra[index + 1], _bgra[index]);
        }
    }
}
