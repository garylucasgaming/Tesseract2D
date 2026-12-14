using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Engine.Frontend.Host;

/// <summary>
/// Post-capture image operations for <c>viewport.screenshot</c>. The render path
/// stays untouched: <see cref="ShaderPreviewService.CaptureSceneView"/> returns
/// PNG bytes at full viewport size, and these helpers resample those bytes after
/// the fact (on the command thread, via GDI+ System.Drawing) for the optional
/// <c>scale</c> downscale and the <c>includeThumbnail</c> preview. Failures are
/// honest: they return a structured issue string instead of throwing or writing
/// a broken file.
/// </summary>
public static class ScreenshotScaler
{
    /// <summary>
    /// Decodes a captured PNG and resamples it by <paramref name="scale"/> with
    /// high-quality bicubic interpolation, returning a PNG at the scaled size.
    /// </summary>
    /// <param name="pngBytes">Full-resolution PNG bytes (e.g. a <c>viewport.screenshot</c> capture).</param>
    /// <param name="scale">Downscale factor in (0, 1]; 1.0 keeps the original size.</param>
    /// <param name="scaledPng">Re-encoded PNG bytes at the scaled size (empty when false is returned).</param>
    /// <param name="width">Scaled pixel width (0 when false is returned).</param>
    /// <param name="height">Scaled pixel height (0 when false is returned).</param>
    /// <param name="issue">Structured failure note ("scale-out-of-range", "scale-failed: …") when false is returned; null otherwise.</param>
    /// <returns>true when scaling succeeded and <paramref name="scaledPng"/> holds a valid PNG.</returns>
    public static bool TryScalePng(
        byte[] pngBytes,
        double scale,
        out byte[] scaledPng,
        out int width,
        out int height,
        out string? issue)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        scaledPng = Array.Empty<byte>();
        width = 0;
        height = 0;

        if (pngBytes.Length == 0 || double.IsNaN(scale) || scale is <= 0.0 or > 1.0)
        {
            issue = "scale-out-of-range";
            return false;
        }

        try
        {
            // Keep the stream alive for the lifetime of the Bitmap: GDI+ reads
            // the underlying bytes lazily, so a collected stream fails the
            // decode nondeterministically.
            var stream = new MemoryStream(pngBytes);
            using var source = new Bitmap(stream);
            width = Math.Max(1, (int)Math.Round(source.Width * scale));
            height = Math.Max(1, (int)Math.Round(source.Height * scale));
            scaledPng = Resample(source, width, height);
            GC.KeepAlive(stream);
            issue = null;
            return true;
        }
        catch (Exception exception)
        {
            scaledPng = Array.Empty<byte>();
            width = 0;
            height = 0;
            issue = $"scale-failed: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// Decodes a captured PNG and produces a thumbnail whose long side is at
    /// most <paramref name="maxSide"/> pixels (aspect ratio preserved). Images
    /// already within the bound are returned unchanged.
    /// </summary>
    /// <param name="pngBytes">PNG bytes to thumbnail (the scaled or full-res capture).</param>
    /// <param name="maxSide">Maximum long side in pixels (e.g. 256).</param>
    /// <param name="thumbnailPng">Thumbnail PNG bytes (input bytes or a re-encoded downscale; empty when false is returned).</param>
    /// <param name="issue">Structured failure note ("thumbnail-out-of-range", "thumbnail-failed: …") when false is returned; null otherwise.</param>
    /// <returns>true when the thumbnail was produced and <paramref name="thumbnailPng"/> holds a valid PNG.</returns>
    public static bool TryThumbnailPng(
        byte[] pngBytes,
        int maxSide,
        out byte[] thumbnailPng,
        out string? issue)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        thumbnailPng = Array.Empty<byte>();

        if (pngBytes.Length == 0 || maxSide <= 0)
        {
            issue = "thumbnail-out-of-range";
            return false;
        }

        try
        {
            var stream = new MemoryStream(pngBytes);
            using var source = new Bitmap(stream);
            var factor = Math.Min(1.0, maxSide / (double)Math.Max(source.Width, source.Height));
            var width = Math.Max(1, (int)Math.Round(source.Width * factor));
            var height = Math.Max(1, (int)Math.Round(source.Height * factor));
            if (width == source.Width && height == source.Height)
            {
                // Already within the thumbnail bounds: ride the capture bytes
                // instead of re-encoding an identical image.
                thumbnailPng = pngBytes;
            }
            else
            {
                thumbnailPng = Resample(source, width, height);
            }

            GC.KeepAlive(stream);
            issue = null;
            return true;
        }
        catch (Exception exception)
        {
            thumbnailPng = Array.Empty<byte>();
            issue = $"thumbnail-failed: {exception.Message}";
            return false;
        }
    }

    /// <summary>Draws <paramref name="source"/> onto a new bitmap of the target size with high-quality settings and encodes it as PNG.</summary>
    private static byte[] Resample(Bitmap source, int targetWidth, int targetHeight)
    {
        using var target = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(target))
        {
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, new Rectangle(0, 0, targetWidth, targetHeight));
        }

        using var output = new MemoryStream();
        target.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
