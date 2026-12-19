using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

// doc 35 sec. 3.2 — nine-slice: the piece decomposition that the canvas render
// path feeds to NineSliceRenderer.Draw. Corners must keep native pixel size,
// edges stretch along one axis, the center stretches both.
public class UINineSliceTests
{
    private static readonly Rectangle Source = new Rectangle(0, 0, 64, 64);
    private static readonly Rectangle Destination = new Rectangle(0, 0, 200, 100);

    [Fact]
    public void AllZeroInsetsDegradeToSingleStretchedPiece()
    {
        var pieces = NineSliceRenderer.BuildPieces(Source, Destination, 0, 0, 0, 0);

        var piece = Assert.Single(pieces);
        Assert.Equal(Source, piece.Source);
        Assert.Equal(Destination, piece.Destination);
    }

    [Fact]
    public void UniformInsetsProduceNinePiecesWithNativeCorners()
    {
        var pieces = NineSliceRenderer.BuildPieces(Source, Destination, 16, 16, 16, 16);

        Assert.Equal(9, pieces.Count);

        // Corners are drawn 1:1: 16x16 source -> 16x16 destination at the
        // destination rect's corners.
        Assert.Contains(pieces, p => p.Source == new Rectangle(0, 0, 16, 16) && p.Destination == new Rectangle(0, 0, 16, 16));
        Assert.Contains(pieces, p => p.Source == new Rectangle(48, 0, 16, 16) && p.Destination == new Rectangle(184, 0, 16, 16));
        Assert.Contains(pieces, p => p.Source == new Rectangle(0, 48, 16, 16) && p.Destination == new Rectangle(0, 84, 16, 16));
        Assert.Contains(pieces, p => p.Source == new Rectangle(48, 48, 16, 16) && p.Destination == new Rectangle(184, 84, 16, 16));

        // Top edge: native height (16), stretched width (200 - 32 = 168).
        Assert.Contains(pieces, p => p.Source == new Rectangle(16, 0, 32, 16) && p.Destination == new Rectangle(16, 0, 168, 16));
        // Bottom edge.
        Assert.Contains(pieces, p => p.Source == new Rectangle(16, 48, 32, 16) && p.Destination == new Rectangle(16, 84, 168, 16));
        // Left edge: native width (16), stretched height (100 - 32 = 68).
        Assert.Contains(pieces, p => p.Source == new Rectangle(0, 16, 16, 32) && p.Destination == new Rectangle(0, 16, 16, 68));
        // Right edge.
        Assert.Contains(pieces, p => p.Source == new Rectangle(48, 16, 16, 32) && p.Destination == new Rectangle(184, 16, 16, 68));
        // Center: stretched both ways.
        Assert.Contains(pieces, p => p.Source == new Rectangle(16, 16, 32, 32) && p.Destination == new Rectangle(16, 16, 168, 68));
    }

    [Fact]
    public void PiecesTileTheDestinationExactly()
    {
        var pieces = NineSliceRenderer.BuildPieces(Source, Destination, 16, 16, 16, 16);

        long sourceArea = 0;
        long destArea = 0;
        foreach(var piece in pieces)
        {
            sourceArea += (long)piece.Source.Width * piece.Source.Height;
            destArea += (long)piece.Destination.Width * piece.Destination.Height;
        }

        Assert.Equal((long)Source.Width * Source.Height, sourceArea);
        Assert.Equal((long)Destination.Width * Destination.Height, destArea);
    }

    [Fact]
    public void OversizedInsetsClampToHalfSource()
    {
        // 20x20 source with 100px insets: clamped to 10px corners, which
        // consumes the whole source (no middle strip remains, so the 4
        // corners are all that is drawn).
        var pieces = NineSliceRenderer.BuildPieces(new Rectangle(0, 0, 20, 20), new Rectangle(0, 0, 300, 300), 100, 100, 100, 100);

        Assert.Equal(4, pieces.Count);
        Assert.Contains(pieces, p => p.Source == new Rectangle(0, 0, 10, 10) && p.Destination == new Rectangle(0, 0, 10, 10));
        Assert.Contains(pieces, p => p.Source == new Rectangle(10, 0, 10, 10) && p.Destination == new Rectangle(290, 0, 10, 10));
    }

    [Fact]
    public void DestinationSmallerThanInsetsClampsDestinationCorners()
    {
        // Destination 10x10 with 16px insets: destination corners clamp to 5px,
        // consuming the whole destination (4 corner pieces only).
        var pieces = NineSliceRenderer.BuildPieces(Source, new Rectangle(0, 0, 10, 10), 16, 16, 16, 16);

        Assert.Equal(4, pieces.Count);
        Assert.Contains(pieces, p => p.Source == new Rectangle(0, 0, 16, 16) && p.Destination == new Rectangle(0, 0, 5, 5));
        Assert.Contains(pieces, p => p.Source == new Rectangle(48, 0, 16, 16) && p.Destination == new Rectangle(5, 0, 5, 5));
    }

    [Fact]
    public void ZeroTopBottomMeansOnlySideBorders()
    {
        // Borders on left/right only: 4 corners with zero height drop out,
        // leaving left edge, right edge, and center.
        var pieces = NineSliceRenderer.BuildPieces(Source, Destination, 16, 0, 16, 0);

        Assert.Equal(3, pieces.Count);
        Assert.Contains(pieces, p => p.Source == new Rectangle(0, 0, 16, 64) && p.Destination == new Rectangle(0, 0, 16, 100));
        Assert.Contains(pieces, p => p.Source == new Rectangle(48, 0, 16, 64) && p.Destination == new Rectangle(184, 0, 16, 100));
        Assert.Contains(pieces, p => p.Source == new Rectangle(16, 0, 32, 64) && p.Destination == new Rectangle(16, 0, 168, 100));
    }
}
