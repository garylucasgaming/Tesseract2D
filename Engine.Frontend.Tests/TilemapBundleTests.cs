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
    public void TilemapSourceUsesTileTypeLabelsWithoutGridPaintInputs()
    {
        var source = ReadTilemapSource();

        Assert.Contains("<span>Tile Type</span>", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Tile Type\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Tile database row", source, StringComparison.Ordinal);
        Assert.DoesNotContain("<span>Cell X", source, StringComparison.Ordinal);
        Assert.DoesNotContain("<span>Cell Y", source, StringComparison.Ordinal);
        // The manual "Paint grid cell" surface was removed; painting happens in the
        // viewport through the internal MapToolService.Paint route.
        Assert.DoesNotContain("Paint grid cell", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Grid Column", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Grid Row", source, StringComparison.Ordinal);
        Assert.DoesNotContain("paintCell", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceUsesCleanTileCommands()
    {
        var source = ReadTilemapSource();
        var bindBody = SliceBetween(source, "const bindTile =", "const commitTileValue =");
        var valueBody = SliceBetween(source, "const commitTileValue =", "const togglePaintMode =");
        var modeBody = SliceBetween(source, "const togglePaintMode =", "const maps =");
        var selfSources = SliceBetween(source, "const SELF_SOURCES =", "const TEXTURE_DATA_URL_PREFIX");

        Assert.Contains("map.tile.type.set", bindBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.size", bindBody, StringComparison.Ordinal);
        Assert.Contains("map.tile.custom-value.set", valueBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.value.set", valueBody, StringComparison.Ordinal);
        Assert.Contains("map.paint.mode.set", modeBody, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.paint", source, StringComparison.Ordinal);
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
    public void TilemapSourceHasPhase3cRowDataAndTagEditors()
    {
        var source = ReadTilemapSource();
        var selfSources = SliceBetween(source, "const SELF_SOURCES =", "const TEXTURE_DATA_URL_PREFIX");

        // Phase 3c per-tile-type row defaults flow through the backend journal.
        // The per-cell data editor was removed (painting + row defaults cover it);
        // the backend map.tile.data.* commands remain for other callers.
        Assert.Contains("map.tile.row-data.set", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Row tags\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Row has collider\"", source, StringComparison.Ordinal);
        // Auto-push: selects/checkboxes commit on change; the tags input
        // commits on blur/Enter — there is no Apply button.
        Assert.Contains("onBlur={() => pushRowData({ tags: rowTags })}", source, StringComparison.Ordinal);
        // The tag palette rides the picker and feeds the datalist autocomplete.
        Assert.Contains("list=\"tile-tag-palette\"", source, StringComparison.Ordinal);
        Assert.Contains("picker?.tagPalette", source, StringComparison.Ordinal);
        Assert.Contains("map.tile.row-data.set", selfSources, StringComparison.Ordinal);
        // The removed per-cell editor must not resurface.
        Assert.DoesNotContain("map.tile.data.get", source, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.data.set", source, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"Cell data\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"Cell has collider\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Apply cell data", source, StringComparison.Ordinal);
        // The frozen per-cell surfaces stay absent; cells come from explicit
        // x/y inputs, not painted-grid column labels.
        Assert.DoesNotContain("<span>Cell X", source, StringComparison.Ordinal);
        Assert.DoesNotContain("map.tile.value.set", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourcePrefillsRowDefaultsAndTileTypeEnums()
    {
        var source = ReadTilemapSource();

        Assert.Contains("nextPicker.selectedRowData", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Row tile type\"", source, StringComparison.Ordinal);
        // TileType is plain data (Water/Air/Grass/Stone); Phase 6 owns consumers.
        Assert.Contains("const TILE_TYPES = ['Water', 'Air', 'Grass', 'Stone']", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceHasGridTypeSelectorWithWarning()
    {        var source = ReadTilemapSource();

        Assert.Contains("aria-label=\"Grid type\"", source, StringComparison.Ordinal);
        Assert.Contains("map.gridType.set", source, StringComparison.Ordinal);
        Assert.Contains("<option value=\"DualGrid\">", source, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Isometric\">", source, StringComparison.Ordinal);
        // Changing the type keeps the W×H grid data; the tool must warn that
        // visuals and picking shift while a non-Square type is active.
        Assert.Contains("tilemap-grid-warning", source, StringComparison.Ordinal);
        Assert.Contains("visuals and viewport picking use the new projection", source, StringComparison.Ordinal);
    }

    // --- Phase 4b smart tiling ---------------------------------------------------

    [Fact]
    public void TilemapSourceHasSmartTilingSectionWithRulesetLifecycle()
    {
        var source = ReadTilemapSource();
        var section = SliceBetween(source, "aria-label=\"Smart tiling\"", "aria-label=\"Ruleset overrides\"");

        // Lifecycle: get rides the event refresh; create/load/set/save surface
        // as buttons around the path/name inputs.
        Assert.Contains("map.ruleset.create", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.load", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.set", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.save", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.get", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Ruleset path\"", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Load ruleset\"", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Bind ruleset\"", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Save ruleset\"", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Create ruleset\"", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Ruleset status\"", section, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceEditsFamiliesWithTemplateRegionPicking()
    {
        var source = ReadTilemapSource();
        var section = SliceBetween(source, "aria-label=\"Smart tiling\"", "aria-label=\"Ruleset overrides\"");

        Assert.Contains("map.ruleset.family.add", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.family.update", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.family.remove", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Family match mode\"", section, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Dir4\">", section, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Dir8\">", section, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Dual\">", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Template columns\"", section, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Template rows\"", section, StringComparison.Ordinal);
        // Region picking arms a two-corner drag-select on the tilesheet preview.
        Assert.Contains("aria-label=\"Pick template region\"", section, StringComparison.Ordinal);
        Assert.Contains("beginSheetPick", source, StringComparison.Ordinal);
        Assert.Contains("onMouseDown={(event) => beginSheetPick(index, event)}", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.family.update", SliceBetween(
            source,
            "const beginSheetPick =",
            "const setOverride ="), StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceFiltersDir8OverrideCornersWithTheStandardRule()
    {
        var source = ReadTilemapSource();
        var helper = SliceBetween(source, "function overrideMask(", "return mask;\n}");

        // The client-side mask build mirrors TileRulesetResolver.CanonicalNeighborMask:
        // a dir8 corner bit only survives when both adjacent edges are checked;
        // dual reinterprets the four checkboxes as the logical corners.
        Assert.Contains("mode === 'Dual'", helper, StringComparison.Ordinal);
        Assert.Contains("mode === 'Dir8'", helper, StringComparison.Ordinal);
        Assert.Contains("edges.ne && edges.n && edges.e", helper, StringComparison.Ordinal);
        Assert.Contains("edges.se && edges.s && edges.e", helper, StringComparison.Ordinal);
        Assert.Contains("edges.sw && edges.s && edges.w", helper, StringComparison.Ordinal);
        Assert.Contains("edges.nw && edges.n && edges.w", helper, StringComparison.Ordinal);
        // The UI disables invalid corner boxes with a hint.
        var section = SliceBetween(source, "aria-label=\"Ruleset overrides\"", "aria-label=\"Slot preview\"");
        Assert.Contains("both of its adjacent edges", section, StringComparison.Ordinal);
        Assert.Contains("disabled={busy || !corner.allowed}", section, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.family.override.set", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.family.override.remove", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourcePreviewsWhichSheetTileServesWhichNeighborConfig()
    {
        var source = ReadTilemapSource();
        var preview = SliceBetween(source, "function previewSlots(", "// Canonical neighbor mask");

        // dir4/dual preview all 16 slots; dir8 previews the full 47-slot table
        // (mirrored from TileRulesetResolver's inverse table).
        Assert.Contains("DIR8_SLOT_MASKS", preview, StringComparison.Ordinal);
        Assert.Contains("length: 16", preview, StringComparison.Ordinal);
        Assert.Contains("function dir8SlotMasks(", source, StringComparison.Ordinal);
        Assert.Contains("function slotSheetIndex(", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Slot preview\"", source, StringComparison.Ordinal);
        Assert.Contains("Slot ${slot} preview", source, StringComparison.Ordinal);
        // Dual slot 0 (all four corners empty) draws nothing, matching the renderer.
        Assert.Contains("matchMode === 'Dual' && slot === 0", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TilemapSourceEditsWeightedRandomVariants()
    {
        var source = ReadTilemapSource();

        Assert.Contains("map.ruleset.family.variant.set", source, StringComparison.Ordinal);
        Assert.Contains("map.ruleset.family.variant.remove", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Variant sheet tile\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Variant weight\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Set variant\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Pick variant tile\"", source, StringComparison.Ordinal);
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
    public void TilemapAnimationEditorWiresRulesetAnimationCommands()
    {
        // Phase 5 animated tiles: the tile value editor gains a frame sequence
        // picker (click sheet tiles to append, reorder/remove), fps + loop
        // inputs and an inline animated preview; writes go through the
        // map.ruleset.animation.* commands and read back from map.ruleset.get.
        var source = ReadTilemapSource();

        Assert.Contains("'map.ruleset.animation.set'", source, StringComparison.Ordinal);
        Assert.Contains("'map.ruleset.animation.remove'", source, StringComparison.Ordinal);
        Assert.Contains("'Animate this tile'", source, StringComparison.Ordinal);
        Assert.Contains("sheetTileIndex: selectedTileIndex", source, StringComparison.Ordinal);
        Assert.Contains("frames: animFrames", source, StringComparison.Ordinal);
        Assert.Contains("fps: numberValue(animFps, 8)", source, StringComparison.Ordinal);
        Assert.Contains("loop: animLoop", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Animated tile preview\"", source, StringComparison.Ordinal);
        Assert.Contains("'Pick frames: click tiles to append'", source, StringComparison.Ordinal);
        Assert.Contains("aria-label={`Move frame ${frameIndex} left`}", source, StringComparison.Ordinal);
        // The preview steps through the pending sequence with a JS interval.
        Assert.Contains("setInterval(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleKeepsTilemapSemantics()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("Tile Type", bundle, StringComparison.Ordinal);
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

    // Normalize line endings so newline-sensitive slices survive CRLF/LF churn in the JSX.
    private static string ReadTilemapSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "TilemapTool.jsx")).Replace("\r\n", "\n");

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
