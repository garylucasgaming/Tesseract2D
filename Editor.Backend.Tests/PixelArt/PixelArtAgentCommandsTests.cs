using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.PixelArt;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 5 agent-facing commands (<c>pixelart.info / patchCell / patchTile /
/// patchAnimation / patchPalette / renderPreview / validateFile</c>), exercised
/// against the slime_and_moss fixture the way an AI agent would drive them:
/// patch a cell, read the structural summary, and render a preview PNG.
/// </summary>
public sealed class PixelArtAgentCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";
    private const string SlimePath = "Content/Assets/PixelArt/slime_and_moss.pxgrid.yaml";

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

    private const string BrokenFixture = """
        format: pixelgrid.v1
        name: broken
        cell_size: [4, 2]
        palette:
          .: null
        cells:
          - id: 0
            rows:
              - "..q"
              - "zzzz"
        """;

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public PixelArtAgentCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-pixelart-agent-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        Directory.CreateDirectory(Path.Combine(_root, "Content", "Assets", "PixelArt"));
        File.WriteAllText(
            Path.Combine(_root, "Content", "Assets", "PixelArt", "slime_and_moss.pxgrid.yaml"),
            SlimeAndMossFixture);
        File.WriteAllText(
            Path.Combine(_root, "Content", "Assets", "PixelArt", "broken.pxgrid.yaml"),
            BrokenFixture);

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        PixelArtCommands.Register(_catalog, new PixelArtToolService(_session));
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task InfoSummarizesTheWholeDocumentInOneCall()
    {
        var result = await Dispatch("pixelart.info", new { relativePath = SlimePath });

        Assert.True(result.Success);
        var info = result.Output;
        Assert.Equal(SlimePath, info.GetProperty("path").GetString());
        Assert.Equal("slime_and_moss", info.GetProperty("name").GetString());
        Assert.Equal("pixelgrid.v1", info.GetProperty("format").GetString());
        Assert.Equal(8, info.GetProperty("cellWidth").GetInt32());
        Assert.Equal(8, info.GetProperty("cellHeight").GetInt32());
        Assert.Equal(4, info.GetProperty("gridSize")[0].GetInt32());
        Assert.Equal(1, info.GetProperty("gridSize")[1].GetInt32());
        Assert.Contains("transparent", info.GetProperty("paletteNote").GetString(), StringComparison.OrdinalIgnoreCase);

        // Palette keeps entry order with null = transparent.
        var palette = info.GetProperty("palette");
        Assert.Equal(7, palette.GetArrayLength());
        Assert.Equal(".", palette[0].GetProperty("token").GetString());
        Assert.Equal(JsonValueKind.Null, palette[0].GetProperty("hex").ValueKind);
        Assert.Equal("k", palette[1].GetProperty("token").GetString());
        Assert.Equal("#181425", palette[1].GetProperty("hex").GetString());

        var cells = info.GetProperty("cells");
        Assert.Equal(2, cells.GetArrayLength());
        Assert.Equal(0, cells[0].GetProperty("id").GetInt32());
        Assert.Equal(8, cells[0].GetProperty("width").GetInt32());
        Assert.Equal(1, cells[1].GetProperty("id").GetInt32());

        var tiles = info.GetProperty("tiles");
        var tile = Assert.Single(tiles.EnumerateArray());
        Assert.Equal("moss_top", tile.GetProperty("id").GetString());
        Assert.Equal(8, tile.GetProperty("width").GetInt32());

        var tilemap = info.GetProperty("tilemap");
        Assert.Equal(2, tilemap.GetProperty("cols").GetInt32());
        Assert.Equal(1, tilemap.GetProperty("rows").GetInt32());
        Assert.Equal(2, tilemap.GetProperty("placementCount").GetInt32());

        var animation = Assert.Single(info.GetProperty("animations").EnumerateArray());
        Assert.Equal("hop", animation.GetProperty("name").GetString());
        Assert.Equal("range", animation.GetProperty("mode").GetString());
        Assert.Equal(2, animation.GetProperty("frameCount").GetInt32());
        Assert.Equal(4, animation.GetProperty("fps").GetDouble());
        Assert.Equal("ping_pong", animation.GetProperty("loop").GetString());

        // Empty errors = valid document.
        Assert.Empty(info.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task PatchCellReplacesRowsAndReturnsTheUpdatedSummary()
    {
        var published = Subscribe();

        var result = await Dispatch("pixelart.patchCell", new
        {
            relativePath = SlimePath,
            cellId = 0,
            rows = AllRows("hhhhhhhh"),
        });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("ok").GetBoolean());
        Assert.Equal(SlimePath, result.Output.GetProperty("path").GetString());

        // The response carries the re-validated structural summary: no second
        // info round-trip needed.
        var info = result.Output.GetProperty("info");
        Assert.Equal("slime_and_moss", info.GetProperty("name").GetString());
        Assert.Empty(info.GetProperty("errors").EnumerateArray());

        var savedText = File.ReadAllText(FullSlimePath());
        Assert.Contains("hhhhhhhh", savedText);
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, published.Select(e => e.Type));
        Assert.All(published, e => Assert.Equal("pixelart.patchCell", e.Source));
        AssertStateClean();
    }

    [Fact]
    public async Task PatchCellRejectsWrongWidthAndUnknownTokensWithoutWriting()
    {
        var before = File.ReadAllText(FullSlimePath());

        // One wrong-width row (the validator stops token-scanning a row whose
        // width is off) plus correct-width rows with an unknown token: both
        // error kinds in one structured response.
        var wrongRows = new List<string> { "zzzz" };
        wrongRows.AddRange(AllRows("zzzzzzzz"));

        var result = await Dispatch("pixelart.patchCell", new
        {
            relativePath = SlimePath,
            cellId = 0,
            rows = wrongRows,
        });

        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("ok").GetBoolean());
        Assert.True(result.Output.GetProperty("info").ValueKind == JsonValueKind.Null);

        var errors = result.Output.GetProperty("errors").EnumerateArray().ToArray();
        Assert.NotEmpty(errors);
        Assert.Contains(errors, error => error.GetProperty("message").GetString()!.Contains("row 0 must be exactly 8 characters, found 4"));
        Assert.Contains(errors, error => error.GetProperty("message").GetString()!.Contains("unknown palette token 'z'"));
        Assert.All(errors, error => Assert.Equal(0, error.GetProperty("cellId").GetInt32()));

        // Nothing was written and no ProjectFilesChanged fired.
        Assert.Equal(before, File.ReadAllText(FullSlimePath()));
    }

    [Fact]
    public async Task PatchCellCreateIfMissingAppendsTheNextCellId()
    {
        var missing = await Dispatch("pixelart.patchCell", new
        {
            relativePath = SlimePath,
            cellId = 2,
            rows = AllRows("mmmmmmmm"),
        });
        Assert.True(missing.Success);
        Assert.False(missing.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(missing.Output.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("message").GetString()!.Contains("createIfMissing"));

        var created = await Dispatch("pixelart.patchCell", new
        {
            relativePath = SlimePath,
            cellId = 2,
            rows = AllRows("mmmmmmmm"),
            createIfMissing = true,
        });

        Assert.True(created.Output.GetProperty("ok").GetBoolean());
        var info = created.Output.GetProperty("info");
        var cells = info.GetProperty("cells");
        Assert.Equal(3, cells.GetArrayLength());
        Assert.Equal(2, cells[2].GetProperty("id").GetInt32());
        Assert.Contains("id: 2", File.ReadAllText(FullSlimePath()));
    }

    [Fact]
    public async Task PatchTileReplacesAndCreatesBankEntries()
    {
        // Replace an existing tile: every tilemap placement referencing it
        // follows automatically.
        var replaced = await Dispatch("pixelart.patchTile", new
        {
            relativePath = SlimePath,
            tileId = "moss_top",
            rows = AllRows("pppppppp"),
        });
        Assert.True(replaced.Output.GetProperty("ok").GetBoolean());
        var replacedInfo = replaced.Output.GetProperty("info");
        Assert.Equal("moss_top", replacedInfo.GetProperty("tiles")[0].GetProperty("id").GetString());
        Assert.Contains("pppppppp", File.ReadAllText(FullSlimePath()));

        // Create a new tile with an explicit non-default size.
        var created = await Dispatch("pixelart.patchTile", new
        {
            relativePath = SlimePath,
            tileId = "pebble",
            size = new[] { 4, 4 },
            rows = new[] { "k..k", "k..k", "k..k", "kkkk" },
            createIfMissing = true,
        });
        Assert.True(created.Output.GetProperty("ok").GetBoolean());
        var tiles = created.Output.GetProperty("info").GetProperty("tiles");
        Assert.Equal(2, tiles.GetArrayLength());
        Assert.Equal("pebble", tiles[1].GetProperty("id").GetString());
        Assert.Equal(4, tiles[1].GetProperty("width").GetInt32());

        // Creating without createIfMissing is rejected; wrong-size rows are
        // rejected with structured errors and nothing is written.
        var duplicate = await Dispatch("pixelart.patchTile", new
        {
            relativePath = SlimePath,
            tileId = "pebble",
            rows = AllRows("kkkkkkkk"),
        });
        Assert.False(duplicate.Output.GetProperty("ok").GetBoolean());

        var wrongSize = await Dispatch("pixelart.patchTile", new
        {
            relativePath = SlimePath,
            tileId = "pebble",
            rows = new[] { "kk" },
        });
        Assert.False(wrongSize.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(wrongSize.Output.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("message").GetString()!.Contains("expected 4 rows"));
    }

    [Fact]
    public async Task PatchAnimationCreatesReplacesAndRejectsBadCellReferences()
    {
        var badRef = await Dispatch("pixelart.patchAnimation", new
        {
            relativePath = SlimePath,
            name = "fall",
            range = new[] { 2, 3 },
            fps = 2,
        });
        Assert.True(badRef.Success);
        Assert.False(badRef.Output.GetProperty("ok").GetBoolean());
        var badErrors = badRef.Output.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Contains(badErrors, error => error.GetProperty("message").GetString()!.Contains("references cell ids outside the declared cells"));
        Assert.All(badErrors, error => Assert.StartsWith("animations.fall", error.GetProperty("path").GetString()));

        var empty = await Dispatch("pixelart.patchAnimation", new
        {
            relativePath = SlimePath,
            name = "empty",
            fps = 2,
        });
        Assert.False(empty.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(empty.Output.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("message").GetString()!.Contains("exactly one of range"));

        // Create with frameMs and the default "loop" mode.
        var created = await Dispatch("pixelart.patchAnimation", new
        {
            relativePath = SlimePath,
            name = "fall",
            range = new[] { 0, 1 },
            frameMs = 250,
        });
        Assert.True(created.Output.GetProperty("ok").GetBoolean());
        var animations = created.Output.GetProperty("info").GetProperty("animations");
        Assert.Equal(2, animations.GetArrayLength());
        var fall = animations.EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "fall");
        Assert.Equal("range", fall.GetProperty("mode").GetString());
        Assert.Equal(250, fall.GetProperty("frameMs").GetInt32());
        Assert.Equal("loop", fall.GetProperty("loop").GetString());
        Assert.Equal(JsonValueKind.Null, fall.GetProperty("fps").ValueKind);

        // Replace: range -> explicit frames, keeping the timing.
        var replaced = await Dispatch("pixelart.patchAnimation", new
        {
            relativePath = SlimePath,
            name = "fall",
            frames = new[] { 1 },
        });
        Assert.True(replaced.Output.GetProperty("ok").GetBoolean());
        var replacedFall = replaced.Output.GetProperty("info").GetProperty("animations")
            .EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "fall");
        Assert.Equal("frames", replacedFall.GetProperty("mode").GetString());
        Assert.Equal(1, replacedFall.GetProperty("frameCount").GetInt32());
        Assert.Equal(250, replacedFall.GetProperty("frameMs").GetInt32());

        // Omitted fields keep the existing definition's values.
        var tweaked = await Dispatch("pixelart.patchAnimation", new
        {
            relativePath = SlimePath,
            name = "hop",
            loop = "once",
        });
        Assert.True(tweaked.Output.GetProperty("ok").GetBoolean());
        var hop = tweaked.Output.GetProperty("info").GetProperty("animations")
            .EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "hop");
        Assert.Equal("range", hop.GetProperty("mode").GetString());
        Assert.Equal(4, hop.GetProperty("fps").GetDouble());
        Assert.Equal("once", hop.GetProperty("loop").GetString());
    }

    [Fact]
    public async Task PatchPaletteAddSetAndRemoveWithUsageGuard()
    {
        // Add a new token (deterministic hex; nothing is invented).
        var added = await Dispatch("pixelart.patchPalette", new
        {
            relativePath = SlimePath,
            add = new { token = "x", hex = "#123456" },
        });
        Assert.True(added.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(added.Output.GetProperty("info").GetProperty("palette").EnumerateArray(),
            entry => entry.GetProperty("token").GetString() == "x" && entry.GetProperty("hex").GetString() == "#123456");

        // Set changes an existing token's hex.
        var set = await Dispatch("pixelart.patchPalette", new
        {
            relativePath = SlimePath,
            set = new { token = "x", hex = "#654321" },
        });
        Assert.True(set.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(set.Output.GetProperty("info").GetProperty("palette").EnumerateArray(),
            entry => entry.GetProperty("token").GetString() == "x" && entry.GetProperty("hex").GetString() == "#654321");

        // Add duplicates and set of unknown tokens are rejected; invalid hex
        // never reaches the file (anti-mixel guard).
        var duplicate = await Dispatch("pixelart.patchPalette", new
        {
            relativePath = SlimePath,
            add = new { token = "x", hex = "#000000" },
        });
        Assert.False(duplicate.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(duplicate.Output.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("message").GetString()!.Contains("already exists"));

        var badHex = await Dispatch("pixelart.patchPalette", new
        {
            relativePath = SlimePath,
            add = new { token = "y", hex = "#12g456" },
        });
        Assert.False(badHex.Output.GetProperty("ok").GetBoolean());
        Assert.Contains(badHex.Output.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("message").GetString()!.Contains("#RRGGBB"));

        // Remove an unused token: fine. Remove a used token: blocked, naming
        // every using cell and tile.
        var removed = await Dispatch("pixelart.patchPalette", new
        {
            relativePath = SlimePath,
            remove = "x",
        });
        Assert.True(removed.Output.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain(removed.Output.GetProperty("info").GetProperty("palette").EnumerateArray(),
            entry => entry.GetProperty("token").GetString() == "x");

        var blocked = await Dispatch("pixelart.patchPalette", new
        {
            relativePath = SlimePath,
            remove = "k",
        });
        Assert.False(blocked.Output.GetProperty("ok").GetBoolean());
        var blockedMessage = Assert.Single(blocked.Output.GetProperty("errors").EnumerateArray())
            .GetProperty("message").GetString();
        Assert.Contains("cells [0, 1]", blockedMessage);
        Assert.Contains("tiles [moss_top]", blockedMessage);
        // The blocked removal left the palette untouched.
        Assert.Contains("k: \"#181425\"", File.ReadAllText(FullSlimePath()));
    }

    [Fact]
    public async Task RenderPreviewWritesCellTileAnimationFrameAndTilemapPngs()
    {
        var cell = await Dispatch("pixelart.renderPreview", new { relativePath = SlimePath, cellId = 0 });
        Assert.True(cell.Success);
        Assert.True(cell.Output.GetProperty("ok").GetBoolean());
        Assert.Equal("Content/Assets/Textures/slime_and_moss_preview_c0.png", cell.Output.GetProperty("path").GetString());
        Assert.Equal(8, cell.Output.GetProperty("width").GetInt32());
        AssertPng(File.ReadAllBytes(FullTexture("slime_and_moss_preview_c0.png")), 8, 8);

        var tile = await Dispatch("pixelart.renderPreview", new { relativePath = SlimePath, tileId = "moss_top" });
        Assert.Equal("Content/Assets/Textures/slime_and_moss_preview_tmoss_top.png", tile.Output.GetProperty("path").GetString());
        AssertPng(File.ReadAllBytes(FullTexture("slime_and_moss_preview_tmoss_top.png")), 8, 8);

        var frame = await Dispatch("pixelart.renderPreview", new
        {
            relativePath = SlimePath,
            animation = new { name = "hop", frameIndex = 1 },
        });
        Assert.Equal("Content/Assets/Textures/slime_and_moss_preview_ahop_f1.png", frame.Output.GetProperty("path").GetString());
        AssertPng(File.ReadAllBytes(FullTexture("slime_and_moss_preview_ahop_f1.png")), 8, 8);

        var tilemap = await Dispatch("pixelart.renderPreview", new { relativePath = SlimePath, tilemap = true });
        Assert.Equal("Content/Assets/Textures/slime_and_moss_preview_tilemap.png", tilemap.Output.GetProperty("path").GetString());
        Assert.Equal(16, tilemap.Output.GetProperty("width").GetInt32());
        AssertPng(File.ReadAllBytes(FullTexture("slime_and_moss_preview_tilemap.png")), 16, 8);

        // An explicit target path is honored too.
        var named = await Dispatch("pixelart.renderPreview", new
        {
            relativePath = SlimePath,
            cellId = 1,
            targetRelativePath = "slime_check",
        });
        Assert.Equal("Content/Assets/Textures/slime_check.png", named.Output.GetProperty("path").GetString());
    }

    [Fact]
    public async Task RenderPreviewRejectsAmbiguousSelectorsAndOutOfRangeFrames()
    {
        var both = await Dispatch("pixelart.renderPreview", new
        {
            relativePath = SlimePath,
            cellId = 0,
            tilemap = true,
        });
        Assert.False(both.Success);

        var outOfRange = await Dispatch("pixelart.renderPreview", new
        {
            relativePath = SlimePath,
            animation = new { name = "hop", frameIndex = 9 },
        });
        Assert.False(outOfRange.Success);
        Assert.Contains("out of range", outOfRange.Message);

        var nothing = await Dispatch("pixelart.renderPreview", new { relativePath = SlimePath });
        Assert.False(nothing.Success);
    }

    [Fact]
    public async Task ValidateFileReturnsStructuredErrorsForBrokenDocuments()
    {
        var clean = await Dispatch("pixelart.validateFile", new { relativePath = SlimePath });
        Assert.True(clean.Success);
        Assert.True(clean.Output.GetProperty("ok").GetBoolean());
        Assert.Empty(clean.Output.GetProperty("errors").EnumerateArray());

        var broken = await Dispatch("pixelart.validateFile", new { relativePath = "Content/Assets/PixelArt/broken" });
        Assert.True(broken.Success);
        Assert.False(broken.Output.GetProperty("ok").GetBoolean());
        var errors = broken.Output.GetProperty("errors").EnumerateArray().ToArray();
        // Wrong row width (3 characters against a 4-wide cell) and the four
        // unknown 'z' tokens in the second row come back as structured,
        // located errors.
        Assert.Equal(5, errors.Length);
        Assert.Contains(errors, error => error.GetProperty("path").GetString() == "cells[0].rows[0]"
            && error.GetProperty("message").GetString()!.Contains("row 0 must be exactly 4 characters, found 3"));
        Assert.Equal(4, errors.Count(error => error.GetProperty("message").GetString()!.Contains("unknown palette token 'z'")));
        Assert.All(errors, error => Assert.Equal(0, error.GetProperty("cellId").GetInt32()));
    }

    [Fact]
    public async Task AgentLoopPatchInfoThenRenderPreview()
    {
        // The full agent loop from the plan: patch a cell, read the summary,
        // render a preview PNG and "open" it.
        var patch = await Dispatch("pixelart.patchCell", new
        {
            relativePath = SlimePath,
            cellId = 1,
            rows = new[]
            {
                "........",
                "..kkkk..",
                ".khhhhk.",
                "khhmmhhk",
                "khhhhhhk",
                "khddddhk",
                ".kkkkkk.",
                "........",
            },
        });
        Assert.True(patch.Output.GetProperty("ok").GetBoolean());

        var info = await Dispatch("pixelart.info", new { relativePath = SlimePath });
        Assert.True(info.Success);
        Assert.Empty(info.Output.GetProperty("errors").EnumerateArray());
        Assert.Equal(7, info.Output.GetProperty("palette").GetArrayLength()); // palette unchanged

        var preview = await Dispatch("pixelart.renderPreview", new { relativePath = SlimePath, cellId = 1 });
        Assert.True(preview.Output.GetProperty("ok").GetBoolean());
        var pngPath = Path.Combine(_root, "Content", "Assets", "Textures", "slime_and_moss_preview_c1.png");
        Assert.True(File.Exists(pngPath));
        AssertPng(File.ReadAllBytes(pngPath), 8, 8);
    }

    [Fact]
    public async Task InfoAndValidateFileRejectMissingAndEscapingPaths()
    {
        var info = await Dispatch("pixelart.info", new { relativePath = "Content/Assets/PixelArt/Missing.pxgrid.yaml" });
        Assert.False(info.Success);

        var validate = await Dispatch("pixelart.validateFile", new { relativePath = "../../../Program" });
        Assert.False(validate.Success);
        AssertStateClean();
    }

    private string FullSlimePath()
        => Path.Combine(_root, "Content", "Assets", "PixelArt", "slime_and_moss.pxgrid.yaml");

    private string FullTexture(string fileName)
        => Path.Combine(_root, "Content", "Assets", "Textures", fileName);

    private static string[] AllRows(string row)
        => Enumerable.Range(0, 8).Select(_ => row).ToArray();

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private void AssertStateClean()
    {
        Assert.False(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static void AssertPng(byte[] bytes, int width, int height)
    {
        Assert.True(bytes.Length >= 24);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, bytes[..8]);
        Assert.Equal((bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19], width);
        Assert.Equal((bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23], height);
        Assert.Equal(8, bytes[24]);  // bit depth
        Assert.Equal(6, bytes[25]);  // color type: RGBA
    }

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            Level1Path,
            new[] { Level1Path },
            new[] { "Desktop" });

    private void SaveTestScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Level1" };
        scene.Spawn("ARoot", 0f, 0f);

        var fullPath = Path.Combine(_root, Level1Path.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
