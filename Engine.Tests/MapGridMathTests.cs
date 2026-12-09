using Engine.Core.Gameplay;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Grid math for the map grid types (Phase 2 of the tilemap refactor). Square
/// results are the regression baseline for the legacy renderer/picking math;
/// the isometric inverse is checked for exact round-trips including negative
/// world coordinates and diamond-edge ties.
/// </summary>
public class MapGridMathTests
{
    private const float TileSize = 32f;

    [Fact]
    public void SquareCellToWorldMatchesLegacyRenderer()
    {
        // Legacy square renderer drew cell (x, y) at (x, y) * tileSize.
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(0, 0), MapGridMath.CellToWorld(MapGridType.Square, 0, 0, TileSize, TileSize));
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(64, 96), MapGridMath.CellToWorld(MapGridType.Square, 2, 3, TileSize, TileSize));
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(-32, 32), MapGridMath.CellToWorld(MapGridType.Square, -1, 1, TileSize, TileSize));
    }

    [Fact]
    public void SquarePickingKeepsFloorAndNegativeRejection()
    {
        // Cell centres round-trip.
        Assert.True(MapGridMath.TryWorldToCell(MapGridType.Square, 80, 112, 10, 10, TileSize, TileSize, out var x, out var y));
        Assert.Equal((2, 3), (x, y));

        // Exact edge belongs to the right/lower cell (floor semantics).
        Assert.True(MapGridMath.TryWorldToCell(MapGridType.Square, 64, 0, 10, 10, TileSize, TileSize, out x, out y));
        Assert.Equal((2, 0), (x, y));

        // Negative relative coordinates are rejected, not truncated into cell 0.
        Assert.False(MapGridMath.TryWorldToCell(MapGridType.Square, -1, 5, 10, 10, TileSize, TileSize, out _, out _));
        Assert.False(MapGridMath.TryWorldToCell(MapGridType.Square, 5, -1, 10, 10, TileSize, TileSize, out _, out _));

        // Outside the grid is rejected.
        Assert.False(MapGridMath.TryWorldToCell(MapGridType.Square, 10 * TileSize, 5, 10, 10, TileSize, TileSize, out _, out _));
    }

    [Fact]
    public void IsometricProjectionMatchesDiamondFormula()
    {
        // screenX = (x−y)·w/2, screenY = (x+y)·h/2 (top-left of the bounding box).
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(0, 0), MapGridMath.CellToWorld(MapGridType.Isometric, 0, 0, TileSize, TileSize));
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(TileSize / 2, TileSize / 2), MapGridMath.CellToWorld(MapGridType.Isometric, 1, 0, TileSize, TileSize));
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(-TileSize / 2, TileSize / 2), MapGridMath.CellToWorld(MapGridType.Isometric, 0, 1, TileSize, TileSize));
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(-TileSize, TileSize), MapGridMath.CellToWorld(MapGridType.Isometric, 0, 2, TileSize, TileSize));
        Assert.Equal(new Microsoft.Xna.Framework.Vector2(TileSize, TileSize), MapGridMath.CellToWorld(MapGridType.Isometric, 2, 0, TileSize, TileSize));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    public void IsometricPickingRoundTripsCellCenters(int cx, int cy)
    {
        var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, cx, cy, TileSize, TileSize);
        var center = new Microsoft.Xna.Framework.Vector2(
            topLeft.X + TileSize / 2,
            topLeft.Y + TileSize / 2);

        Assert.True(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, center.X, center.Y, 100, 100, TileSize, TileSize, out var x, out var y));
        Assert.Equal((cx, cy), (x, y));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(-3, 3)]
    [InlineData(-3, -2)]
    [InlineData(3, -1)]
    public void IsometricPickingRejectsNegativeCells(int cx, int cy)
    {
        // The projection maps negative cells left/up of the origin; a real map
        // only contains [0, w) × [0, h), so they must be rejected.
        var center = MapGridMath.CellToWorld(MapGridType.Isometric, cx, cy, TileSize, TileSize)
                   + new Microsoft.Xna.Framework.Vector2(TileSize / 2, TileSize / 2);
        Assert.False(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, center.X, center.Y, 10, 10, TileSize, TileSize, out _, out _));
    }

    [Fact]
    public void IsometricPickingCoversInteriorPointsWithNegativeWorldCoordinates()
    {
        // Cell (0, 2)'s diamond lies left of the origin (negative X).
        Assert.True(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, -TileSize / 2, TileSize * 1.5f, 10, 10, TileSize, TileSize, out var x, out var y));
        Assert.Equal((0, 2), (x, y));

        // Cell (0, 0)'s diamond contains points below the origin row.
        Assert.True(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, TileSize / 2, TileSize / 2, 10, 10, TileSize, TileSize, out x, out y));
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void IsometricEdgeTiesResolveToGreaterXAndGreaterY()
    {
        // World origin is the exact center of diamond (−1, 0): a = 0, b = 0.
        // Negative cells are outside the grid, so the call is rejected but the
        // out values still report the exact pick.
        Assert.False(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, 0, 0, 10, 10, TileSize, TileSize, out var x, out var y));
        Assert.Equal((-1, 0), (x, y));

        // (w/2, 0) lies exactly on the upper-left edge of diamond (0, 0): the
        // a-axis tie picks the greater x and the b-axis tie the greater y.
        Assert.True(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, TileSize / 2, 0, 10, 10, TileSize, TileSize, out x, out y));
        Assert.Equal((0, 0), (x, y));
    }

    [Fact]
    public void IsometricPickingRejectsOutOfBounds()
    {
        // (−1, 0) diamond center sits at the world origin; with a 10x10 grid it
        // is outside and rejected.
        Assert.False(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, 0, 0, 10, 10, TileSize, TileSize, out _, out _));

        // Cells beyond the width are rejected even though the projection maps them.
        var outside = MapGridMath.CellToWorld(MapGridType.Isometric, 10, 3, TileSize, TileSize)
                    + new Microsoft.Xna.Framework.Vector2(TileSize / 2, TileSize / 2);
        Assert.False(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, outside.X, outside.Y, 10, 10, TileSize, TileSize, out _, out _));

        // Degenerate tile sizes never pick.
        Assert.False(MapGridMath.TryWorldToCell(
            MapGridType.Isometric, 1, 1, 10, 10, 0, TileSize, out _, out _));
    }

    [Fact]
    public void DualCornerCellsSurroundTheDisplayTile()
    {
        MapGridMath.DualCornerCells(3, 2, out var tl, out var tr, out var bl, out var br);
        Assert.Equal((2, 1), (tl.X, tl.Y));
        Assert.Equal((3, 1), (tr.X, tr.Y));
        Assert.Equal((2, 2), (bl.X, bl.Y));
        Assert.Equal((3, 2), (br.X, br.Y));
    }

    [Fact]
    public void DualDisplayTilesAreOffsetHalfATile()
    {
        Assert.Equal(
            new Microsoft.Xna.Framework.Vector2(-TileSize / 2, -TileSize / 2),
            MapGridMath.DisplayTileToWorld(0, 0, TileSize, TileSize));
        Assert.Equal(
            new Microsoft.Xna.Framework.Vector2(TileSize / 2, TileSize / 2),
            MapGridMath.DisplayTileToWorld(1, 1, TileSize, TileSize));
    }

    [Theory]
    [InlineData(false, false, false, false, 0)]
    [InlineData(true, false, false, false, 8)]
    [InlineData(false, true, false, false, 4)]
    [InlineData(false, false, true, false, 2)]
    [InlineData(false, false, false, true, 1)]
    [InlineData(true, true, true, true, 15)]
    [InlineData(true, false, false, true, 9)]
    [InlineData(false, true, true, false, 6)]
    public void DualSlotIndexUsesTlTrBlBrBitOrder(bool tl, bool tr, bool bl, bool br, int expected)
    {
        Assert.Equal(expected, MapGridMath.DualSlotIndex(tl, tr, bl, br));
        Assert.Equal(16, MapGridMath.DualSlotCount);
    }

    [Fact]
    public void DualPickingTargetsTheLogicalCellUnderTheCursor()
    {
        // DualGrid picking is floor-based logical cell picking (painting always
        // targets logical cells); display tiles are only a render/preview concept.
        Assert.True(MapGridMath.TryWorldToCell(
            MapGridType.DualGrid, TileSize * 0.75f, TileSize * 1.25f, 10, 10, TileSize, TileSize, out var x, out var y));
        Assert.Equal((0, 1), (x, y));

        // Negative relative coordinates stay rejected like Square.
        Assert.False(MapGridMath.TryWorldToCell(
            MapGridType.DualGrid, -1, 5, 10, 10, TileSize, TileSize, out _, out _));
    }

    [Fact]
    public void DualDisplayTileUnderPointIsHalfTileOffset()
    {
        // Display tile (1, 1) covers [0.5w, 1.5w) × [0.5h, 1.5h).
        var (dx, dy) = MapGridMath.WorldToDisplayTile(MapGridType.DualGrid, TileSize * 0.75f, TileSize * 1.25f, TileSize, TileSize);
        Assert.Equal((1, 1), (dx, dy));

        // The origin itself sits on the corner between display tiles (0,0) and (1,1).
        (dx, dy) = MapGridMath.WorldToDisplayTile(MapGridType.DualGrid, 0, 0, TileSize, TileSize);
        Assert.Equal((0, 0), (dx, dy));
    }

    [Fact]
    public void NeighborEnumerationIsLogicalGridSpace()
    {
        var n4 = MapGridMath.Neighbors4(2, 2).ToArray();
        Assert.Equal(
            new[] { (3, 2), (1, 2), (2, 3), (2, 1) },
            n4.Select(c => (c.X, c.Y)).ToArray());

        var n8 = MapGridMath.Neighbors8(2, 2).Select(c => (c.X, c.Y)).ToArray();
        Assert.Equal(8, n8.Length);
        Assert.DoesNotContain((2, 2), n8);
    }
}
