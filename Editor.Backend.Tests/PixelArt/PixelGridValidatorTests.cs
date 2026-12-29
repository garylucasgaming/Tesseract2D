using Editor.Backend.PixelArt;
using T2D.PixelGrid;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class PixelGridValidatorTests
{
    private static PixelGridDocument ValidDocument() => new()
    {
        Format = "pixelgrid.v1",
        Name = "valid",
        CellSize = new[] { 4, 3 },
        GridSize = new[] { 2, 1 },
        Palette = new Dictionary<string, PixelPaletteColor>
        {
            ["."] = default,
            ["k"] = new() { Hex = "#181425" },
            ["h"] = new() { Hex = "#63c74d" },
        },
        Cells = new List<PixelCellDto>
        {
            new() { Id = 0, Rows = new List<string> { "kkkk", "k..k", "kkkk" } },
            new() { Id = 1, Rows = new List<string> { "....", ".hh.", "...." } },
        },
        Animations = new Dictionary<string, PixelAnimationDto>
        {
            ["hop"] = new() { Range = new[] { 0, 1 }, Fps = 4, Loop = "ping_pong" },
        },
    };

    private static PixelGridError Run(PixelGridDocument document)
    {
        var errors = PixelGridValidator.Validate(document);
        return Assert.Single(errors);
    }

    [Fact]
    public void ValidDocumentPasses()
    {
        Assert.Empty(PixelGridValidator.Validate(ValidDocument()));
    }

    [Fact]
    public void WrongRowWidthIsReportedWithRowAndColumnContext()
    {
        var document = ValidDocument();
        document.Cells![0].Rows[0] = "kkk";

        var error = Run(document);

        Assert.Equal("cells[0].rows[0]", error.Path);
        Assert.Equal(0, error.CellId);
        Assert.Equal(0, error.RowIndex);
        Assert.Contains("4 characters", error.Message);
    }

    [Fact]
    public void WrongRowCountIsReported()
    {
        var document = ValidDocument();
        document.Cells![1].Rows.RemoveAt(2);

        var error = Run(document);

        Assert.Equal("cells[1].rows", error.Path);
        Assert.Equal(1, error.CellId);
        Assert.Contains("expected 3 rows", error.Message);
    }

    [Fact]
    public void UnknownPaletteTokenIsReportedWithColumn()
    {
        var document = ValidDocument();
        document.Cells![0].Rows[1] = "kxXk";

        var errors = PixelGridValidator.Validate(document);

        Assert.All(errors, error => Assert.Equal("cells[0].rows[1]", error.Path));
        Assert.Equal(new int?[] { 1, 2 }, errors.Select(error => error.ColIndex).ToArray());
        Assert.All(errors, error => Assert.Contains("unknown palette token", error.Message));
    }

    [Fact]
    public void UnknownTokenInTileIsReportedAgainstTheTile()
    {
        var document = ValidDocument();
        document.Tiles = new List<PixelTileDto>
        {
            new() { Id = "bad", Rows = new List<string> { "kkzk", "....", "...." } },
        };

        var error = Run(document);

        Assert.Equal("tiles[0].rows[0]", error.Path);
        Assert.Equal("bad", error.TileId);
        Assert.Equal(2, error.ColIndex);
    }

    [Fact]
    public void InvalidHexIsRejected()
    {
        var document = ValidDocument();
        document.Palette!["h"] = new() { Hex = "#63c74" };

        var error = Run(document);

        Assert.StartsWith("palette.h", error.Path);
        Assert.Contains("#RRGGBB", error.Message);
    }

    [Fact]
    public void MultiCharacterPaletteTokensAreRejected()
    {
        var document = ValidDocument();
        document.Palette!["hh"] = default; // cells never use this token, so this is the only error

        var error = Run(document);

        Assert.StartsWith("palette.", error.Path);
        Assert.Contains("single printable", error.Message);
    }

    [Fact]
    public void BadRot90IsRejected()
    {
        var document = ValidDocument();
        document.Tilemap = new PixelTilemapDto
        {
            Cols = 1,
            Rows = 1,
            Cells = new List<PixelTilePlacementDto> { new() { X = 0, Y = 0, Tile = "t", Rot90 = 4 } },
        };
        document.Tiles = new List<PixelTileDto> { new() { Id = "t", Rows = new List<string> { "kkkk", "k..k", "kkkk" } } };

        var error = Run(document);

        Assert.Equal("tilemap.cells[0]", error.Path);
        Assert.Contains("rot90", error.Message);
    }

    [Fact]
    public void TilemapReferencingMissingTileIsRejected()
    {
        var document = ValidDocument();
        document.Tilemap = new PixelTilemapDto
        {
            Cols = 1,
            Rows = 1,
            Cells = new List<PixelTilePlacementDto> { new() { X = 0, Y = 0, Tile = "ghost" } },
        };

        var error = Run(document);

        Assert.Equal("tilemap.cells[0]", error.Path);
        Assert.Equal("ghost", error.TileId);
        Assert.Contains("not declared", error.Message);
    }

    [Fact]
    public void TilemapPlacementOutsideBoundsIsRejected()
    {
        var document = ValidDocument();
        document.Tilemap = new PixelTilemapDto
        {
            Cols = 1,
            Rows = 1,
            Cells = new List<PixelTilePlacementDto> { new() { X = 1, Y = 0, Tile = "t" } },
        };
        document.Tiles = new List<PixelTileDto> { new() { Id = "t", Rows = new List<string> { "kkkk", "k..k", "kkkk" } } };

        var error = Run(document);

        Assert.Contains("outside the declared", error.Message);
    }

    [Fact]
    public void AnimationReferencingMissingCellIdIsRejected()
    {
        var document = ValidDocument();
        document.Animations!["hop"] = new() { Frames = new List<int> { 0, 5 }, Fps = 4, Loop = "loop" };

        var error = Run(document);

        Assert.Equal(5, error.CellId);
        Assert.Contains("not declared in cells", error.Message);
    }

    [Fact]
    public void AnimationRangeEndBeyondCellsIsRejected()
    {
        var document = ValidDocument();
        document.Animations!["hop"] = new() { Range = new[] { 0, 3 }, Fps = 4, Loop = "loop" };

        var error = Run(document);

        Assert.Contains("outside the declared cells", error.Message);
    }

    [Fact]
    public void NegativeOrDescendingRangeIsRejected()
    {
        var descending = ValidDocument();
        descending.Animations!["hop"] = new() { Range = new[] { 1, 0 }, Fps = 4, Loop = "loop" };
        Assert.Contains("must be <= end", Run(descending).Message);

        var negative = ValidDocument();
        negative.Animations!["hop"] = new() { Range = new[] { -1, 1 }, Fps = 4, Loop = "loop" };
        Assert.Contains("must not be negative", Run(negative).Message);
    }

    [Fact]
    public void InvalidTimingOrLoopModeIsRejected()
    {
        var zeroFps = ValidDocument();
        zeroFps.Animations!["hop"] = new() { Range = new[] { 0, 1 }, Fps = 0, Loop = "loop" };
        Assert.Contains("greater than zero", Run(zeroFps).Message);

        var missingTiming = ValidDocument();
        missingTiming.Animations!["hop"] = new() { Range = new[] { 0, 1 }, Loop = "loop" };
        Assert.Contains("exactly one of fps", Run(missingTiming).Message);

        var badLoop = ValidDocument();
        badLoop.Animations!["hop"] = new() { Range = new[] { 0, 1 }, Fps = 4, Loop = "bounce" };
        Assert.Contains("loop", Run(badLoop).Message);
    }

    [Fact]
    public void AnimationMustDeclareExactlyOneOfRangeAndFrames()
    {
        var both = ValidDocument();
        both.Animations!["hop"] = new()
        {
            Range = new[] { 0, 1 },
            Frames = new List<int> { 0 },
            Fps = 4,
            Loop = "loop",
        };
        Assert.Contains("exactly one of range", Run(both).Message);

        var neither = ValidDocument();
        neither.Animations!["hop"] = new() { Fps = 4, Loop = "loop" };
        Assert.Contains("exactly one of range", Run(neither).Message);
    }

    [Fact]
    public void DuplicateCellIdsAreRejected()
    {
        var document = ValidDocument();
        document.Cells![1].Id = 0;
        document.Animations = null; // focus on the cells error

        var error = Run(document);

        Assert.Contains("more than once", error.Message);
        Assert.Equal(0, error.CellId);
    }

    [Fact]
    public void GapsInCellIdsAreRejected()
    {
        var document = ValidDocument();
        document.Animations = null;
        document.Cells!.RemoveAt(0);

        var error = Run(document);

        Assert.Contains("contiguous", error.Message);
    }

    [Fact]
    public void DuplicateTileIdsAreRejected()
    {
        var document = ValidDocument();
        document.Tiles = new List<PixelTileDto>
        {
            new() { Id = "same", Rows = new List<string> { "kkkk", "k..k", "kkkk" } },
            new() { Id = "same", Rows = new List<string> { "kkkk", "k..k", "kkkk" } },
        };

        var error = Run(document);

        Assert.Equal("tiles[1].id", error.Path);
        Assert.Contains("more than once", error.Message);
    }

    [Fact]
    public void WrongFormatIsRejected()
    {
        var document = ValidDocument();
        document.Format = "pixelgrid.v2";

        var error = Run(document);

        Assert.Equal("format", error.Path);
    }

    [Fact]
    public void RangeAndFramesDefinitionsExpandToTheSameFrames()
    {
        var fromRange = PixelGridRenderer.ExpandAnimation(new PixelAnimationDto { Range = new[] { 2, 4 } });
        var fromFrames = PixelGridRenderer.ExpandAnimation(new PixelAnimationDto { Frames = new List<int> { 2, 3, 4 } });

        Assert.Equal(fromFrames, fromRange);
    }
}
