using Editor.Backend.PixelArt;
using T2D.PixelGrid;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class PixelGridRendererTests
{
    private static PixelGridDocument TwoCellDocument() => new()
    {
        Format = "pixelgrid.v1",
        Name = "render",
        CellSize = new[] { 2, 2 },
        Palette = new Dictionary<string, PixelPaletteColor>
        {
            ["."] = default,                       // transparent
            ["r"] = new() { Hex = "#FF0000" },     // red
            ["b"] = new() { Hex = "#102030" },     // dark blue
        },
        Cells = new List<PixelCellDto>
        {
            new() { Id = 0, Rows = new List<string> { "r.", "bb" } },
            new() { Id = 1, Rows = new List<string> { ".r", "bb" } },
        },
    };

    [Fact]
    public void PaletteLookupProducesRgbaWithAlphaZeroForTransparent()
    {
        var rgba = PixelGridRenderer.RenderRgba(
            new[] { "r.", "br" }, 2, 2,
            new Dictionary<string, PixelPaletteColor> { ["r"] = new() { Hex = "#FF0000" }, ["b"] = new() { Hex = "#102030" } });

        Assert.Equal(16, rgba.Length);
        // Red pixel.
        Assert.Equal((byte)0xFF, rgba[0]);
        Assert.Equal((byte)0x00, rgba[1]);
        Assert.Equal((byte)0x00, rgba[2]);
        Assert.Equal((byte)0xFF, rgba[3]);
        // Transparent token.
        Assert.Equal(0, rgba[4]);
        Assert.Equal(0, rgba[5]);
        Assert.Equal(0, rgba[6]);
        Assert.Equal(0, rgba[7]);
        // Dark blue pixel.
        Assert.Equal((byte)0x10, rgba[8]);
        Assert.Equal((byte)0x20, rgba[9]);
        Assert.Equal((byte)0x30, rgba[10]);
        Assert.Equal((byte)0xFF, rgba[11]);
    }

    [Fact]
    public void TransformFlipsAndRotatesTokens()
    {
        var rows = new[] { "ab", "cd" };

        var flipped = PixelGridRenderer.Transform(rows, 2, 2, flipX: true, flipY: false, rot90: 0);
        Assert.Equal(new[] { "ba", "dc" }, flipped);

        var flippedY = PixelGridRenderer.Transform(rows, 2, 2, flipX: false, flipY: true, rot90: 0);
        Assert.Equal(new[] { "cd", "ab" }, flippedY);

        // One clockwise turn: rows become columns, reading order rotates.
        var rotated = PixelGridRenderer.Transform(rows, 2, 2, flipX: false, flipY: false, rot90: 1);
        Assert.Equal(new[] { "ca", "db" }, rotated);

        var half = PixelGridRenderer.Transform(rows, 2, 2, flipX: false, flipY: false, rot90: 2);
        Assert.Equal(new[] { "dc", "ba" }, half);

        var three = PixelGridRenderer.Transform(rows, 2, 2, flipX: false, flipY: false, rot90: 3);
        Assert.Equal(new[] { "bd", "ac" }, three);
    }

    [Fact]
    public void RenderCellReturnsTheCellPixels()
    {
        var document = TwoCellDocument();

        var (width, height, rgba) = PixelGridRenderer.RenderCell(document, 0);

        Assert.Equal(2, width);
        Assert.Equal(2, height);
        Assert.Equal(0xFF, rgba[0]); // red
        Assert.Equal(0, rgba[3 + 3]); // "." transparent (pixel 1)
        Assert.Equal(0x10, rgba[8]); // blue bottom row
    }

    [Fact]
    public void RenderTilemapComposesTilesWithTransforms()
    {
        var document = new PixelGridDocument
        {
            Name = "tiles",
            CellSize = new[] { 2, 2 },
            Palette = new Dictionary<string, PixelPaletteColor>
            {
                ["."] = default,
                ["a"] = new() { Hex = "#010203" },
                ["b"] = new() { Hex = "#040506" },
            },
            Tiles = new List<PixelTileDto>
            {
                new() { Id = "t", Rows = new List<string> { "ab", ".." } },
            },
            Tilemap = new PixelTilemapDto
            {
                Cols = 2,
                Rows = 1,
                Cells = new List<PixelTilePlacementDto>
                {
                    new() { X = 0, Y = 0, Tile = "t", FlipX = false, FlipY = false, Rot90 = 0 },
                    new() { X = 1, Y = 0, Tile = "t", FlipX = true, FlipY = false, Rot90 = 0 },
                },
            },
        };

        var (width, height, rgba) = PixelGridRenderer.RenderTilemap(document);

        Assert.Equal(4, width);
        Assert.Equal(2, height);
        // Tile 0 at x=0: 'a' (0x01) top-left, 'b' (0x04) top-right.
        Assert.Equal((byte)0x01, rgba[0]);
        Assert.Equal((byte)0x04, rgba[4]);
        // Tile 1 at x=2 (pixel 2, row 0 → RGBA offset 8): flipped → 'b' left, 'a' right.
        Assert.Equal((byte)0x04, rgba[8]);
        Assert.Equal((byte)0x01, rgba[12]);
        // Bottom rows stay transparent.
        Assert.Equal(0, rgba[20]);
    }

    [Fact]
    public void RenderSheetPacksCellsInAllStripModes()
    {
        var document = TwoCellDocument();

        var horizontal = PixelGridRenderer.RenderSheet(document, PixelSheetStrip.Horizontal, null);
        Assert.Equal(4, horizontal.Width);
        Assert.Equal(2, horizontal.Height);
        // Second cell sits to the right: its red pixel is at local (1,0) → canvas (3,0) → RGBA offset 12.
        Assert.Equal(0xFF, horizontal.Rgba[12]);

        var vertical = PixelGridRenderer.RenderSheet(document, PixelSheetStrip.Vertical, null);
        Assert.Equal(2, vertical.Width);
        Assert.Equal(4, vertical.Height);
        // Second cell sits below the first: its red pixel appears at (1,2) → RGBA offset 20.
        Assert.Equal(0xFF, vertical.Rgba[20]);

        var grid = PixelGridRenderer.RenderSheet(document, PixelSheetStrip.Grid, gridColumns: 1);
        Assert.Equal(2, grid.Width);
        Assert.Equal(4, grid.Height);

        var wideGrid = PixelGridRenderer.RenderSheet(document, PixelSheetStrip.Grid, gridColumns: 2);
        Assert.Equal(4, wideGrid.Width);
        Assert.Equal(2, wideGrid.Height);
    }

    [Fact]
    public void AnimationExpanderHandlesRangeAndFrames()
    {
        Assert.Equal(new List<int> { 0, 1, 2, 3 }, PixelGridRenderer.ExpandAnimation(new PixelAnimationDto { Range = new[] { 0, 3 } }));
        Assert.Equal(new List<int> { 5, 2 }, PixelGridRenderer.ExpandAnimation(new PixelAnimationDto { Frames = new List<int> { 5, 2 } }));
        Assert.Empty(PixelGridRenderer.ExpandAnimation(new PixelAnimationDto()));
    }

    [Fact]
    public void HexParsingRejectsMalformedColors()
    {
        Assert.Throws<FormatException>(() => PixelGridRenderer.ParseHex("#FFF"));
    }
}
