using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Graphs;
using Editor.Backend.PixelArt;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using T2D.PixelGrid;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Lospec-style palette commands (<c>pixelart.listPalettes / importPalette /
/// savePalette</c>): text format parsing (.hex/.gpl/.pal/json), PNG color
/// extraction, the HTTP seam (faked — no network in tests), the save path
/// with its <c>ProjectFilesChanged</c> emission, and name sanitization.
/// </summary>
public sealed class PixelArtPaletteTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";

    private const string GimpFixture = """
        GIMP Palette
        Name: Moss
        Columns: 3
        # comment row
        24	20	37	dark
        24 62 72 mid
        99	199	77	bright
        """;

    private const string JascFixture = """
        JASC-PAL
        0100
        2
        255 0 0
        0 255 0
        """;

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;
    private readonly string _palettesRoot;

    public PixelArtPaletteTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-pixelart-palette-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _palettesRoot = Path.Combine(_root, "Content", "Assets", "PixelArt", "Palettes");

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
        // Restore the production fetcher seam for other tests.
        PixelArtPaletteHttp.ResetFetcher();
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

    // ---- listPalettes -------------------------------------------------------

    [Fact]
    public async Task ListPalettesCreatesTheFolderOnDemandAndListsFiles()
    {
        Assert.False(Directory.Exists(_palettesRoot));

        var result = await Dispatch("pixelart.listPalettes", new { });

        Assert.True(result.Success);
        Assert.True(Directory.Exists(_palettesRoot));
        Assert.Empty(result.Output.GetProperty("palettes").EnumerateArray());

        WritePalette("Sweetie16.hex", "#181425\n");
        WritePalette("moss.gpl", GimpFixture);
        WritePalette("jasc.pal", JascFixture);
        WritePalette("notes.txt", "ignore me");
        Directory.CreateDirectory(Path.Combine(_palettesRoot, "nested"));
        WritePalette(Path.Combine("nested", "deep.json"), "{\"colors\":[\"#000000\"]}");

        result = await Dispatch("pixelart.listPalettes", new { });

        Assert.True(result.Success);
        var names = result.Output.GetProperty("palettes").EnumerateArray()
            .Select(entry => entry.GetProperty("name").GetString())
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "Sweetie16", "deep", "jasc", "moss" }, names);

        var deep = result.Output.GetProperty("palettes").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == "deep");
        Assert.Equal("Content/Assets/PixelArt/Palettes/nested/deep.json", deep.GetProperty("relativePath").GetString());
    }

    // ---- importPalette: file formats ----------------------------------------

    [Fact]
    public async Task ImportFileParsesLospecHexWithCommentsAndOptionalHashes()
    {
        WritePalette("hexa.hex", "# a comment\n181425\n#265c42\n\n3e8948 inline comment\n");
        var result = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "file", relativePath = "Content/Assets/PixelArt/Palettes/hexa.hex" },
        });

        Assert.True(result.Success);
        Assert.Equal("hexa", result.Output.GetProperty("name").GetString());
        Assert.Equal(
            new[] { "#181425", "#265C42", "#3E8948" },
            result.Output.GetProperty("colors").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.Equal("Content/Assets/PixelArt/Palettes/hexa.hex", result.Output.GetProperty("source").GetString());
    }

    [Fact]
    public async Task ImportFileRejectsBadHexWithAStructuredError()
    {
        WritePalette("bad.hex", "181425\nzzzz\n");

        var result = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "file", relativePath = "Content/Assets/PixelArt/Palettes/bad.hex" },
        });

        Assert.False(result.Success);
        Assert.Contains("zzzz", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportFileParsesGimpAndJascPalettes()
    {
        WritePalette("moss.gpl", GimpFixture);
        WritePalette("jasc.pal", JascFixture);

        var gimp = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "file", relativePath = "moss.gpl" },
        });
        Assert.True(gimp.Success);
        Assert.Equal(
            new[] { "#181425", "#183E48", "#63C74D" },
            gimp.Output.GetProperty("colors").EnumerateArray().Select(c => c.GetString()).ToArray());

        var jasc = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "file", relativePath = "jasc.pal" },
        });
        Assert.True(jasc.Success);
        Assert.Equal(
            new[] { "#FF0000", "#00FF00" },
            jasc.Output.GetProperty("colors").EnumerateArray().Select(c => c.GetString()).ToArray());
    }

    [Fact]
    public async Task ImportFileParsesJsonShapesAndDeduplicates()
    {
        WritePalette("duo.json", "{\"colors\":[\"#ff0000\", \"ff0000\", \"#00ff00\"]}");

        var result = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "file", relativePath = "Content/Assets/PixelArt/Palettes/duo.json" },
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[] { "#FF0000", "#00FF00" },
            result.Output.GetProperty("colors").EnumerateArray().Select(c => c.GetString()).ToArray());
    }

    [Fact]
    public async Task ImportPaletteRejectsMissingFilesAndUnknownKinds()
    {
        var missing = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "file", relativePath = "nope.hex" },
        });
        Assert.False(missing.Success);

        var unknown = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "gimp", relativePath = "moss.gpl" },
        });
        Assert.False(unknown.Success);
        Assert.Contains("Unknown palette source kind", unknown.Message, StringComparison.Ordinal);
    }

    // ---- importPalette: PNG path --------------------------------------------

    [Fact]
    public async Task ImportPngExtractsUniqueOpaqueColorsInFirstAppearanceOrder()
    {
        // 4 pixels: red, fully transparent, red again (duplicate), green.
        var rgba = new byte[16];
        rgba[0] = 255;
        rgba[3] = 255;
        rgba[8] = 255;
        rgba[11] = 255;
        rgba[13] = 255;
        rgba[15] = 255;
        WritePalette("sprite.png", string.Empty);
        File.WriteAllBytes(Path.Combine(_palettesRoot, "sprite.png"), NoisePng.EncodeRgba32(rgba, 4, 1));

        var result = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "png", relativePath = "sprite.png" },
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[] { "#FF0000", "#00FF00" },
            result.Output.GetProperty("colors").EnumerateArray().Select(c => c.GetString()).ToArray());
    }

    [Fact]
    public async Task ImportPngRejectsNonPngPayloadsWithAClearError()
    {
        WritePalette("fake.png", string.Empty);
        File.WriteAllBytes(Path.Combine(_palettesRoot, "fake.png"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        var result = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "png", relativePath = "fake.png" },
        });

        Assert.False(result.Success);
        Assert.Contains("not a PNG", result.Message, StringComparison.Ordinal);
    }

    // ---- importPalette: Lospec HTTP seam --------------------------------------

    [Fact]
    public async Task ImportLospecUsesTheFetcherSeamAndNeverTouchesTheNetwork()
    {
        var requested = new List<string>();
        PixelArtPaletteHttp.Fetcher = url =>
        {
            requested.Add(url);
            return Task.FromResult("""{"name":"Sweetie 16","colors":["181425","#265c42"]}""");
        };

        var result = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "lospec", slug = "sweetie-16" },
        });

        Assert.True(result.Success);
        Assert.Equal("Sweetie 16", result.Output.GetProperty("name").GetString());
        Assert.Equal(
            new[] { "#181425", "#265C42" },
            result.Output.GetProperty("colors").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.Equal("lospec:sweetie-16", result.Output.GetProperty("source").GetString());
        Assert.Equal(new[] { "https://lospec.com/palette-list/sweetie-16.json" }, requested);
    }

    [Fact]
    public async Task ImportLospecSurfacesHttpAndSlugFailures()
    {
        PixelArtPaletteHttp.Fetcher = _ => throw new InvalidOperationException("Lospec request failed: HTTP 404 NotFound.");

        var httpFailure = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "lospec", slug = "missing-palette" },
        });
        Assert.False(httpFailure.Success);
        Assert.Contains("404", httpFailure.Message, StringComparison.Ordinal);

        // The slug is validated before the fetch: an invalid slug never
        // reaches the fetcher.
        var badSlug = await Dispatch("pixelart.importPalette", new
        {
            source = new { kind = "lospec", slug = "../etc/passwd" },
        });
        Assert.False(badSlug.Success);
        Assert.Contains("not a valid Lospec palette slug", badSlug.Message, StringComparison.Ordinal);
    }

    // ---- savePalette ---------------------------------------------------------

    [Fact]
    public async Task SavePaletteWritesLospecHexAndEmitsProjectFilesChanged()
    {
        var published = Subscribe();

        var result = await Dispatch("pixelart.savePalette", new
        {
            name = "My Palette",
            colors = new[] { "#ff8800", "00ff88" },
        });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("ok").GetBoolean());
        Assert.Equal(2, result.Output.GetProperty("colorCount").GetInt32());
        var path = result.Output.GetProperty("path").GetString();
        Assert.Equal("Content/Assets/PixelArt/Palettes/My Palette.hex", path);

        var text = File.ReadAllText(Path.Combine(_root, "Content", "Assets", "PixelArt", "Palettes", "My Palette.hex"));
        Assert.Equal("#FF8800\n#00FF88\n", text.Replace("\r\n", "\n"));
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, published.Select(e => e.Type));
        Assert.All(published, e => Assert.Equal("pixelart.savePalette", e.Source));
        AssertStateClean();
    }

    [Fact]
    public async Task SavePaletteSanitizesTheNameAndRejectsBadColors()
    {
        var result = await Dispatch("pixelart.savePalette", new
        {
            name = "../evil/palette",
            colors = new[] { "#ff8800" },
        });

        Assert.True(result.Success);
        var path = result.Output.GetProperty("path").GetString();
        Assert.StartsWith("Content/Assets/PixelArt/Palettes/", path, StringComparison.Ordinal);
        var fileName = path!.Substring("Content/Assets/PixelArt/Palettes/".Length);
        // Path separators became underscores: no traversal, single .hex file.
        Assert.DoesNotContain("/", fileName);
        Assert.EndsWith(".hex", fileName, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "PixelArt", "Palettes", fileName)));

        var badColor = await Dispatch("pixelart.savePalette", new
        {
            name = "broken",
            colors = new[] { "#ff8800", "nothex" },
        });
        Assert.False(badColor.Success);
        Assert.Contains("nothex", badColor.Message, StringComparison.Ordinal);

        var empty = await Dispatch("pixelart.savePalette", new
        {
            name = "empty",
            colors = Array.Empty<string>(),
        });
        Assert.False(empty.Success);
    }

    // ---- helpers -------------------------------------------------------------

    private void WritePalette(string name, string content)
    {
        Directory.CreateDirectory(_palettesRoot);
        File.WriteAllText(Path.Combine(_palettesRoot, name), content);
    }

    private async Task<CommandResult> Dispatch(string id, object input)
        => await _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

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
