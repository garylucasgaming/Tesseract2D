using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.Gameplay;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 3b painting UX: viewport tool semantics (brush/eraser/rect/flood/
/// line/eyedropper/marquee + stamp copy/paste) and undo/redo coalescing.
/// One mouse stroke (press → drag → release) must be exactly one undo entry.
/// </summary>
public sealed class MapPaintToolsTests
{
    private const int TileValue = 11; // TileProperties[1] = 11 in the fixture.

    [Fact]
    public void BrushStrokeCoalescesIntoSingleUndoEntry()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;

        // One drag across three cells: press, two drags, release.
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 3, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 4, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 2);

        Assert.Equal(TileValue, map.GetGridValue(2, 2));
        Assert.Equal(TileValue, map.GetGridValue(3, 2));
        Assert.Equal(TileValue, map.GetGridValue(4, 2));

        // A single undo reverts the whole stroke (one coalesced entry).
        var undo = MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { }).Result;
        Assert.True(undo.Success, undo.Error);
        Assert.True(undo.Output.GetProperty("undone").GetBoolean());
        Assert.Equal(0, map.GetGridValue(2, 2));
        Assert.Equal(0, map.GetGridValue(3, 2));
        Assert.Equal(0, map.GetGridValue(4, 2));
        // The picker payload rides the undo output for listeners.
        Assert.Equal(0, undo.Output.GetProperty("picker").GetProperty("gridValues")[54].GetInt32());

        var redo = MapCommandsTests.Dispatch(harness.Dispatcher, "map.redo", new { }).Result;
        Assert.True(redo.Success, redo.Error);
        Assert.Equal(TileValue, map.GetGridValue(2, 2));
        Assert.Equal(TileValue, map.GetGridValue(3, 2));
        Assert.Equal(TileValue, map.GetGridValue(4, 2));
    }

    [Fact]
    public void SeparateStrokesProduceSeparateUndoEntries()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 3, 3);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 3, 3);

        MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { }).GetAwaiter().GetResult();
        Assert.Equal(0, map.GetGridValue(3, 3));
        Assert.Equal(TileValue, map.GetGridValue(2, 2));

        MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { }).GetAwaiter().GetResult();
        Assert.Equal(0, map.GetGridValue(2, 2));
    }

    [Fact]
    public void EraserClearsValueAndDataAndFlipsEraseActive()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        map.RebuildTileDataGrid();

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 4, 4);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 4);
        Assert.Equal(TileValue, map.GetGridValue(4, 4));
        Assert.NotNull(map.TileDataGrid[4, 4]);

        harness.Service.SetTool("eraser");
        var eraseResult = Apply(harness, MapViewportTool.Eraser, 1, MapStrokePhase.Press, 4, 4);
        Apply(harness, MapViewportTool.Eraser, 1, MapStrokePhase.Release, 4, 4);

        Assert.Equal(0, map.GetGridValue(4, 4));
        Assert.Null(map.TileDataGrid[4, 4]);
        // The 3a overlay's erase indication rides the picker payload.
        Assert.True(eraseResult.Picker.EraseActive);

        harness.Service.SetTool("brush");
        Assert.False(harness.Service.List().Picker.EraseActive);
    }

    [Fact]
    public void RectangleFillClampsToGridBounds()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap; // 25x19

        Apply(harness, MapViewportTool.RectangleFill, 1, MapStrokePhase.Press, 23, 17);
        // Drags never write; the release fills the dragged rect, clamped.
        Apply(harness, MapViewportTool.RectangleFill, 1, MapStrokePhase.Drag, 28, 18);
        var result = Apply(harness, MapViewportTool.RectangleFill, 1, MapStrokePhase.Release, 30, 20);

        Assert.Equal(TileValue, map.GetGridValue(23, 17));
        Assert.Equal(TileValue, map.GetGridValue(24, 18));
        Assert.Equal(0, map.GetGridValue(25, 17));
        Assert.Equal(0, map.GetGridValue(24, 19));
        Assert.True(result.Mutated);
    }

    [Fact]
    public void BrushStrokeMarksPaintedCellRenderDirty()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;

        // The fixture's setup (TileSize/TileSetPath setters) queued full-map
        // dirt of its own — consume that first so the stroke is what we assert.
        Assert.True(map.DrainRenderDirty(new List<MapCellRect>(), out var setupAllDirty));
        Assert.True(setupAllDirty);

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 4, 4);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 4);

        // Phase 6a chunked render caching: the paint path (Map.SetGridValue)
        // queues the painted cell so the runtime re-bakes only the chunks the
        // stroke touched. Raw cell rect; the render system expands per grid type.
        var drained = new List<MapCellRect>();
        Assert.True(map.DrainRenderDirty(drained, out var allDirty));
        Assert.False(allDirty);
        Assert.Contains(new MapCellRect(4, 4, 1, 1), drained);

        // Drained state does not re-fire (chunks rebuilt once per stroke).
        Assert.False(map.DrainRenderDirty(new List<MapCellRect>(), out _));
    }

    [Fact]
    public void LineToolFillsBresenhamPath()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;

        Apply(harness, MapViewportTool.Line, 1, MapStrokePhase.Press, 0, 0);
        Apply(harness, MapViewportTool.Line, 1, MapStrokePhase.Release, 4, 4);

        for (var i = 0; i <= 4; i++)
        {
            Assert.Equal(TileValue, map.GetGridValue(i, i));
        }

        Assert.Equal(0, map.GetGridValue(1, 0));
        Assert.Equal(0, map.GetGridValue(0, 1));
    }

    [Fact]
    public void BrushSizeFourClampsAtMapEdge()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap; // 25x19

        // Size 4 footprint at the bottom-right corner: offsets -1..+2, half
        // outside the grid — only the in-bounds part is painted, no throw.
        var result = Apply(harness, MapViewportTool.Brush, 4, MapStrokePhase.Press, 24, 18);
        Apply(harness, MapViewportTool.Brush, 4, MapStrokePhase.Release, 24, 18);
        Assert.True(result.Mutated);

        Assert.Equal(TileValue, map.GetGridValue(23, 17));
        Assert.Equal(TileValue, map.GetGridValue(24, 18));
        Assert.Equal(0, map.GetGridValue(22, 17));
        // Nothing crashed and nothing was written out of range: the grid dims
        // are unchanged and the neighbor just outside the footprint is empty.
        Assert.Equal(0, map.GetGridValue(0, 0));

        // Undo reverts exactly the clamped footprint.
        MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { }).GetAwaiter().GetResult();
        Assert.Equal(0, map.GetGridValue(24, 18));
        Assert.Equal(0, map.GetGridValue(23, 17));
    }

    [Fact]
    public void EyedropperSelectsTileFromCellValue()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        map.SetGridValue(3, 3, TileValue); // custom value bound to tile index 1

        var result = Apply(harness, MapViewportTool.Eyedropper, 1, MapStrokePhase.Press, 3, 3);

        Assert.Equal(1, result.Picker.SelectedTileIndex);
        Assert.Equal("11111111-1111-4111-8111-111111111111", result.Picker.SelectedRowId);
        Assert.False(result.Mutated);

        // An empty cell leaves the selection untouched.
        var before = result.Picker.SelectedTileIndex;
        var empty = Apply(harness, MapViewportTool.Eyedropper, 1, MapStrokePhase.Press, 0, 0);
        Assert.Equal(before, empty.Picker.SelectedTileIndex);
    }

    [Fact]
    public void ToolCommandsRoundTripAndRejectUnknownTool()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);

        var set = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tool.set", new { tool = "eraser" }).Result;
        Assert.True(set.Success, set.Error);
        Assert.Equal("Eraser", set.Output.GetProperty("tool").GetString());
        Assert.True(set.Output.GetProperty("eraseActive").GetBoolean());

        var size = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tool.brush", new { size = 3 }).Result;
        Assert.True(size.Success, size.Error);
        Assert.Equal(3, size.Output.GetProperty("brushSize").GetInt32());

        var invalid = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tool.set", new { tool = "hex" }).Result;
        Assert.False(invalid.Success);

        var badSize = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tool.brush", new { size = 9 }).Result;
        Assert.False(badSize.Success);
    }

    [Fact]
    public async Task SetValueCommandPushesUndoEntry()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;

        var write = await MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.tile.value.set", new { x = 6, y = 6, value = 3 });
        Assert.True(write.Success, write.Error);
        Assert.Equal(3, map.GetGridValue(6, 6));

        var undo = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { });
        Assert.True(undo.Success, undo.Error);
        Assert.Equal(0, map.GetGridValue(6, 6));
    }

    [Fact]
    public async Task UndoRedoOnEmptyStackAreNoOps()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);

        var undo = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { });
        Assert.True(undo.Success, undo.Error);
        Assert.False(undo.Output.GetProperty("undone").GetBoolean());

        var redo = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.redo", new { });
        Assert.True(redo.Success, redo.Error);
        Assert.False(redo.Output.GetProperty("undone").GetBoolean());
    }

    [Fact]
    public void RectToolRequiresSelectedTileOnlyOnRelease()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        // Unbind the row: selection stays "set" but with no row id.
        MapCommandsTests.Dispatch(harness.Dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = "" })
            .GetAwaiter().GetResult();

        // Press (and drags) never resolve a tile row...
        var press = Apply(harness, MapViewportTool.RectangleFill, 1, MapStrokePhase.Press, 1, 1);
        Assert.False(press.Mutated);

        // ...but the release fill does.
        Assert.Throws<InvalidOperationException>(() => Apply(
            harness, MapViewportTool.RectangleFill, 1, MapStrokePhase.Release, 2, 2));
    }

    [Fact]
    public void ToolsStayGatedWhenPaintModeIsOff()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        harness.Modes.Set("Translate");

        Assert.Throws<CommandBlockedException>(() => Apply(
            harness, MapViewportTool.Line, 1, MapStrokePhase.Press, 2, 2));
    }

    private static ViewportToolResult Apply(
        MapCommandsTests.MapHarness harness,
        MapViewportTool tool,
        int brushSize,
        MapStrokePhase phase,
        int x,
        int y)
        => harness.Service.ApplyViewportTool(new ViewportToolIntent(tool, brushSize, phase, x, y));

    /// <summary>Harness with the paint gate satisfied and an isolated undo stack.</summary>
    private static MapCommandsTests.MapHarness PaintHarness(MapCommandsTests.MapFixture fixture)
    {
        var harness = NoTileHarness(fixture);
        // The paint gate has two parts: the effective mode needs the author's
        // explicit "paint mode on" request plus the gate terms (the harness
        // already opened the Tilemap tool in Tile Paint mode, editor state).
        var requested = harness.Service.SetPaintMode(true);
        Assert.True(requested.PaintMode);
        var selected = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tile.select", new { tileIndex = 1 });
        selected.GetAwaiter().GetResult();
        return harness;
    }

    private static MapCommandsTests.MapHarness NoTileHarness(MapCommandsTests.MapFixture fixture)
    {
        var harness = MapCommandsTests.CreateHarness(fixture);
        // Isolated stack so test cases never share undo history through the
        // static MapUndoRoute fallback.
        harness.Service.UndoStackOverride = new UndoStack();
        return harness;
    }
}
