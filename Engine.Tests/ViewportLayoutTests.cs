using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

public sealed class ViewportLayoutTests
{
    [Fact]
    public void MatchingAspectFillsTheHostExactly()
    {
        var fit = ViewportLayout.Fit(1920, 1080, 1280, 720);

        Assert.Equal(new Rectangle(0, 0, 1920, 1080), fit);
    }

    [Fact]
    public void SquareHostWithWideTargetLetterboxesTopAndBottom()
    {
        // 16:9 target in a square host: width-limited, bars top and bottom.
        var fit = ViewportLayout.Fit(1000, 1000, 1600, 900);

        Assert.Equal(new Rectangle(0, 219, 1000, 562), fit);
    }

    [Fact]
    public void WideHostWithWideTargetPillarboxesLeftAndRight()
    {
        // 16:9 target in a 10:3 host: height-limited, bars left and right.
        var fit = ViewportLayout.Fit(2000, 600, 1600, 900);

        Assert.Equal(new Rectangle(466, 0, 1067, 600), fit);
    }

    [Fact]
    public void BarsAreSymmetricAndInsideTheHost()
    {
        var fit = ViewportLayout.Fit(1023, 767, 1280, 720);

        Assert.InRange(fit.Left, 0, 1023 - fit.Width);
        Assert.InRange(fit.Top, 0, 767 - fit.Height);
        Assert.Equal(1023 - fit.Right, fit.Left);
        Assert.Equal(767 - fit.Bottom, fit.Top);
        Assert.True(fit.Width <= 1023);
        Assert.True(fit.Height <= 767);
    }

    [Fact]
    public void NonPositiveTargetFallsBackToTheFullHost()
    {
        Assert.Equal(new Rectangle(0, 0, 800, 600), ViewportLayout.Fit(800, 600, 0, 720));
        Assert.Equal(new Rectangle(0, 0, 800, 600), ViewportLayout.Fit(800, 600, 1280, -5));
    }

    [Fact]
    public void DegenerateHostsNeverThrow()
    {
        Assert.Equal(new Rectangle(0, 0, 0, 0), ViewportLayout.Fit(0, 0, 1280, 720));
        Assert.Equal(new Rectangle(0, 0, 0, 600), ViewportLayout.Fit(0, 600, 1280, 720));
    }

    [Fact]
    public void TargetResolutionComesFromTheManifestRenderingSettings()
    {
        var manifest = new ProjectManifest();
        var (width, height) = ViewportLayout.GetTargetResolution(manifest);

        Assert.Equal(1280, width);
        Assert.Equal(720, height);

        manifest.Rendering.TargetWidth = 640;
        manifest.Rendering.TargetHeight = 480;
        var (customWidth, customHeight) = ViewportLayout.GetTargetResolution(manifest);

        Assert.Equal((640, 480), (customWidth, customHeight));
    }
}
