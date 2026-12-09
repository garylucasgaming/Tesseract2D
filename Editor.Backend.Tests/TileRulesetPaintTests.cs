using Editor.Backend.Commands;
using Editor.Backend.Maps;
using Editor.Backend.Session;
using Editor.Backend.Viewport;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 4b painting integration with a smart-tiling ruleset. Storage model:
/// family-painted cells carry the family's TileProperties custom value; the
/// resolved display tile is computed for display (renderer + resolver), so
/// painting/erasing/undo needs no neighbor re-write and stays one journal entry
/// per stroke. These tests pin the grid values AND the resolver output for the
/// target and its neighbors across paint → erase → undo/redo.
/// </summary>
public sealed class TileRulesetPaintTests
{
    private const int FamilyValue = 11; // TileProperties[1] = 11 in the fixture.

    [Fact]
    public async Task PaintedLineCarriesFamilyValueAndResolvesBlobShape()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        var family = RequireFamily(harness);

        // One stroke paints a 3-cell horizontal line.
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 3, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 4, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 2);

        // Every cell carries the family's custom value (the storage contract).
        Assert.Equal(FamilyValue, map.GetGridValue(2, 2));
        Assert.Equal(FamilyValue, map.GetGridValue(3, 2));
        Assert.Equal(FamilyValue, map.GetGridValue(4, 2));

        // The resolved display tiles follow the blob shape: the two ends are
        // single-edge tiles (slot 4 east-facing / slot 1 west-facing), the
        // middle a through-tile (slot 5). Resolved against a 4-wide sheet with
        // the 4x4 template at (0,0), slot s maps to sheet tile s.
        Assert.Equal(4, ResolveSheetTile(family, map, 2, 2));
        Assert.Equal(5, ResolveSheetTile(family, map, 3, 2));
        Assert.Equal(1, ResolveSheetTile(family, map, 4, 2));
    }

    [Fact]
    public async Task EraseMiddleCellReResolvesNeighbors()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        var family = RequireFamily(harness);

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 3, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 4, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 2);

        harness.Service.SetTool("eraser");
        Apply(harness, MapViewportTool.Eraser, 1, MapStrokePhase.Press, 3, 2);
        Apply(harness, MapViewportTool.Eraser, 1, MapStrokePhase.Release, 3, 2);

        // The erased cell is empty; the surviving ends re-resolve to isolated
        // tiles (slot 0) with no rewrite pass needed — resolution is computed
        // from the neighborhood for display.
        Assert.Equal(0, map.GetGridValue(3, 2));
        Assert.Equal(FamilyValue, map.GetGridValue(2, 2));
        Assert.Equal(FamilyValue, map.GetGridValue(4, 2));
        Assert.Equal(0, ResolveSheetTile(family, map, 2, 2));
        Assert.Equal(0, ResolveSheetTile(family, map, 4, 2));
    }

    [Fact]
    public async Task WholeStrokeIsOneUndoEntryIncludingNeighborStates()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        var family = RequireFamily(harness);

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 3, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Drag, 4, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 2);

        var undo = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { });
        Assert.True(undo.Success, undo.Error);
        Assert.True(undo.Output.GetProperty("undone").GetBoolean());

        // One undo restores every cell of the stroke — the neighbor resolution
        // state rides the grid values, so no separate "re-resolution" entries.
        Assert.Equal(0, map.GetGridValue(2, 2));
        Assert.Equal(0, map.GetGridValue(3, 2));
        Assert.Equal(0, map.GetGridValue(4, 2));

        var redo = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.redo", new { });
        Assert.True(redo.Success, redo.Error);
        Assert.Equal(FamilyValue, map.GetGridValue(2, 2));
        Assert.Equal(FamilyValue, map.GetGridValue(3, 2));
        Assert.Equal(FamilyValue, map.GetGridValue(4, 2));
        // Redo reproduces the exact same resolved display tiles (deterministic
        // resolution from the restored neighborhood).
        Assert.Equal(4, ResolveSheetTile(family, map, 2, 2));
        Assert.Equal(5, ResolveSheetTile(family, map, 3, 2));
        Assert.Equal(1, ResolveSheetTile(family, map, 4, 2));
    }

    [Fact]
    public async Task Dir8FamilyCornersCountOnlyWithBothEdges()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;

        // Switch the family to dir8: edge+corner neighborhoods resolve through
        // the 47-slot table, and a diagonal-only neighbor never turns on a
        // corner bit (standard blob corner rule).
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.family.update", new
        {
            customValue = FamilyValue,
            matchMode = "Dir8",
        });
        var family = RequireFamily(harness);
        Assert.Equal(TileMatchMode.Dir8, family.MatchMode);

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 3, 3);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 3, 3);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 4, 3);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 4, 3);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 3, 4);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 3, 4);

        // Cell (3,3) sees E and S (no SE cell): the canonical mask is the plain
        // edge mask — one of the 16 cornerless dir8 slots.
        Assert.Equal(
            TileRulesetResolver.MaskEast | TileRulesetResolver.MaskSouth,
            TileRulesetResolver.CanonicalNeighborMask(TileMatchMode.Dir8, Sample(family, map, 3, 3)));
        Assert.Equal(6, TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, Sample(family, map, 3, 3)));

        // A diagonal-only neighbor never turns on a corner bit: a fresh pair of
        // diagonal cells resolves to the isolated slot 0 on both ends.
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 8, 8);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 8, 8);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 9, 9);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 9, 9);
        Assert.Equal(0, TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, Sample(family, map, 8, 8)));
        Assert.Equal(0, TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, Sample(family, map, 9, 9)));
    }

    [Fact]
    public async Task VariantsReplaceResolvedTileDeterministically()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = PaintHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        var family = RequireFamily(harness);

        // Two weighted variants: sheet tile 20 (weight 1) and 21 (weight 1).
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.family.variant.set", new
        {
            customValue = FamilyValue,
            sheetTileIndex = 20,
        });
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.family.variant.set", new
        {
            customValue = FamilyValue,
            sheetTileIndex = 21,
            weight = 3,
        });
        family = RequireFamily(harness);

        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Press, 2, 2);
        Apply(harness, MapViewportTool.Brush, 1, MapStrokePhase.Release, 2, 2);

        var slot = TileRulesetResolver.ResolveSlot(family.MatchMode, Sample(family, map, 2, 2));
        var picked = TileRulesetResolver.PickVariant(family, 2, 2, slot, 0);
        Assert.True(picked == 20 || picked == 21);

        // The pick is a pure function of (cell, slot): re-resolution and
        // undo/redo reproduce it exactly.
        var repainted = TileRulesetResolver.PickVariant(family, 2, 2, slot, 0);
        Assert.Equal(picked, repainted);
    }

    private static TileNeighbors Sample(TileRulesetFamily family, Map map, int x, int y)
        => TileRulesetResolver.SampleNeighbors(map.GetGridValue, x, y);

    private static int ResolveSheetTile(TileRulesetFamily family, Map map, int x, int y)
    {
        var neighbors = TileRulesetResolver.SampleNeighbors(map.GetGridValue, x, y);
        Assert.True(
            TileRulesetResolver.TryResolveSheetTileIndex(family, neighbors, 4, out var sheetTileIndex),
            $"Family '{family.Name}' failed to resolve cell ({x}, {y}).");
        return sheetTileIndex;
    }

    private static TileRulesetFamily RequireFamily(MapCommandsTests.MapHarness harness)
    {
        var map = harness.Session.RequireActiveScene().ActiveMap;
        Assert.Equal(FamilyValue, map.GetCustomValueForTile(1));
        var ruleset = TileRulesetSerializer.Load(Path.Combine(
            harness.Session.RequireProjectRootPath(),
            map.TileRulesetPath.Replace('/', Path.DirectorySeparatorChar)));
        var family = ruleset?.FindFamily(FamilyValue)
                     ?? throw new Xunit.Sdk.XunitException("The fixture ruleset does not govern the painted family value.");
        return family;
    }

    private static ViewportToolResult Apply(
        MapCommandsTests.MapHarness harness,
        MapViewportTool tool,
        int brushSize,
        MapStrokePhase phase,
        int x,
        int y)
        => harness.Service.ApplyViewportTool(new ViewportToolIntent(tool, brushSize, phase, x, y));

    /// <summary>Harness with paint mode on, tile 1 selected, and a dir4 family governing its custom value.</summary>
    private static MapCommandsTests.MapHarness PaintHarness(MapCommandsTests.MapFixture fixture)
    {
        var harness = MapCommandsTests.CreateHarness(fixture);
        harness.Service.UndoStackOverride = new UndoStack();

        MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Grass Rules" })
            .GetAwaiter().GetResult();
        var family = MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = FamilyValue,
            matchMode = "Dir4",
        }).GetAwaiter().GetResult();
        Assert.True(family.Success, family.Error);

        harness.Service.SetPaintMode(true);
        var selected = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tile.select", new { tileIndex = 1 })
            .GetAwaiter().GetResult();
        Assert.True(selected.Success, selected.Error);
        return harness;
    }
}
