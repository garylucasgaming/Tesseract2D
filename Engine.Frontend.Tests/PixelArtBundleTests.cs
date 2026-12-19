using System.Text.RegularExpressions;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source/bundle contracts for the Phase 2 pixel-art tool: scoped selectors,
/// accessible controls, the approved pixelart command set, nearest-neighbor
/// canvas rules, and the core pixel tools present in the React source.
/// Batch 2 contracts cover the sheet-canvas editing model: the whole sheet is
/// composed from every cell (row-major), pointer edits map through sheet
/// space across cell boundaries, one gesture coalesces into one multi-cell
/// undo entry, and the cell boundary grid defaults to on.
/// Frontend tests are source-contract only; React is never mounted.
/// </summary>
public sealed class PixelArtBundleTests
{
    private static readonly string[] ScopedSelectors =
    {
        ".pixel-art-tool .pixel-art-toolbar",
        ".pixel-art-tool .pixel-art-layout",
        ".pixel-art-tool .pixel-art-canvas-wrap",
        ".pixel-art-tool .pixel-art-canvas",
        ".pixel-art-tool .pixel-art-tool-rail",
        ".pixel-art-tool .pixel-art-rail-spacer",
        ".pixel-art-tool .pixel-art-canvas-top",
        ".pixel-art-tool .pixel-art-panel",
        ".pixel-art-tool .pixel-art-panel-header",
        ".pixel-art-tool .pixel-art-panel-body",
        ".pixel-art-tool .pixel-art-input",
        ".pixel-art-tool .pixel-art-palette",
        ".pixel-art-tool .pixel-art-swatch",
        ".pixel-art-tool .pixel-art-swatch-remove",
        ".pixel-art-tool .pixel-art-color-add",
        ".pixel-art-tool .pixel-art-io",
        ".pixel-art-tool .pixel-art-io-row",
        ".pixel-art-tool .pixel-art-paste-input",
        ".pixel-art-tool .pixel-art-canvas-status",
        ".pixel-art-tool .pixel-art-cell-strip",
        ".pixel-art-tool .pixel-art-thumb",
        ".pixel-art-tool .pixel-art-preview",
        ".pixel-art-tool .pixel-art-validation-list",
        ".pixel-art-tool .pixel-art-checker",
        ".pixel-art-tool .pixel-art-mode-row",
        ".pixel-art-tool .pixel-art-map-controls",
        ".pixel-art-tool .pixel-art-tileset",
        ".pixel-art-tool .pixel-art-tile-item",
        ".pixel-art-tool .pixel-art-brush-row",
        ".pixel-art-tool .pixel-art-animations",
        ".pixel-art-tool .pixel-art-anim-list",
        ".pixel-art-tool .pixel-art-anim-item",
        ".pixel-art-tool .pixel-art-player-row",
        ".pixel-art-tool .pixel-art-anim-form",
        ".pixel-art-tool .pixel-art-frame-chip",
        ".pixel-art-tool .pixel-art-splitter",
        ".pixel-art-tool .pixel-art-clipboard-row",
        ".pixel-art-tool .pixel-art-anim-player",
        ".pixel-art-tool .pixel-art-anim-preview-wrap",
        ".pixel-art-tool .pixel-art-anim-preview",
        ".pixel-art-tool .pixel-art-context-overlay",
        ".pixel-art-tool .pixel-art-context-menu",
        ".pixel-art-tool .pixel-art-context-item",
        ".pixel-art-tool .pixel-art-thumb.pixel-art-stamp-armed",
        ".pixel-art-tool .pixel-art-stamp-cursor",
    };

    private static readonly string[] SourceClassTokens =
    {
        "pixel-art-tool",
        "pixel-art-toolbar",
        "pixel-art-canvas-wrap",
        "pixel-art-canvas",
        "pixel-art-tool-rail",
        "pixel-art-panel",
        "pixel-art-input",
        "pixel-art-palette",
        "pixel-art-swatch",
        "pixel-art-swatch-remove",
        "pixel-art-color-add",
        "pixel-art-cell-strip",
        "pixel-art-thumb",
        "pixel-art-preview",
        "pixel-art-validation-list",
        "pixel-art-checker",
        "pixel-art-mode-row",
        "pixel-art-map-controls",
        "pixel-art-tileset",
        "pixel-art-tile-item",
        "pixel-art-brush-row",
        "pixel-art-animations",
        "pixel-art-anim-list",
        "pixel-art-anim-item",
        "pixel-art-player-row",
        "pixel-art-anim-form",
        "pixel-art-frame-chip",
    };

    private static readonly string[] AccessibleLabels =
    {
        "Pixel Art",
        "Pixel art canvas",
        "Pixel tools",
        "Palette",
        "Palette import and export",
        "Lospec palette slug",
        "Import from Lospec",
        "Project palette file",
        "Import palette file",
        "Paste hex palette",
        "Import pasted hex",
        "Palette PNG path",
        "Import palette PNG",
        "Palette export name",
        "Save Palette",
        "Add to Palette",
        "Stage palette color",
        "Transparent (.)",
        "Remove palette token ",
        "Done editing palette token",
        "Pencil (B)",
        "Eraser (E)",
        "Eyedropper (I)",
        "Flood Fill (G)",
        "Line (L)",
        "Rect (U)",
        "Rect Selection (S)",
        "Pixel-perfect pencil corners",
        "Pixel grid overlay",
        "Cell boundary grid overlay",
        "Undo (Ctrl+Z)",
        "Redo (Ctrl+Y)",
        "Add cell",
        "1:1 preview",
        "Export Cell PNG",
        "Export Sheet Strip",
        "Validation errors",
        "Select pixel art document",
        "New document name",
        "Layer mode",
        "Cells layer mode",
        "Tilemap layer mode",
        "Tileset panel",
        "Tile bank",
        "Add tile from blank",
        "Add tile from current cell",
        "Select tile ",
        "Edit tile ",
        "Delete tile ",
        "Done editing tile",
        "Tile paint brush",
        "Flip brush X (X)",
        "Flip brush Y (Y)",
        "Rotate brush 90 (R)",
        "Tilemap cols",
        "Tilemap rows",
        "Make unique tile for placement",
        "Clear selected placement",
        "Export Tilemap PNG",
        "Export panel",
        "Animations panel",
        "New animation",
        "Animation clips",
        "Select animation ",
        "Edit animation ",
        "Delete animation ",
        "Animation preview player",
        "Play animation",
        "Pause animation",
        "Step animation previous",
        "Step animation next",
        "Animation playback fps",
        "Loop mode indicator",
        "Animation loop mode",
        "Onion skin",
        "Animation name",
        "Animation definition mode",
        "Range definition mode",
        "Frames definition mode",
        "Animation definition fps",
        "Animation frames",
        "Append current cell",
        "Move animation frame up ",
        "Move animation frame down ",
        "Remove animation frame ",
        "New animation definition",
        "Animation definition editor",
        "Animation preview frame",
        // Resizable splitters.
        "Resize tool rail",
        "Resize right column",
        // Selection clipboard rail buttons.
        "Selection clipboard",
        "Copy selection (Ctrl+C)",
        "Cut selection (Ctrl+X)",
        "Paste (Ctrl+V)",
        // Cell-strip right-click frame targets.
        "Cell frame actions",
        "Set as start frame",
        "Set as end frame",
        "Append to frames",
        "Remove from frames",
    };

    private static readonly string[] ApprovedCommandIds =
    {
        "pixelart.list",
        "pixelart.get",
        "pixelart.create",
        "pixelart.save",
        "pixelart.validate",
        "pixelart.exportPng",
        // Phase 5 agent-facing helpers: declared in the manifest and
        // registered on the backend host, but not driven by the editor UI.
        "pixelart.info",
        "pixelart.patchCell",
        "pixelart.patchTile",
        "pixelart.patchAnimation",
        "pixelart.patchPalette",
        "pixelart.renderPreview",
        "pixelart.validateFile",
        // Lospec-style palette import/export (backend-side text/HTTP parsing).
        "pixelart.listPalettes",
        "pixelart.importPalette",
        "pixelart.savePalette",
    };

    /// <summary>The commands the React editor source itself dispatches.</summary>
    private static readonly string[] UiCommandIds =
    {
        "pixelart.list",
        "pixelart.get",
        "pixelart.create",
        "pixelart.save",
        "pixelart.validate",
        "pixelart.exportPng",
        "pixelart.listPalettes",
        "pixelart.importPalette",
        "pixelart.savePalette",
    };

    /// <summary>The Phase 5 agent-helper ids, on top of the editor's six.</summary>
    private static readonly string[] AgentCommandIds =
    {
        "pixelart.info",
        "pixelart.patchCell",
        "pixelart.patchTile",
        "pixelart.patchAnimation",
        "pixelart.patchPalette",
        "pixelart.renderPreview",
        "pixelart.validateFile",
    };

    private static readonly string[] ForbiddenTokens =
    {
        "fetch(",
        "window.fs",
        "FileReader",
        "Editor.Backend",
    };

    [Fact]
    public void ShippedBundleContainsScopedPixelArtSelectors()
    {
        var bundle = ReadGeneratedBundle();
        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessiblePixelArtControls()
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
    public void PixelArtSourceUsesOnlyApprovedUiCommandsAndNoForbiddenAccess()
    {
        var source = ReadSource();
        // Command ids are the literals dispatched through sendCommand(...);
        // other quoted 'pixelart.*' strings (localStorage layout keys) are not
        // bridge commands.
        var ids = Regex.Matches(source, @"sendCommand\('(pixelart\.[A-Za-z.]+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(UiCommandIds.OrderBy(id => id, StringComparer.Ordinal), ids);
        foreach (var token in ForbiddenTokens)
        {
            Assert.DoesNotContain(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleUsesApprovedPixelArtCommands()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var source = ReadSource();
        var sourceIds = Regex.Matches(source, @"sendCommand\('(pixelart\.[A-Za-z.]+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(UiCommandIds.OrderBy(id => id, StringComparer.Ordinal), sourceIds);
        Assert.Contains("\"pixelart.save\"", bundle, StringComparison.Ordinal);
        Assert.Contains("\"pixelart.exportPng\"", bundle, StringComparison.Ordinal);
        foreach (var token in ForbiddenTokens)
        {
            Assert.DoesNotContain(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AgentHelperCommandsAreDeclaredInManifestAndBackend()
    {
        // Phase 5: the seven agent-facing ids ride the same manifest (and the
        // same files:read/files:write permission set) as the editor's six.
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "pixel-art", "tool.json"));
        Assert.Equal(
            AgentCommandIds.OrderBy(id => id, StringComparer.Ordinal),
            manifest.Commands.Where(id => AgentCommandIds.Contains(id)).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.Equal(ApprovedCommandIds.Length, manifest.Commands.Count);

        var commandSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "PixelArt", "PixelArtCommands.cs"));
        foreach (var id in AgentCommandIds)
        {
            Assert.Contains($"\"{id}\"", commandSource, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PixelArtSourceImplementsNearestNeighborCanvasAndCoreTools()
    {
        var source = ReadSource();

        // Nearest-neighbor only: never bilinear on pixel art.
        Assert.Contains("imageSmoothingEnabled = false", source, StringComparison.Ordinal);

        // Core pixel tools and ergonomics from the plan's Phase 2 list.
        Assert.Contains("linePoints", source, StringComparison.Ordinal);
        Assert.Contains("shapePoints", source, StringComparison.Ordinal);
        Assert.Contains("floodFill", source, StringComparison.Ordinal);
        Assert.Contains("pixelPerfectCleanup", source, StringComparison.Ordinal);
        Assert.Contains("regionTokens", source, StringComparison.Ordinal);
        Assert.Contains("flipTokens", source, StringComparison.Ordinal);
        Assert.Contains("rotateTokens", source, StringComparison.Ordinal);
        Assert.Contains("undoStack", source, StringComparison.Ordinal);
        Assert.Contains("redoStack", source, StringComparison.Ordinal);
        Assert.Contains("renderGridDataUrl", source, StringComparison.Ordinal);
        Assert.Contains("GRID_AUTO_HIDE_ZOOM", source, StringComparison.Ordinal);
        Assert.Contains("setPointerCapture", source, StringComparison.Ordinal);
        Assert.Contains("'image/png'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtSourceImplementsTilesetTilemapAndBrushShortcuts()
    {
        var source = ReadSource();

        // Phase 3 tileset & tilemap: transform math mirroring the backend
        // renderer, placement painting, and the brush flip/rotate shortcuts.
        Assert.Contains("transformTileRows", source, StringComparison.Ordinal);
        Assert.Contains("rotateRows90Clockwise", source, StringComparison.Ordinal);
        Assert.Contains("setTilePlacement", source, StringComparison.Ordinal);
        Assert.Contains("renderTilemapDataUrl", source, StringComparison.Ordinal);
        Assert.Contains("onTilemapPointerDown", source, StringComparison.Ordinal);
        Assert.Contains("tilemap-paint", source, StringComparison.Ordinal);
        Assert.Contains("tilemap-erase", source, StringComparison.Ordinal);

        // Layer mode switch (`activeLayerMode` is "cells" | "tilemap").
        Assert.Contains("activeLayerMode", source, StringComparison.Ordinal);
        Assert.Contains("'cells'", source, StringComparison.Ordinal);
        Assert.Contains("'tilemap'", source, StringComparison.Ordinal);

        // Tile actions.
        Assert.Contains("startTileEdit", source, StringComparison.Ordinal);
        Assert.Contains("addTile", source, StringComparison.Ordinal);
        Assert.Contains("deleteTile", source, StringComparison.Ordinal);
        Assert.Contains("makeUnique", source, StringComparison.Ordinal);
        Assert.Contains("uniqueTileId", source, StringComparison.Ordinal);
        Assert.Contains("resizeTilemap", source, StringComparison.Ordinal);

        // X / Y / R brush shortcuts and their state.
        Assert.Contains("setBrushFlipX", source, StringComparison.Ordinal);
        Assert.Contains("setBrushFlipY", source, StringComparison.Ordinal);
        Assert.Contains("setBrushRot90((value) => (value + 1) % 4)", source, StringComparison.Ordinal);

        // Undo entries cover tiles/tilemap and both snapshots of make-unique.
        Assert.Contains("kind: 'tile'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'tiles'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'tilemap'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'tilesAndTilemap'", source, StringComparison.Ordinal);

        // Null-preserving normalization: docs without tiles/tilemap stay without.
        Assert.Contains("normalizeTilemap", source, StringComparison.Ordinal);
        Assert.Contains("tiles: Array.isArray(raw?.tiles) ? raw.tiles.map(normalizeTile) : null", source, StringComparison.Ordinal);
        Assert.Contains("tilemap: normalizeTilemap(raw?.tilemap)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtSourceImplementsCellAnimationsAndLivePreview()
    {
        var source = ReadSource();

        // Definition expansion mirrors PixelGridRenderer.ExpandAnimation and
        // both modes exist with a clean range <-> frames conversion.
        Assert.Contains("expandAnimationFrames", source, StringComparison.Ordinal);
        Assert.Contains("framesAreContiguous", source, StringComparison.Ordinal);
        Assert.Contains("withAnimations", source, StringComparison.Ordinal);
        Assert.Contains("'range'", source, StringComparison.Ordinal);
        Assert.Contains("'frames'", source, StringComparison.Ordinal);

        // Loop modes with correct ping_pong/once playback handling.
        Assert.Contains("'ping_pong'", source, StringComparison.Ordinal);
        Assert.Contains("'once'", source, StringComparison.Ordinal);
        Assert.Contains("LOOP_MODES", source, StringComparison.Ordinal);

        // Live playback runs on requestAnimationFrame with fps timing and a
        // step-aware playhead.
        Assert.Contains("requestAnimationFrame", source, StringComparison.Ordinal);
        Assert.Contains("cancelAnimationFrame", source, StringComparison.Ordinal);
        Assert.Contains("stepPlayhead", source, StringComparison.Ordinal);
        Assert.Contains("stepAnimation", source, StringComparison.Ordinal);
        Assert.Contains("togglePlayback", source, StringComparison.Ordinal);

        // Onion skin overlay on the main canvas.
        Assert.Contains("onionSkin", source, StringComparison.Ordinal);
        Assert.Contains("setOnionSkin", source, StringComparison.Ordinal);

        // Animation edits push undo entries of the 'animations' kind.
        Assert.Contains("kind: 'animations'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtSourceImplementsResizableSplittersStampAndClipboard()
    {
        var source = ReadSource();

        // Resizable splitters: pointer-drag handles between the three columns,
        // widths persisted in localStorage; zoom is never auto-refit.
        Assert.Contains("pixel-art-splitter", source, StringComparison.Ordinal);
        Assert.Contains("pixelart.railWidth", source, StringComparison.Ordinal);
        Assert.Contains("pixelart.rightWidth", source, StringComparison.Ordinal);
        Assert.Contains("beginSplitDrag", source, StringComparison.Ordinal);
        Assert.Contains("MIN_RAIL_WIDTH", source, StringComparison.Ordinal);
        Assert.Contains("MIN_RIGHT_WIDTH", source, StringComparison.Ordinal);
        Assert.Contains("MIN_CENTER_WIDTH", source, StringComparison.Ordinal);

        // Tile stamping (cells mode): armed from the tileset, ghost preview,
        // one undo entry per stamp, Escape/right-click disarms.
        Assert.Contains("stampTileId", source, StringComparison.Ordinal);
        Assert.Contains("stampTileAt", source, StringComparison.Ordinal);
        Assert.Contains("stampGhost", source, StringComparison.Ordinal);
        Assert.Contains("Stamping tile '", source, StringComparison.Ordinal);
        Assert.Contains("pixel-art-stamp-armed", source, StringComparison.Ordinal);
        Assert.Contains("pixel-art-stamp-cursor", source, StringComparison.Ordinal);

        // Cell-strip right-click sets frame targets; the numeric start/end
        // inputs are gone from the definition editor.
        Assert.Contains("openStripMenu", source, StringComparison.Ordinal);
        Assert.Contains("setStripRangeFrame", source, StringComparison.Ordinal);
        Assert.Contains("stripAppendFrame", source, StringComparison.Ordinal);
        Assert.Contains("stripRemoveFrame", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Animation start cell", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Animation end cell", source, StringComparison.Ordinal);

        // Strictly integer fps: clip conversions round, the slider and the
        // number input step by 1, playback uses the integer directly.
        Assert.Contains("Math.max(1, Math.round(1000 / frameMs))", source, StringComparison.Ordinal);
        Assert.Contains("Math.max(1, Math.round(playbackFps))", source, StringComparison.Ordinal);
        Assert.DoesNotContain("step=\"0.5\"", source, StringComparison.Ordinal);
        Assert.Contains("step=\"1\"", source, StringComparison.Ordinal);

        // Clipboard: cut = copy + clear (one undo entry); paste stamps at the
        // selection top-left, else the hovered cell's top-left.
        Assert.Contains("cutSelection", source, StringComparison.Ordinal);
        Assert.Contains("hasClipboard", source, StringComparison.Ordinal);
        Assert.Contains("hovered cell top-left (no selection)", source, StringComparison.Ordinal);

        // Bigger playback preview built into the Animations panel at an
        // integer zoom, controls directly beneath it.
        Assert.Contains("pixel-art-anim-player", source, StringComparison.Ordinal);
        Assert.Contains("pixel-art-anim-preview", source, StringComparison.Ordinal);
        Assert.Contains("animPreviewZoom", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtSourceImplementsStagedPaletteAndRailLayout()
    {
        var source = ReadSource();

        // Staged add flow: the color picker only stages; the button commits
        // the next free ASCII token (and is disabled when the alphabet runs out).
        Assert.Contains("paletteStageColor", source, StringComparison.Ordinal);
        Assert.Contains("commitPaletteColor", source, StringComparison.Ordinal);
        Assert.Contains("paletteAlphabetExhausted", source, StringComparison.Ordinal);

        // Double-click live token editing: the token count never changes.
        Assert.Contains("beginPaletteEdit", source, StringComparison.Ordinal);
        Assert.Contains("liveEditPaletteToken", source, StringComparison.Ordinal);
        Assert.Contains("setPaletteEditToken", source, StringComparison.Ordinal);

        // Removal is client-guarded against tokens still used by cells/tiles.
        Assert.Contains("removePaletteToken", source, StringComparison.Ordinal);

        // Three-column workspace: vertical tool rail + paneled right column.
        Assert.Contains("pixel-art-tool-rail", source, StringComparison.Ordinal);
        Assert.Contains("pixel-art-panel", source, StringComparison.Ordinal);
        Assert.Contains("pixel-art-canvas-top", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtSourceImplementsPaletteImportExportAndLeanLayout()
    {
        var source = ReadSource();

        // Lospec-style import/export: all three bridge commands dispatched from
        // the component; pasted text parses client-side.
        Assert.Contains("parsePaletteText", source, StringComparison.Ordinal);
        Assert.Contains("applyImportedColors", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('pixelart.listPalettes')", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('pixelart.importPalette'", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('pixelart.savePalette'", source, StringComparison.Ordinal);

        // Import merging: duplicates skipped, free ASCII tokens in order,
        // transparent token untouched, and the status line reports counts.
        Assert.Contains("no free tokens", source, StringComparison.Ordinal);
        Assert.Contains("Imported ", source, StringComparison.Ordinal);
        Assert.Contains("freePaletteTokenFromUsed", source, StringComparison.Ordinal);

        // Export: non-transparent colors in token order, name defaults to the
        // document name.
        Assert.Contains("paletteExportName", source, StringComparison.Ordinal);
        Assert.Contains("Saved palette to ", source, StringComparison.Ordinal);

        // Fat footer is gone: the last-action status lives on the canvas
        // status line (transient) and the doc count sits in the DOCUMENT row.
        Assert.DoesNotContain("panel-footer", source, StringComparison.Ordinal);
        Assert.Contains("pixel-art-canvas-status", source, StringComparison.Ordinal);
        Assert.Contains("{docs.length} DOC(S)", source, StringComparison.Ordinal);
        Assert.Contains("window.setTimeout", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtSourceImplementsSheetCanvasEditingModel()
    {
        var source = ReadSource();

        // Sheet compose: the whole sheet is stitched from the per-cell token
        // grids (ids row-major over the doc's cols) and cells-mode editing
        // runs on that stitched surface, not one cell at a time.
        Assert.Contains("stitchSheet", source, StringComparison.Ordinal);
        Assert.Contains("extractCellRows", source, StringComparison.Ordinal);
        Assert.Contains("sheetCols", source, StringComparison.Ordinal);
        Assert.Contains("editingSheet", source, StringComparison.Ordinal);
        Assert.Contains("sheetUndoCells", source, StringComparison.Ordinal);

        // Cross-cell pointer mapping: sheet pixels map to a cell id through
        // the grid (row * cols + col), for tools, preview and onion skin.
        Assert.Contains("row * sheetCols + col", source, StringComparison.Ordinal);
        Assert.Contains("(onionBaseCell.id % sheetCols) * cellWidth", source, StringComparison.Ordinal);

        // Coalesced undo: one stroke/gesture = one multi-cell 'sheet' entry
        // holding before/after snapshots of every touched cell (the
        // tiles/tilemap/animations kinds stay intact).
        Assert.Contains("kind: 'sheet'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'tile'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'tiles'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'tilemap'", source, StringComparison.Ordinal);
        Assert.Contains("kind: 'animations'", source, StringComparison.Ordinal);

        // Cell boundary grid: its own always-available toggle, on by default;
        // the pixel grid toggle keeps the per-pixel 1px overlay with its
        // existing auto-hide.
        Assert.Contains("[showCellGrid, setShowCellGrid] = useState(true)", source, StringComparison.Ordinal);
        Assert.Contains("Cell boundary grid overlay", source, StringComparison.Ordinal);
        Assert.Contains("Pixel grid overlay", source, StringComparison.Ordinal);
        Assert.Contains("GRID_AUTO_HIDE_ZOOM", source, StringComparison.Ordinal);

        // Default zoom fits the whole sheet into the viewport (integer ≥ 1).
        Assert.Contains("Math.min(viewportWidth / width, viewportHeight / height)", source, StringComparison.Ordinal);

        // Sheet status line: sheet dims, cell size, grid, cursor cell + px,
        // zoom.
        Assert.Contains("sheet · cell", source, StringComparison.Ordinal);
        Assert.Contains("cursor cell (", source, StringComparison.Ordinal);

        // The cell strip is a picker; no separate active-cell editing.
        Assert.DoesNotContain("cell #", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PixelArtIdIsRoutedManifestedAndPermanentlyAddressable()
    {
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));
        Assert.Contains("import PixelArtTool from './PixelArtTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("'pixel-art': PixelArtTool", hostSource, StringComparison.Ordinal);
        Assert.Contains("get('id')", hostSource, StringComparison.Ordinal);

        var toolDirectory = Path.Combine(BuiltInDirectory, "pixel-art");
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(toolDirectory, "tool.json"));
        Assert.Equal("pixel-art", manifest.Id);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal("Pixel Art", manifest.Title);
        Assert.Equal(ApprovedCommandIds.OrderBy(id => id, StringComparer.Ordinal), manifest.Commands.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.Contains("ProjectFilesChanged", manifest.Events);
        Assert.Contains("files:read", manifest.Permissions);
        Assert.Contains("files:write", manifest.Permissions);
        Assert.Equal("center", manifest.Dock);
        Assert.False(manifest.DefaultVisible);
        Assert.Equal("Window/Pixel Art", manifest.Menu);
        Assert.Equal(new WindowGeometryDto(0, 0, 1000, 640), manifest.DefaultGeometry);

        var readme = File.ReadAllText(Path.Combine(toolDirectory, "README.md"));
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        foreach (var id in ApprovedCommandIds)
        {
            Assert.Contains(id, readme, StringComparison.Ordinal);
        }

        Assert.Contains("ProjectFilesChanged", readme, StringComparison.Ordinal);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PixelArtManifestAndBackendHostDeclareTheApprovedCommandSet()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            BuiltInDirectory, "pixel-art", "tool.json"));
        Assert.Equal(
            ApprovedCommandIds.OrderBy(id => id, StringComparer.Ordinal),
            manifest.Commands.OrderBy(id => id, StringComparer.Ordinal).ToArray());

        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "Host", "EditorBackendHost.cs"));
        Assert.Contains("PixelArtCommands.Register", hostSource, StringComparison.Ordinal);

        var commandSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "PixelArt", "PixelArtCommands.cs"));
        foreach (var id in ApprovedCommandIds)
        {
            Assert.Contains($"\"{id}\"", commandSource, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PixelArtStylesAreScopedToTheToolId()
    {
        var styles = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));
        var blockStart = styles.IndexOf("/* PixelArt tool window", StringComparison.Ordinal);
        Assert.True(blockStart >= 0, "Missing PixelArt styles block.");
        var blockEnd = styles.IndexOf(".hierarchy-tool .tree-row.active", blockStart, StringComparison.Ordinal);
        Assert.True(blockEnd > blockStart, "Unterminated PixelArt styles block.");
        var block = styles.Substring(blockStart, blockEnd - blockStart);

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, block, StringComparison.Ordinal);
        }

        // Every rule in the block must be scoped under the stable tool id —
        // either the tool root itself (`.pixel-art-tool`, `.pixel-art-tool.foo`,
        // `.pixel-art-tool:hover`) or a descendant (`.pixel-art-tool .x`).
        var unscoped = Regex.Matches(block, @"(?m)^\s*(\.[a-z][^\{,]*)\s*[,{]")
            .Select(match => match.Groups[1].Value.Trim())
            .Where(selector =>
                !selector.StartsWith(".pixel-art-tool ", StringComparison.Ordinal) &&
                !selector.StartsWith(".pixel-art-tool.", StringComparison.Ordinal) &&
                !selector.StartsWith(".pixel-art-tool:", StringComparison.Ordinal) &&
                !selector.Equals(".pixel-art-tool", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(unscoped);
    }

    [Fact]
    public void PixelArtIsListedInBuiltInToolManifestTests()
    {
        var manifestTests = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend.Tests", "BuiltInToolManifestTests.cs"));
        Assert.Contains("\"pixel-art\"", manifestTests, StringComparison.Ordinal);
        Assert.Contains("[InlineData(\"pixel-art\")]", manifestTests, StringComparison.Ordinal);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string ReadSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "PixelArtTool.jsx"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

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

    private static string BuiltInDirectory => Path.Combine(RepositoryRoot, "Engine.Frontend", "tools", "builtins");
}
