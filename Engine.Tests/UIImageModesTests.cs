using Engine.Core.ECS.Components.UI;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System.Linq;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// UIImageComponent visual modes: headless math/state coverage for the pure
/// fill/tile helpers, the reuse of the existing nine-slice decomposition, and
/// default/serialization invariance for the new properties.
/// </summary>
public class UIImageModesTests
{
    [Fact]
    public void DefaultsAreLegacySimpleAndRoundTripSerialization()
    {
        var defaults = new UIImageComponent();
        Assert.Equal(UIImageMode.Simple, defaults.ImageMode);
        Assert.Equal(1f, defaults.FillAmount);
        Assert.Equal(UIFillDirection.LeftToRight, defaults.FillDirection);

        var source = new UIImageComponent
        {
            ImageMode = UIImageMode.Filled,
            FillAmount = 0.35f,
            FillDirection = UIFillDirection.BottomToTop
        };
        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new UIImageComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal(UIImageMode.Filled, restored.ImageMode);
        Assert.Equal(0.35f, restored.FillAmount, 4);
        Assert.Equal(UIFillDirection.BottomToTop, restored.FillDirection);
    }

    [Fact]
    public void FillAmountClampsToUnitRange()
    {
        var image = new UIImageComponent();
        image.FillAmount = 2f;
        Assert.Equal(1f, image.FillAmount);
        image.FillAmount = -1f;
        Assert.Equal(0f, image.FillAmount);
        image.FillAmount = float.NaN;
        Assert.Equal(0f, image.FillAmount);
    }

    [Fact]
    public void FillSourceRectCropsEachDirection()
    {
        var source = new Rectangle(10, 20, 64, 40);

        Assert.Equal(new Rectangle(10, 20, 16, 40),
            UIImageMath.ComputeFillSourceRect(source, 0.25f, UIFillDirection.LeftToRight));
        Assert.Equal(new Rectangle(58, 20, 16, 40),
            UIImageMath.ComputeFillSourceRect(source, 0.25f, UIFillDirection.RightToLeft));
        Assert.Equal(new Rectangle(10, 20, 64, 20),
            UIImageMath.ComputeFillSourceRect(source, 0.5f, UIFillDirection.TopToBottom));
        Assert.Equal(new Rectangle(10, 40, 64, 20),
            UIImageMath.ComputeFillSourceRect(source, 0.5f, UIFillDirection.BottomToTop));
    }

    [Fact]
    public void FillSourceRectHandlesEmptyFullAndOutOfRangeAmounts()
    {
        var source = new Rectangle(10, 20, 64, 40);

        Assert.Equal(Rectangle.Empty, UIImageMath.ComputeFillSourceRect(source, 0f, UIFillDirection.LeftToRight));
        Assert.Equal(Rectangle.Empty, UIImageMath.ComputeFillSourceRect(source, -0.5f, UIFillDirection.LeftToRight));
        Assert.Equal(source, UIImageMath.ComputeFillSourceRect(source, 1f, UIFillDirection.LeftToRight));
        Assert.Equal(source, UIImageMath.ComputeFillSourceRect(source, 2f, UIFillDirection.LeftToRight));
        Assert.Equal(Rectangle.Empty, UIImageMath.ComputeFillSourceRect(new Rectangle(0, 0, 0, 10), 0.5f, UIFillDirection.LeftToRight));
    }

    [Fact]
    public void TiledPiecesCoverDestinationAtNativeTileSize()
    {
        var source = new Rectangle(8, 4, 16, 16);
        var destination = new Rectangle(0, 0, 40, 24);

        var pieces = UIImageMath.BuildTilePieces(source, destination);

        Assert.Equal(6, pieces.Count); // ceil(40/16)=3 columns x ceil(24/16)=2 rows
        Assert.Contains(pieces, p =>
            p.Source == new Rectangle(8, 4, 16, 16) && p.Destination == new Rectangle(0, 0, 16, 16));
        Assert.Contains(pieces, p =>
            p.Source == new Rectangle(8, 4, 8, 16) && p.Destination == new Rectangle(32, 0, 8, 16));
        Assert.Contains(pieces, p =>
            p.Source == new Rectangle(8, 4, 16, 8) && p.Destination == new Rectangle(0, 16, 16, 8));
        Assert.Contains(pieces, p =>
            p.Source == new Rectangle(8, 4, 8, 8) && p.Destination == new Rectangle(32, 16, 8, 8));

        long destArea = pieces.Sum(p => (long)p.Destination.Width * p.Destination.Height);
        Assert.Equal((long)destination.Width * destination.Height, destArea);
        Assert.All(pieces, p => Assert.Equal(p.Destination.Width, p.Source.Width));
        Assert.All(pieces, p => Assert.Equal(p.Destination.Height, p.Source.Height));
    }

    [Fact]
    public void TiledPiecesClipAndCropSourceProportionally()
    {
        var source = new Rectangle(8, 4, 16, 16);
        var destination = new Rectangle(0, 0, 40, 24);
        var clip = new Rectangle(10, 8, 12, 10); // intersects columns 0-1, rows 0-1

        var pieces = UIImageMath.BuildTilePieces(source, destination, clip);

        Assert.Equal(4, pieces.Count);
        Assert.All(pieces, p => Assert.True(
            p.Destination.Left >= clip.Left && p.Destination.Right <= clip.Right &&
            p.Destination.Top >= clip.Top && p.Destination.Bottom <= clip.Bottom));

        // Left edge of the top-left tile is cropped at x=10 (2px into the tile).
        Assert.Contains(pieces, p =>
            p.Source == new Rectangle(18, 12, 6, 8) && p.Destination == new Rectangle(10, 8, 6, 8));
        // Bottom-right visible corner combines both axis crops.
        Assert.Contains(pieces, p =>
            p.Source == new Rectangle(8, 4, 6, 2) && p.Destination == new Rectangle(16, 16, 6, 2));

        long destArea = pieces.Sum(p => (long)p.Destination.Width * p.Destination.Height);
        Assert.Equal((long)clip.Width * clip.Height, destArea);
    }

    [Fact]
    public void TiledAndClippedOutOfRangeProduceNoPieces()
    {
        var source = new Rectangle(0, 0, 16, 16);
        Assert.Empty(UIImageMath.BuildTilePieces(source, new Rectangle(0, 0, 0, 10)));
        Assert.Empty(UIImageMath.BuildTilePieces(source, new Rectangle(0, 0, 32, 32), new Rectangle(100, 100, 10, 10)));
        Assert.Empty(UIImageMath.BuildTilePieces(new Rectangle(0, 0, 0, 0), new Rectangle(0, 0, 32, 32)));
    }

    [Fact]
    public void SlicedModeReusesExistingNineSliceDecomposition()
    {
        // Sliced mode draws through NineSliceRenderer using the element's
        // SpriteComponent insets; zero insets degrade to the single stretched
        // piece (the legacy simple draw).
        var source = new Rectangle(0, 0, 64, 64);
        var destination = new Rectangle(0, 0, 200, 100);
        Assert.Single(NineSliceRenderer.BuildPieces(source, destination, 0, 0, 0, 0));
        Assert.Equal(9, NineSliceRenderer.BuildPieces(source, destination, 16, 16, 16, 16).Count);
    }
}
