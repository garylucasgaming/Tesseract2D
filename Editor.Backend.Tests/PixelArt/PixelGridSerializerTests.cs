using System.Text.Json;
using Editor.Backend.PixelArt;
using T2D.PixelGrid;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class PixelGridSerializerTests : IDisposable
{
    private const string SlimeAndMossFixture = """
        format: pixelgrid.v1
        name: slime_and_moss
        cell_size: [8, 8]
        grid_size: [4, 1]
        palette:
          .: null
          k: "#181425"
          d: "#265c42"
          m: "#3e8948"
          h: "#63c74d"
          r: "#b13e53"
          p: "#ef7d57"
        tiles:
          - id: moss_top
            rows:
              - "kkkkkkkk"
              - "khhhhhhk"
              - "kmmmmhhk"
              - "kddddddk"
              - "kddddddk"
              - "kddddddk"
              - "kddddddk"
              - "kkkkkkkk"
        tilemap:
          cols: 2
          rows: 1
          cells:
            - { x: 0, y: 0, tile: moss_top, flip_x: false, flip_y: false, rot90: 0 }
            - { x: 1, y: 0, tile: moss_top, flip_x: true, flip_y: false, rot90: 0 }
        cells:
          - id: 0
            rows:
              - "........"
              - "..kkkk.."
              - ".krrrrk."
              - "krrpprrk"
              - "krrrrrrk"
              - "kddrrddk"
              - ".kkkkkk."
              - "........"
          - id: 1
            rows:
              - "........"
              - "........"
              - "..kkkk.."
              - ".krrrrk."
              - "krrpprrk"
              - "krrrrddk"
              - ".kkkkkk."
              - "........"
        animations:
          hop:
            range: [0, 1]
            fps: 4
            loop: ping_pong
        """;

    private readonly string _filePath;

    public PixelGridSerializerTests()
    {
        _filePath = Path.Combine(Path.GetTempPath(), $"t2d-pxgrid-{Guid.NewGuid():N}.pxgrid.yaml");
    }

    public void Dispose()
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
    }

    private PixelGridDocument LoadFixture()
    {
        File.WriteAllText(_filePath, SlimeAndMossFixture);
        return PixelGridSerializer.Load(_filePath);
    }

    private static string ToCanonicalJson(PixelGridDocument document)
        => JsonSerializer.Serialize(document);

    [Fact]
    public void PlanExampleLoadsCleanly()
    {
        var document = LoadFixture();

        Assert.Equal("pixelgrid.v1", document.Format);
        Assert.Equal("slime_and_moss", document.Name);
        Assert.Equal(new[] { 8, 8 }, document.CellSize);
        Assert.Equal(new[] { 4, 1 }, document.GridSize);
        Assert.Equal(7, document.Palette!.Count);
        Assert.True(document.Palette!["."].IsTransparent);
        Assert.Equal("#181425", document.Palette["k"].Hex);
        Assert.Single(document.Tiles!);
        Assert.Equal("moss_top", document.Tiles![0].Id);
        Assert.Null(document.Tiles[0].Size);
        Assert.Equal(8, document.Tiles[0].Rows.Count);
        Assert.Equal(2, document.Tilemap!.Cols);
        Assert.Equal(2, document.Tilemap.Cells.Count);
        Assert.True(document.Tilemap.Cells[1].FlipX);
        Assert.Equal(0, document.Tilemap.Cells[1].Rot90);
        Assert.Equal(2, document.Cells!.Count);
        Assert.Equal(0, document.Cells[0].Id);
        Assert.Equal("..kkkk..", document.Cells[0].Rows[1]);
        Assert.Single(document.Animations!);
        var hop = document.Animations!["hop"];
        Assert.Equal(new[] { 0, 1 }, hop.Range);
        Assert.Equal(4, hop.Fps);
        Assert.Equal("ping_pong", hop.Loop);

        Assert.Empty(PixelGridValidator.Validate(document));
    }

    [Fact]
    public void RoundTripPreservesTheWholeModel()
    {
        var first = LoadFixture();
        PixelGridSerializer.Save(first, _filePath);
        var second = PixelGridSerializer.Load(_filePath);

        Assert.Equal(ToCanonicalJson(first), ToCanonicalJson(second));

        // And the reloaded model still validates cleanly.
        Assert.Empty(PixelGridValidator.Validate(second));
    }

    [Fact]
    public void SavedYamlUsesSnakeCaseKeysAndExplicitTransparentNulls()
    {
        var document = LoadFixture();
        PixelGridSerializer.Save(document, _filePath);

        var yaml = File.ReadAllText(_filePath);
        Assert.Contains("format: pixelgrid.v1", yaml);
        Assert.Contains("cell_size:", yaml);
        Assert.Contains("grid_size:", yaml);
        Assert.Contains(".: null", yaml);
        Assert.Contains("k: \"#181425\"", yaml);
        Assert.Contains("flip_x: false", yaml);
        Assert.Contains("rot90: 0", yaml);
        Assert.Contains("loop: ping_pong", yaml);
        // No line noise: absent animation timing fields are omitted entirely.
        Assert.DoesNotContain("frames:", yaml);
        Assert.DoesNotContain("frame_ms:", yaml);
    }

    [Fact]
    public void SavingADocumentWithoutOptionalsOmitsTheirKeys()
    {
        var document = LoadFixture();
        document.Tiles = null;
        document.Tilemap = null;
        document.GridSize = null;
        PixelGridSerializer.Save(document, _filePath);
        var yaml = File.ReadAllText(_filePath);

        Assert.DoesNotContain("tiles:", yaml);
        Assert.DoesNotContain("tilemap:", yaml);
        Assert.DoesNotContain("grid_size:", yaml);
    }

    [Fact]
    public void IntegerTileIdsRoundTripAsTheSameToken()
    {
        File.WriteAllText(_filePath, """
            format: pixelgrid.v1
            name: numeric_ids
            cell_size: [2, 2]
            palette:
              ".": null
              k: "#000000"
            tiles:
              - id: 0
                rows: ["kk", "kk"]
              - id: 7
                rows: ["kk", "kk"]
            tilemap:
              cols: 1
              rows: 1
              cells:
                - { x: 0, y: 0, tile: 7, flip_x: false, flip_y: false, rot90: 0 }
            """);

        var document = PixelGridSerializer.Load(_filePath);
        Assert.Equal("0", document.Tiles![0].Id);
        Assert.Equal("7", document.Tiles![1].Id);
        Assert.Equal("7", document.Tilemap!.Cells[0].Tile);

        PixelGridSerializer.Save(document, _filePath);
        var reloaded = PixelGridSerializer.Load(_filePath);
        Assert.Equal(ToCanonicalJson(document), ToCanonicalJson(reloaded));
        Assert.Empty(PixelGridValidator.Validate(reloaded));
    }

    [Fact]
    public void PaletteAndAnimationOrderIsPreserved()
    {
        var document = LoadFixture();
        document.Palette!.Clear();
        document.Palette["z"] = default; // transparent
        document.Palette["a"] = new PixelPaletteColor { Hex = "#000001" };
        document.Animations!.Clear();
        document.Animations["zeta"] = new PixelAnimationDto { Range = new[] { 0, 0 }, Fps = 1, Loop = "loop" };
        document.Animations["alpha"] = new PixelAnimationDto { Frames = new List<int> { 0 }, FrameMs = 300, Loop = "once" };

        PixelGridSerializer.Save(document, _filePath);
        var reloaded = PixelGridSerializer.Load(_filePath);

        Assert.Equal(new[] { "z", "a" }, reloaded.Palette!.Keys.ToArray());
        Assert.Equal(new[] { "zeta", "alpha" }, reloaded.Animations!.Keys.ToArray());
    }

    [Fact]
    public void StrictLoadThrowsOnInvalidDocumentsAndNonStrictReturnsErrors()
    {
        File.WriteAllText(_filePath, """
            format: pixelgrid.v1
            name: broken
            cell_size: [4, 2]
            palette:
              ".": null
              k: "#000000"
            cells:
              - id: 0
                rows: ["kkkk", "kkxk"]
            """);

        var strict = Assert.Throws<PixelGridValidationException>(() => PixelGridSerializer.LoadDocument(_filePath, strict: true));
        Assert.NotEmpty(strict.Errors);

        var (document, errors) = PixelGridSerializer.LoadDocument(_filePath, strict: false);
        Assert.Equal("broken", document.Name);
        Assert.Equal(strict.Errors.Count, errors.Count);
        Assert.Contains(errors, error => error.RowIndex == 1 && error.ColIndex == 2);
    }

    [Fact]
    public void MissingFileThrows()
    {
        Assert.Throws<FileNotFoundException>(() => PixelGridSerializer.Load(_filePath));
    }
}
