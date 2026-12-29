using System.Text.Json;
using T2D.PixelGrid;
using Xunit;

namespace T2D.Cli.Tests;

/// <summary>
/// Offline <c>t2d pixelart ...</c> command tests: the verbs read
/// <c>pixelgrid.v1</c> files directly from disk (no editor, no pipe), so these
/// tests run against tiny temp-dir fixtures and assert on the JSON printed to
/// stdout plus the ExitCodes contract.
/// </summary>
public sealed class PixelArtOfflineTests
{
    private const string PngMagic = "\x89PNG\r\n\x1a\n";

    // Valid 4×4 document: two cells, one tile, a 1×1 tilemap, one animation.
    private const string ValidYaml = """
        format: pixelgrid.v1
        name: test_gem
        cell_size: [4, 4]
        grid_size: [2, 1]
        palette:
          g: "#339933"
          ".": null
        cells:
          - id: 0
            rows:
              - "gggg"
              - "g..g"
              - "g..g"
              - "gggg"
          - id: 1
            rows:
              - "...."
              - "..g."
              - ".g.."
              - "gggg"
        tiles:
          - id: moss_top
            rows:
              - "gggg"
              - "g..g"
              - "g..g"
              - "gggg"
        tilemap:
          cols: 1
          rows: 1
          cells:
            - x: 0
              y: 0
              tile: moss_top
        animations:
          sway:
            range: [0, 1]
            fps: 8
            loop: loop
        """;

    [Fact]
    public void Validate_ValidDocument_PrintsOkSummary()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["validate", file]));

        Assert.Equal(ExitCodes.Success, code);
        var json = Parse(stdout);
        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal("test_gem", json.GetProperty("name").GetString());
        Assert.Equal(4, json.GetProperty("cellSize")[0].GetInt32());
        Assert.Equal(4, json.GetProperty("cellSize")[1].GetInt32());
        Assert.Equal(2, json.GetProperty("cells").GetInt32());
        Assert.Equal(1, json.GetProperty("tiles").GetInt32());
        Assert.Equal(1, json.GetProperty("tilemapPlacements").GetInt32());
        Assert.Equal(1, json.GetProperty("animations").GetInt32());
    }

    [Fact]
    public void Validate_InvalidDocument_PrintsErrorsAndFails()
    {
        using var folder = new TempFolder();
        var file = folder.Write("bad.pxgrid.yaml", ValidYaml.Replace("g..g", "g...g"));

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["validate", file]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        var json = Parse(stdout);
        Assert.False(json.GetProperty("ok").GetBoolean());
        var errors = json.GetProperty("errors");
        Assert.True(errors.GetArrayLength() > 0);
        Assert.Contains("characters", errors[0].GetProperty("message").GetString());
    }

    [Fact]
    public void Validate_UnknownToken_PrintsTokenError()
    {
        using var folder = new TempFolder();
        // YAML palette keys are case-sensitive: renaming g → G makes every
        // 'g' in the rows an unknown token.
        var file = folder.Write("bad.pxgrid.yaml", ValidYaml.Replace("g: \"#339933\"", "G: \"#339933\""));

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["validate", file]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        var errors = Parse(stdout).GetProperty("errors");
        Assert.Contains("unknown palette token 'g'", errors[0].GetProperty("message").GetString());
        Assert.Equal(0, errors[0].GetProperty("rowIndex").GetInt32());
        Assert.Equal(0, errors[0].GetProperty("colIndex").GetInt32());
    }

    [Fact]
    public void Validate_MissingFile_Fails()
    {
        var (code, stdout) = Capture(() => PixelArtCommands.Run(["validate", Path.Combine(Path.GetTempPath(), "t2d-missing-" + Guid.NewGuid().ToString("N") + ".pxgrid.yaml")]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        Assert.False(Parse(stdout).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Info_PrintsStructuralSummary()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["info", file]));

        Assert.Equal(ExitCodes.Success, code);
        var json = Parse(stdout);
        Assert.True(json.GetProperty("ok").GetBoolean());

        var palette = json.GetProperty("palette");
        Assert.Equal(2, palette.GetArrayLength());
        Assert.Equal("g", palette[0].GetProperty("token").GetString());
        Assert.Equal("#339933", palette[0].GetProperty("hex").GetString());
        Assert.False(palette[0].GetProperty("transparent").GetBoolean());
        Assert.Equal(".", palette[1].GetProperty("token").GetString());
        Assert.True(palette[1].GetProperty("transparent").GetBoolean());
        Assert.True(palette[1].GetProperty("hex").ValueKind is JsonValueKind.Null);

        Assert.Equal(0, json.GetProperty("cells")[0].GetProperty("id").GetInt32());
        Assert.Equal(1, json.GetProperty("cells")[1].GetProperty("id").GetInt32());

        var tile = json.GetProperty("tiles")[0];
        Assert.Equal("moss_top", tile.GetProperty("id").GetString());
        Assert.Equal(4, tile.GetProperty("size")[0].GetInt32());
        Assert.Equal(4, tile.GetProperty("size")[1].GetInt32());

        var tilemap = json.GetProperty("tilemap");
        Assert.Equal(1, tilemap.GetProperty("cols").GetInt32());
        Assert.Equal(1, tilemap.GetProperty("rows").GetInt32());
        Assert.Equal(1, tilemap.GetProperty("placements").GetInt32());

        var animation = json.GetProperty("animations")[0];
        Assert.Equal("sway", animation.GetProperty("name").GetString());
        Assert.Equal(0, animation.GetProperty("range")[0].GetInt32());
        Assert.Equal(1, animation.GetProperty("range")[1].GetInt32());
        Assert.Equal(8, animation.GetProperty("fps").GetDouble());
        Assert.Equal("loop", animation.GetProperty("loop").GetString());
        Assert.Equal(2, animation.GetProperty("frameCount").GetInt32());
    }

    [Fact]
    public void Export_Cell_WritesRealPng()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var png = Path.Combine(folder.Path, "cell0.png");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["export", file, "--out", png, "--cell", "0"]));

        Assert.Equal(ExitCodes.Success, code);
        Assert.True(File.Exists(png));
        var json = Parse(stdout);
        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal(4, json.GetProperty("width").GetInt32());
        Assert.Equal(4, json.GetProperty("height").GetInt32());
        AssertPng(png, 4, 4);
    }

    [Fact]
    public void Export_Tilemap_WritesRealPng()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var png = Path.Combine(folder.Path, "tilemap.png");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["export", file, "--out", png, "--tilemap"]));

        Assert.Equal(ExitCodes.Success, code);
        AssertPng(png, 4, 4);
    }

    [Fact]
    public void Export_SheetGridColumns_WritesStrippedPng()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var png = Path.Combine(folder.Path, "sheet.png");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["export", file, "--out", png, "--sheet", "--strip", "grid", "--grid-columns", "1"]));

        Assert.Equal(ExitCodes.Success, code);
        // Two 4×4 cells stacked vertically in a 1-column grid.
        AssertPng(png, 4, 8);
        Assert.Equal(4, Parse(stdout).GetProperty("width").GetInt32());
        Assert.Equal(8, Parse(stdout).GetProperty("height").GetInt32());
    }

    [Fact]
    public void Export_MultipleSelectors_FailsWithBadArgs()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);

        var (code, _) = Capture(() => PixelArtCommands.Run(["export", file, "--out", "x.png", "--cell", "0", "--tilemap"]));

        Assert.Equal(ExitCodes.BadArgs, code);
    }

    [Fact]
    public void Export_UnknownCellId_FailsWithoutWriting()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var png = Path.Combine(folder.Path, "missing.png");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["export", file, "--out", png, "--cell", "9"]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        Assert.False(File.Exists(png));
        Assert.Contains("unknown cell id 9", Parse(stdout).GetProperty("error").GetString());
    }

    [Fact]
    public void Export_InvalidDocument_FailsWithoutWriting()
    {
        using var folder = new TempFolder();
        var file = folder.Write("bad.pxgrid.yaml", ValidYaml.Replace("g..g", "g...g"));
        var png = Path.Combine(folder.Path, "never.png");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["export", file, "--out", png, "--cell", "0"]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        Assert.False(File.Exists(png));
        Assert.True(Parse(stdout).GetProperty("errors").GetArrayLength() > 0);
    }

    [Fact]
    public void Patch_ReplacesRows_AndPreservesOtherSections()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var rows = folder.Write("rows.txt", string.Join("\n", "....", ".gg.", ".gg.", "...."));

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["patch", file, "--cell", "0", "--rows", rows]));

        Assert.Equal(ExitCodes.Success, code);
        var json = Parse(stdout);
        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal(0, json.GetProperty("cellId").GetInt32());
        Assert.Equal(4, json.GetProperty("rows").GetInt32());

        // Round-trip guarantee: only the patched cell changed.
        var document = PixelGridSerializer.Load(file);
        Assert.Equal(["....", ".gg.", ".gg.", "...."], document.Cells![0].Rows);
        Assert.Equal(["....", "..g.", ".g..", "gggg"], document.Cells![1].Rows);
        var tile = document.Tiles!.Single();
        Assert.Equal("moss_top", tile.Id);
        Assert.Equal(["gggg", "g..g", "g..g", "gggg"], tile.Rows);
        Assert.Equal("g", Assert.Single(document.Palette!.Keys, token => token != "."));
        Assert.Equal("#339933", document.Palette["g"].Hex);
        Assert.NotNull(document.Tilemap);
        Assert.Equal("moss_top", document.Tilemap!.Cells.Single().Tile);
        Assert.NotNull(document.Animations);
        Assert.Equal([0, 1], document.Animations!["sway"].Range!);
    }

    [Fact]
    public void Patch_UnknownCellId_FailsWithoutWriting()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var original = File.ReadAllText(file);
        var rows = folder.Write("rows.txt", "....\n....\n....\n....");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["patch", file, "--cell", "7", "--rows", rows]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        Assert.Contains("unknown cell id 7", Parse(stdout).GetProperty("error").GetString());
        Assert.Equal(original, File.ReadAllText(file));
    }

    [Fact]
    public void Patch_BadRowWidth_FailsWithoutWriting()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var original = File.ReadAllText(file);
        var rows = folder.Write("rows.txt", ".....\n.ggg.\n.....\n.....");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["patch", file, "--cell", "0", "--rows", rows]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        Assert.Contains("characters", Parse(stdout).GetProperty("errors")[0].GetProperty("message").GetString());
        Assert.Equal(original, File.ReadAllText(file));
    }

    [Fact]
    public void Patch_UnknownToken_FailsWithoutWriting()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);
        var original = File.ReadAllText(file);
        var rows = folder.Write("rows.txt", "....\n.zzz\n..zz\n....");

        var (code, stdout) = Capture(() => PixelArtCommands.Run(["patch", file, "--cell", "0", "--rows", rows]));

        Assert.Equal(ExitCodes.CommandFailed, code);
        Assert.Contains("unknown palette token 'z'", Parse(stdout).GetProperty("errors")[0].GetProperty("message").GetString());
        Assert.Equal(original, File.ReadAllText(file));
    }

    [Fact]
    public void Patch_StdinMode_ReplacesRows()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);

        var (code, stdout) = Capture(
            () => PixelArtCommands.Run(["patch", file, "--cell", "1", "--rows", "-"]),
            stdin: "....\n.ggg\n....\n....\n");

        Assert.Equal(ExitCodes.Success, code);
        Assert.True(Parse(stdout).GetProperty("ok").GetBoolean());
        var document = PixelGridSerializer.Load(file);
        Assert.Equal(["....", ".ggg", "....", "...."], document.Cells![1].Rows);
    }

    [Fact]
    public void Patch_MissingCellFlag_FailsWithBadArgs()
    {
        using var folder = new TempFolder();
        var file = folder.Write("doc.pxgrid.yaml", ValidYaml);

        var (code, _) = Capture(() => PixelArtCommands.Run(["patch", file, "--rows", "-"]));

        Assert.Equal(ExitCodes.BadArgs, code);
    }

    [Fact]
    public void UnknownSubcommand_FailsWithBadArgs()
    {
        var (code, _) = Capture(() => PixelArtCommands.Run(["explode", "file.pxgrid.yaml"]));

        Assert.Equal(ExitCodes.BadArgs, code);
    }

    // ---- helpers -----------------------------------------------------------

    private static (int ExitCode, string Stdout) Capture(Func<int> action, string? stdin = null)
    {
        var originalOut = Console.Out;
        var originalIn = Console.In;
        using var writer = new StringWriter();
        Console.SetOut(writer);
        if (stdin is not null)
        {
            Console.SetIn(new StringReader(stdin));
        }

        try
        {
            return (action(), writer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetIn(originalIn);
        }
    }

    private static JsonElement Parse(string stdout)
    {
        var start = stdout.IndexOf('{');
        Assert.True(start >= 0, $"no JSON in stdout: {stdout}");
        return JsonDocument.Parse(stdout[start..]).RootElement;
    }

    private static void AssertPng(string path, int width, int height)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 32, "PNG should not be empty");
        Assert.StartsWith(PngMagic, System.Text.Encoding.Latin1.GetString(bytes, 0, 8));
        Assert.Equal("IHDR", System.Text.Encoding.Latin1.GetString(bytes, 12, 4));
        Assert.Equal(width, ReadBigEndianInt32(bytes, 16));
        Assert.Equal(height, ReadBigEndianInt32(bytes, 20));
    }

    private static int ReadBigEndianInt32(byte[] bytes, int offset)
        => (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];

    /// <summary>Temp directory that cleans up after itself even on test failure.</summary>
    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = Directory.CreateDirectory(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t2d-pixelart-tests-" + Guid.NewGuid().ToString("N"))).FullName;
        }

        public string Path { get; }

        public string Write(string fileName, string contents)
        {
            var file = System.IO.Path.Combine(Path, fileName);
            File.WriteAllText(file, contents);
            return file;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // Best effort; a locked handle in a parallel test is not a failure.
            }
        }
    }
}
