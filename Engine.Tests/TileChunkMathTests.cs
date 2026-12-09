using Engine.Core.Gameplay;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6a chunked render caching — the pure chunk math the render system
/// bakes with: chunk-lattice dims, clamped chunk cell rects, dirty-region →
/// affected-chunk conversion, and chunk quad bounds that must enclose exactly
/// the per-cell projection positions (the pixel-identity property).
/// </summary>
public class TileChunkMathTests
{
    private const float TileSize = 32f;

    // --- lattice dims -----------------------------------------------------

    [Theory]
    [InlineData(25, 19, 2, 2)]
    [InlineData(16, 16, 1, 1)]
    [InlineData(17, 33, 2, 3)]
    [InlineData(1, 1, 1, 1)]
    public void ChunkLatticeCoversTheGrid(int columns, int rows, int wantCols, int wantRows)
    {
        Assert.Equal((wantCols, wantRows), TileChunkMath.ChunkLattice(columns, rows));
    }

    [Fact]
    public void DualLatticeIsTheInclusiveDisplayRange()
    {
        // A 25×19 dual map draws display tiles (0..25, 0..19) inclusive.
        Assert.Equal((2, 2), TileChunkMath.ChunkLattice(26, 20));
    }

    // --- chunk cell rects ---------------------------------------------------

    [Fact]
    public void ChunkCellRectCoversSixteenCellsOrTheClampedEdge()
    {
        Assert.Equal(new MapCellRect(0, 0, 16, 16), TileChunkMath.ChunkCellRect(0, 0, 32, 32));
        Assert.Equal(new MapCellRect(16, 0, 9, 16), TileChunkMath.ChunkCellRect(1, 0, 25, 19));
        Assert.Equal(new MapCellRect(16, 16, 9, 3), TileChunkMath.ChunkCellRect(1, 1, 25, 19));
    }

    [Fact]
    public void ChunkCellRectBeyondTheGridIsEmpty()
    {
        var rect = TileChunkMath.ChunkCellRect(5, 0, 25, 19);
        Assert.True(rect.Width <= 0 || rect.Height <= 0);
    }

    // --- dirty region → chunks ----------------------------------------------

    [Fact]
    public void ExpandedCellRectAtOriginHitsOnlyChunkZero()
    {
        // Map.SetGridValue queues the raw cell; the render system expands by
        // one cell (smart tiling samples the 4-neighbourhood).
        var range = TileChunkMath.ChunksForLatticeRect(-1, -1, 3, 3, 25, 19);
        Assert.Equal((0, 0, 0, 0), range);
    }

    [Fact]
    public void ExpandedCellRectAtChunkBoundarySpawnsNeighbourChunks()
    {
        // Cell (16, 0) ± 1: cells 15..17 straddle the x chunk seam.
        var range = TileChunkMath.ChunksForLatticeRect(15, -1, 3, 3, 25, 19);
        Assert.Equal((0, 0, 1, 0), range);
    }

    [Fact]
    public void ExpandedCellRectAtBottomRightCornerClamps()
    {
        var range = TileChunkMath.ChunksForLatticeRect(23, 17, 3, 3, 25, 19);
        Assert.Equal((1, 1, 1, 1), range);
    }

    [Fact]
    public void DualDirtyRectExtendsRightDownIntoDisplayTiles()
    {
        // Dirty cell (15, 15) → display tiles (15, 15, 2, 2) → display tiles
        // 15..16 cross the chunk seam on both axes.
        var range = TileChunkMath.ChunksForLatticeRect(15, 15, 2, 2, 26, 20);
        Assert.Equal((0, 0, 1, 1), range);
    }

    [Fact]
    public void EmptyOrOutsideRectSelectsNoChunks()
    {
        var empty = TileChunkMath.ChunksForLatticeRect(0, 0, 0, 5, 25, 19);
        Assert.True(empty.MinChunkX > empty.MaxChunkX);

        var outside = TileChunkMath.ChunksForLatticeRect(100, 0, 3, 3, 25, 19);
        Assert.True(outside.MinChunkX > outside.MaxChunkX);
    }

    // --- quad bounds ----------------------------------------------------------

    [Fact]
    public void SquareChunkBoundsAreTheCellRectTimesTileSize()
    {
        var bounds = TileChunkMath.ChunkQuadBounds(MapGridType.Square, 0, 0, 25, 19, TileSize, TileSize);
        Assert.Equal((0f, 0f, 16f * TileSize, 16f * TileSize), (bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY));
    }

    [Fact]
    public void IsoChunkBoundsEncloseEveryProjectedCellQuad()
    {
        // The pixel-identity property: with any Origin, every cell's rounded
        // dest rect inside the chunk must sit inside the chunk quad
        // [R(o+min) .. R(o+max)), so bake-relative dests + quad position
        // reproduce the per-cell dests exactly.
        int[] chunkSizes = { 25, 32, 48 };
        foreach (var columns in chunkSizes)
        {
            foreach (var chunk in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
            {
                var bounds = TileChunkMath.ChunkQuadBounds(MapGridType.Isometric, chunk.Item1, chunk.Item2, columns, columns, TileSize, TileSize);
                var cellRect = TileChunkMath.ChunkCellRect(chunk.Item1, chunk.Item2, columns, columns);

                foreach (var originY in new[] { 0f, 10.7f, -3.3f })
                {
                    foreach (var originX in new[] { 0f, 10.7f, -3.3f })
                    {
                        var quadLeft = (int)MathF.Round(originX + bounds.MinX);
                        var quadTop = (int)MathF.Round(originY + bounds.MinY);
                        var quadRight = (int)MathF.Round(originX + bounds.MaxX);
                        var quadBottom = (int)MathF.Round(originY + bounds.MaxY);

                        for (var x = cellRect.X; x < cellRect.X + cellRect.Width; x++)
                        {
                            for (var y = cellRect.Y; y < cellRect.Y + cellRect.Height; y++)
                            {
                                var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, x, y, TileSize, TileSize);
                                var cellLeft = (int)MathF.Round(originX + topLeft.X);
                                var cellTop = (int)MathF.Round(originY + topLeft.Y);

                                Assert.True(cellLeft >= quadLeft && cellLeft + (int)TileSize <= quadRight,
                                    $"cell {x},{y} left {cellLeft} outside X [{quadLeft}, {quadRight}] (chunk {chunk}, cols {columns})");
                                Assert.True(cellTop >= quadTop && cellTop + (int)TileSize <= quadBottom,
                                    $"cell {x},{y} top {cellTop} outside Y [{quadTop}, {quadBottom}] (chunk {chunk}, cols {columns})");
                            }
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void IsoChunkBoundsMatchTheDiamondExtremes()
    {
        // Full 16×16 chunk at cells [0,16)²: min X at cell (0,15), max X at
        // (15,0) + one tile width, min Y at (0,0), max Y at (15,15) + height.
        var bounds = TileChunkMath.ChunkQuadBounds(MapGridType.Isometric, 0, 0, 32, 32, TileSize, TileSize);
        Assert.Equal(-7.5f * TileSize, bounds.MinX);
        Assert.Equal(0f, bounds.MinY);
        Assert.Equal(7.5f * TileSize + TileSize, bounds.MaxX);
        Assert.Equal(15f * TileSize + TileSize, bounds.MaxY);
    }

    [Fact]
    public void DualChunkBoundsAreHalfTileOffset()
    {
        // Display tile (0,0) quad starts at (−w/2, −h/2); 16 display tiles per
        // chunk span 16 tile widths.
        var bounds = TileChunkMath.ChunkQuadBounds(MapGridType.DualGrid, 0, 0, 26, 20, TileSize, TileSize);
        Assert.Equal((-0.5f * TileSize, -0.5f * TileSize, 15.5f * TileSize, 15.5f * TileSize),
            (bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY));
    }
}
