using Editor.Backend.Graphs;
using T2D.PixelGrid;

namespace Editor.Backend.Settings;

/// <summary>Result of <c>eyedropper.capture</c>: a one-shot capture id the
/// frontend sends back to <c>eyedropper.sampleAt</c>, a downscaled preview PNG
/// (base64, at most <see cref="EyeDropperCaptureService.PreviewMaxWidth"/> wide)
/// and the full-resolution snapshot dimensions.</summary>
public sealed record EyeDropperCapture(
    string CaptureId,
    string PreviewPngBase64,
    int Width,
    int Height);

/// <summary>Result of <c>eyedropper.sampleAt</c>.</summary>
public sealed record EyeDropperColor(string Color);

/// <summary>
/// Session-scoped state for the EyeDropper fallback: the one-shot screen
/// snapshot and its short-lived full-resolution bitmap. <see cref="Capture"/>
/// downscales the snapshot into a base64 PNG preview; the full bitmap lives in
/// memory only until it is sampled once (the snapshot is consumed by its
/// sample), replaced by a newer capture, or expires after
/// <see cref="CacheTtl"/>. Sampling uses no global input hooks — the frontend
/// sends normalized click coordinates taken from the preview it already shows.
/// </summary>
public sealed class EyeDropperCaptureService
{
    public const int PreviewMaxWidth = 960;

    public static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    private readonly IScreenCapture _capture;
    private readonly TimeProvider _time;
    private (string CaptureId, IScreenCaptureBitmap Bitmap, DateTimeOffset ExpiresAt)? _entry;

    public EyeDropperCaptureService(IScreenCapture capture, TimeProvider? time = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Whether screen capture works on this OS (Windows only).</summary>
    public bool IsSupported => _capture.IsSupported;

    public EyeDropperCapture Capture()
    {
        if (!_capture.IsSupported)
            throw new InvalidOperationException("Screen capture is only supported on Windows.");

        var bitmap = _capture.Capture();
        var capture = new EyeDropperCapture(
            Guid.NewGuid().ToString("N"),
            Convert.ToBase64String(EncodePreview(bitmap)),
            bitmap.Width,
            bitmap.Height);
        _entry = (capture.CaptureId, bitmap, _time.GetUtcNow() + CacheTtl);
        return capture;
    }

    /// <summary>Maps normalized coordinates (<c>0..1</c> across the snapshot,
    /// the scale-free fraction of the preview the modal shows) onto the
    /// full-resolution bitmap and returns the sampled <c>#RRGGBB</c> color. A
    /// successful sample consumes the snapshot; later samples with the same
    /// capture id fail so a stale bitmap never lingers.</summary>
    public string SampleAt(string captureId, double nx, double ny)
    {
        if (string.IsNullOrEmpty(captureId))
            throw new ArgumentException("Capture id is required.", nameof(captureId));

        if (!double.IsFinite(nx) || !double.IsFinite(ny))
            throw new ArgumentException("Normalized coordinates must be finite numbers.", nameof(nx));

        if (!TryConsume(captureId, out var bitmap))
            throw new InvalidOperationException(
                "The screen snapshot is expired or was already sampled. Capture a new snapshot.");

        var x = ClampToPixel(nx, bitmap.Width);
        var y = ClampToPixel(ny, bitmap.Height);
        var pixel = bitmap.PixelAt(x, y);
        return $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";
    }

    private bool TryConsume(string captureId, out IScreenCaptureBitmap bitmap)
    {
        bitmap = null!;
        var entry = _entry;
        if (entry is null || !string.Equals(entry.Value.CaptureId, captureId, StringComparison.Ordinal))
            return false;

        _entry = null;
        if (_time.GetUtcNow() > entry.Value.ExpiresAt)
            return false;

        bitmap = entry.Value.Bitmap;
        return true;
    }

    private static int ClampToPixel(double normalized, int size)
        => Math.Clamp((int)Math.Round(normalized * (size - 1), MidpointRounding.AwayFromZero), 0, size - 1);

    private static byte[] EncodePreview(IScreenCaptureBitmap bitmap)
    {
        var previewWidth = Math.Min(bitmap.Width, PreviewMaxWidth);
        var previewHeight = Math.Max(1, bitmap.Height * previewWidth / bitmap.Width);
        var rgb = new byte[previewWidth * previewHeight * 3];
        for (var py = 0; py < previewHeight; py++)
        {
            var sourceY = Math.Min(bitmap.Height - 1, py * bitmap.Height / previewHeight);
            for (var px = 0; px < previewWidth; px++)
            {
                var sourceX = Math.Min(bitmap.Width - 1, px * bitmap.Width / previewWidth);
                var pixel = bitmap.PixelAt(sourceX, sourceY);
                var index = (py * previewWidth + px) * 3;
                rgb[index] = pixel.R;
                rgb[index + 1] = pixel.G;
                rgb[index + 2] = pixel.B;
            }
        }

        return NoisePng.EncodeRgb24(rgb, previewWidth, previewHeight);
    }
}
