using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React tilemap artifact and the native viewport paint boundary.
/// The picker is a control surface: it must send approved commands and expose scoped,
/// accessible controls in the generated bundle.
/// </summary>
public sealed class TilemapBundleTests
{
    private static readonly string[] ScopedSelectors =
    {
        ".tilemap-tool .tile-picker",
        ".tilemap-tool .tilesheet-preview",
        ".tilemap-tool .tile-database-select",
        ".tilemap-tool .tile-value-editor",
        ".tilemap-tool .paint-mode-indicator",
        ".tilemap-tool .tilemap-error",
    };

    private static readonly string[] CommandIds =
    {
        "map.list",
        "map.paint.mode.set",
        "map.select",
        "map.tile.custom-value.set",
        "map.tile.paint",
        "map.tile.select",
        "map.tile.size",
        "map.tile.type.set",
    };

    private static readonly string[] AccessibleLabels =
    {
        "Tilemap",
        "Select map",
        "Tile Type",
        "Select tile",
        "Tile value",
        "Grid Column",
        "Grid Row",
        "Paint mode",
        "Apply tile size",
    };

    [Fact]
    public void ShippedBundleContainsScopedTilemapSelectors()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessibleTilemapControls()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("aria-label", bundle, StringComparison.Ordinal);
        Assert.Contains("role:\"alert\"", bundle, StringComparison.Ordinal);
        foreach (var label in AccessibleLabels)
        {
            Assert.Contains(label, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRoutesStableTilemapIdAndUsesOnlyMapCommands()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "ToolHost.jsx"));

        Assert.Contains("import TilemapTool from './TilemapTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("tilemap: TilemapTool", hostSource, StringComparison.Ordinal);
        foreach (var commandId in CommandIds)
        {
            Assert.Contains($"\"{commandId}\"", bundle, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("map.save", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleUsesPickerTextureDataUrlForTilesheetPreview()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var source = ReadTilemapSource();

        Assert.Contains("textureDataUrl", bundle, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", source, StringComparison.Ordinal);
        Assert.Contains("picker?.textureDataUrl", source, StringComparison.Ordinal);
        Assert.DoesNotContain("picker?.texturePath", source, StringComparison.Ordinal);
        Assert.Contains("data-tilesheet-source", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PickerReadUsesMapListAndMapSelectWithoutMutatingCommand()
    {
        var source = ReadTilemapSource();
        var readPickerBody = SliceBetween(source, "const readPicker =", "const refresh =");
        var refreshBody = SliceBetween(source, "const refresh =", "useEffect(() =>");

        Assert.Contains("dto?.picker", readPickerBody, StringComparison.Ordinal);
        Assert.DoesNotContain("sendCommand", readPickerBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.size", readPickerBody, StringComparison.Ordinal);
        Assert.Contains("sendCommand('map.list')", refreshBody, StringComparison.Ordinal);
        Assert.Contains("sendCommand('map.select'", refreshBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.size", refreshBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapToolDeclaresReactViewConfig()
    {
        var viewsPath = Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "tools",
            "builtins",
            "tilemap",
            "views.json");

        Assert.True(File.Exists(viewsPath), $"Missing tilemap view config: {viewsPath}");
        var views = File.ReadAllText(viewsPath);
        Assert.Contains("\"kind\"", views, StringComparison.Ordinal);
        Assert.Contains("\"source\"", views, StringComparison.Ordinal);
        Assert.Contains("\"refreshOn\"", views, StringComparison.Ordinal);
        Assert.Contains("MapTileChanged", views, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceUsesTileTypeAndColumnRowLabels()
    {
        var source = ReadTilemapSource();

        Assert.Contains("<span>Tile Type</span>", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Tile Type\"", source, StringComparison.Ordinal);
        Assert.Contains("<span>Grid Column</span>", source, StringComparison.Ordinal);
        Assert.Contains("<span>Grid Row</span>", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Tile database row", source, StringComparison.Ordinal);
        Assert.DoesNotContain("<span>Cell X", source, StringComparison.Ordinal);
        Assert.DoesNotContain("<span>Cell Y", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceUsesCleanTileCommands()
    {
        var source = ReadTilemapSource();
        var bindBody = SliceBetween(source, "const bindTile =", "const commitTileValue =");
        var valueBody = SliceBetween(source, "const commitTileValue =", "const togglePaintMode =");
        var modeBody = SliceBetween(source, "const togglePaintMode =", "const paintCell =");
        var paintBody = SliceBetween(source, "const paintCell =", "const maps =");
        var selfSources = SliceBetween(source, "const SELF_SOURCES =", "const TEXTURE_DATA_URL_PREFIX");

        Assert.Contains("map.tile.type.set", bindBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.size", bindBody, StringComparison.Ordinal);
        Assert.Contains("map.tile.custom-value.set", valueBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.value.set", valueBody, StringComparison.Ordinal);
        Assert.Contains("map.paint.mode.set", modeBody, StringComparison.Ordinal);
        Assert.Contains("map.tile.paint", paintBody, StringComparison.Ordinal);
        Assert.Contains("map.paint.mode.set", selfSources, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.value.set", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapPreviewOverlayShowsSelectedTileCustomValue()
    {
        var source = ReadTilemapSource();
        var tileButtonBody = SliceBetween(source, "className={index === selectedTileIndex", "</button>");

        Assert.Contains("const selectedValue =", source, StringComparison.Ordinal);
        Assert.Contains("picker?.values", source, StringComparison.Ordinal);
        Assert.Contains("tile-value-overlay", tileButtonBody, StringComparison.Ordinal);
        Assert.Contains("selectedValue", tileButtonBody, StringComparison.Ordinal);
        Assert.DoesNotContain(">\n              {index}\n            </button>", tileButtonBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceHasRealPaintModeToggle()
    {
        var source = ReadTilemapSource();

        Assert.Contains("const [paintMode, setPaintMode] = useState(false)", source, StringComparison.Ordinal);
        Assert.Contains("aria-pressed={paintMode}", source, StringComparison.Ordinal);
        Assert.Contains("Enable paint mode", source, StringComparison.Ordinal);
        Assert.Contains("Disable paint mode", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Paint selected tile", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapCellClickSelectsWithoutBinding()
    {
        var source = ReadTilemapSource();
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var selectBody = SliceBetween(source, "const selectTile =", "const commitTileValue =");
        var tileButtonBody = SliceBetween(source, "className={index === selectedTileIndex", "</button>");

        Assert.Contains("map.tile.select", selectBody, StringComparison.Ordinal);
        Assert.Contains("onClick={() => selectTile(index)}", tileButtonBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.type.set", tileButtonBody, StringComparison.Ordinal);
        Assert.Contains("map.tile.select", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapDropdownUsesPickerSelectedRow()
    {
        var source = ReadTilemapSource();
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var tileTypeSelectBody = SliceBetween(source, "aria-label=\"Tile Type\"", "</select>");
        var bindBody = SliceBetween(source, "const bindTile =", "const selectTile =");

        Assert.Contains("value={selectedRowId}", tileTypeSelectBody, StringComparison.Ordinal);
        Assert.Contains("event.target.value", tileTypeSelectBody, StringComparison.Ordinal);
        Assert.Contains("map.tile.type.set", bindBody, StringComparison.Ordinal);
        Assert.Contains("selectedRowId", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapValueInputUsesSelectedTileValue()
    {
        var source = ReadTilemapSource();
        var readPickerBody = SliceBetween(source, "const readPicker =", "const refresh =");

        Assert.Contains("nextPicker.values?.[nextTileIndex]", readPickerBody, StringComparison.Ordinal);
        Assert.Contains("setValue(", readPickerBody, StringComparison.Ordinal);
        Assert.Contains("numberValue(picker?.values?.[selectedTileIndex], selectedTileIndex)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleKeepsTilemapSemantics()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("Tile Type", bundle, StringComparison.Ordinal);
        Assert.Contains("Grid Column", bundle, StringComparison.Ordinal);
        Assert.Contains("Grid Row", bundle, StringComparison.Ordinal);
        Assert.Contains("tile-value-overlay", bundle, StringComparison.Ordinal);
        Assert.Contains("map.paint.mode.set", bundle, StringComparison.Ordinal);
        Assert.DoesNotContain("Tile database row", bundle, StringComparison.Ordinal);
        Assert.DoesNotContain("Cell X", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeViewportPaintRoutesCellCoordinatesAsMapPaintCommand()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = new ViewportTilePaintController(
            sent.Add,
            tileSize: 16,
            scale: 2,
            originX: 8,
            originY: 4,
            columns: 10,
            rows: 8);
        controller.SetPaintMode(true);

        // Cell (2,1) is 32x32 pixels on screen; click near its centre.
        Assert.True(controller.TryPaint(8 + 2 * 32 + 5, 4 + 1 * 32 + 3));

        var request = Assert.Single(sent);
        Assert.Equal("map.tile.paint", request.CommandId);
        Assert.Equal(2, request.X);
        Assert.Equal(1, request.Y);
    }

    [Fact]
    public void NativeViewportPaintIgnoresOutOfBoundsAndNegativeClicks()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = new ViewportTilePaintController(
            sent.Add,
            tileSize: 16,
            scale: 2,
            originX: 8,
            originY: 4,
            columns: 2,
            rows: 2);
        controller.SetPaintMode(true);

        Assert.False(controller.TryPaint(8 + 2 * 32, 4));
        Assert.False(controller.TryPaint(7, 40));
        Assert.False(controller.TryPaint(40, 3));
        Assert.Empty(sent);
    }

    [Fact]
    public void NativeViewportPaintIgnoresClicksWhenPaintModeDisabled()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = new ViewportTilePaintController(
            sent.Add,
            tileSize: 16,
            scale: 2,
            originX: 8,
            originY: 4,
            columns: 10,
            rows: 8);

        Assert.False(controller.Enabled);
        Assert.False(controller.TryPaint(8 + 2 * 32 + 5, 4 + 1 * 32 + 3));
        Assert.Empty(sent);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

    private static string ReadTilemapSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "TilemapTool.jsx"));

    private static string SliceBetween(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Missing '{start}' in TilemapTool.jsx.");
        var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to > from, $"Missing '{end}' in TilemapTool.jsx.");
        return source.Substring(from, to - from);
    }

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
