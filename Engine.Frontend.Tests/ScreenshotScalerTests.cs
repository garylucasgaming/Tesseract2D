using System.Drawing;
using System.Drawing.Imaging;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Tests for <see cref="ScreenshotScaler"/>: the post-capture GDI+ resampling
/// behind viewport.screenshot's optional scale and includeThumbnail options.
/// </summary>
public sealed class ScreenshotScalerTests
{
    private static byte[] EncodePng(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Lime);
        }

        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    private static (int Width, int Height) PngSize(byte[] pngBytes)
    {
        using var stream = new MemoryStream(pngBytes);
        using var bitmap = new Bitmap(stream);
        return (bitmap.Width, bitmap.Height);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(1.5)]
    public void TryScalePng_RejectsOutOfRangeScale(double scale)
    {
        var result = ScreenshotScaler.TryScalePng(EncodePng(64, 32), scale, out var scaled, out var width, out var height, out var issue);

        Assert.False(result);
        Assert.Empty(scaled);
        Assert.Equal(0, width);
        Assert.Equal(0, height);
        Assert.Equal("scale-out-of-range", issue);
    }

    [Fact]
    public void TryScalePng_ResamplesToTheScaledSize()
    {
        var result = ScreenshotScaler.TryScalePng(EncodePng(64, 32), 0.5, out var scaled, out var width, out var height, out var issue);

        Assert.True(result);
        Assert.Null(issue);
        Assert.Equal(32, width);
        Assert.Equal(16, height);
        Assert.Equal((32, 16), PngSize(scaled));
        Assert.NotEmpty(scaled);
    }

    [Fact]
    public void TryScalePng_ClampsToAtLeastOnePixel()
    {
        // 0.1 on a 4px wide image rounds to 0.4 → clamped to 1px, not a failure.
        var result = ScreenshotScaler.TryScalePng(EncodePng(4, 4), 0.1, out var scaled, out var width, out var height, out var issue);

        Assert.True(result);
        Assert.Null(issue);
        Assert.Equal(1, width);
        Assert.Equal(1, height);
        Assert.Equal((1, 1), PngSize(scaled));
    }

    [Fact]
    public void TryThumbnailPng_CapsTheLongSideAndPreservesAspect()
    {
        var result = ScreenshotScaler.TryThumbnailPng(EncodePng(1000, 600), ViewportScreenshotCommands.MaxThumbnailSide, out var thumbnail, out var issue);

        Assert.True(result);
        Assert.Null(issue);
        var (width, height) = PngSize(thumbnail);
        Assert.Equal(256, Math.Max(width, height));
        Assert.Equal(154, height);
    }

    [Fact]
    public void TryThumbnailPng_RidesTheCaptureBytesWhenAlreadySmallEnough()
    {
        var source = EncodePng(200, 100);

        var result = ScreenshotScaler.TryThumbnailPng(source, ViewportScreenshotCommands.MaxThumbnailSide, out var thumbnail, out var issue);

        Assert.True(result);
        Assert.Null(issue);
        Assert.Same(source, thumbnail);
    }

    [Fact]
    public void TryThumbnailPng_RejectsNonPositiveMaxSide()
    {
        var result = ScreenshotScaler.TryThumbnailPng(EncodePng(64, 32), 0, out var thumbnail, out var issue);

        Assert.False(result);
        Assert.Empty(thumbnail);
        Assert.Equal("thumbnail-out-of-range", issue);
    }
}
