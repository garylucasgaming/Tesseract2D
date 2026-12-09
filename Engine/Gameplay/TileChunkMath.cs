using System;

namespace Engine.Core.Gameplay;

/// <summary>
/// Phase 6a chunked render caching — pure chunk math, unit-testable without a
/// GraphicsDevice. A map's tiles are grouped into <see cref="ChunkSize"/> ×
/// <see cref="ChunkSize"/> chunks of lattice units and each chunk is baked once
/// into a <c>RenderTarget2D</c> (see <c>TileMapRenderSystem</c>), then drawn as
/// a single textured quad.
///
/// The "lattice unit" depends on the projection:
/// - <see cref="MapGridType.Square"/> / <see cref="MapGridType.Isometric"/>:
///   lattice units are logical cells, grid is W × H.
/// - <see cref="MapGridType.DualGrid"/>: lattice units are DISPLAY tiles, grid
///   is (W+1) × (H+1) inclusive (the same inclusive range the dual renderer
///   draws). Callers pass the lattice dimensions; the dual conversion from
///   dirty logical cells to display-tile rects lives with the render system
///   (<c>TileDisplayResolver</c> consumers), since it is projection policy.
///
/// All bounds are map-relative floats in the same coordinate space
/// <see cref="MapGridMath.CellToWorld"/> produces — the map's <c>Origin</c> is
/// added by the caller (bakes include it, see the render system's bake docs).
/// </summary>
public static class TileChunkMath
{
    /// <summary>Chunk edge in lattice units (16 × 16 cells / display tiles).</summary>
    public const int ChunkSize = 16;

    /// <summary>Chunk-lattice dimensions covering a lattice of the given size (at least 1 × 1).</summary>
    public static (int Columns, int Rows) ChunkLattice(int latticeColumns, int latticeRows)
        => (Math.Max(1, CeilDiv(latticeColumns, ChunkSize)), Math.Max(1, CeilDiv(latticeRows, ChunkSize)));

    /// <summary>
    /// Half-open lattice-unit rect covered by chunk (chunkX, chunkY), clamped
    /// to the lattice. Edge chunks are smaller than the full 16 × 16; chunks
    /// beyond an empty lattice yield an empty rect.
    /// </summary>
    public static MapCellRect ChunkCellRect(int chunkX, int chunkY, int latticeColumns, int latticeRows)
    {
        var x = chunkX * ChunkSize;
        var y = chunkY * ChunkSize;
        return new MapCellRect(
            x,
            y,
            Math.Min(ChunkSize, latticeColumns - x),
            Math.Min(ChunkSize, latticeRows - y));
    }

    /// <summary>
    /// Inclusive chunk-coordinate range intersecting the half-open lattice-unit
    /// rect [x, x+width) × [y, y+height). min &gt; max means no intersection
    /// (fully outside the lattice); callers can iterate min..max naturally.
    /// </summary>
    public static (int MinChunkX, int MinChunkY, int MaxChunkX, int MaxChunkY) ChunksForLatticeRect(
        int x,
        int y,
        int width,
        int height,
        int latticeColumns,
        int latticeRows)
    {
        if (width <= 0 || height <= 0 || latticeColumns <= 0 || latticeRows <= 0)
            return (1, 1, 0, 0); // empty range (min > max)

        var firstUnitX = Math.Max(0, x);
        var firstUnitY = Math.Max(0, y);
        var lastUnitX = Math.Min(latticeColumns, x + width) - 1;
        var lastUnitY = Math.Min(latticeRows, y + height) - 1;

        return (
            firstUnitX / ChunkSize,
            firstUnitY / ChunkSize,
            lastUnitX / ChunkSize,
            lastUnitY / ChunkSize);
    }

    /// <summary>
    /// Map-relative float bounds enclosing every tile quad of the chunk's
    /// lattice units — the dest rect the baked chunk target is drawn at.
    /// Evaluated with the exact <see cref="MapGridMath"/> projection formulas
    /// the per-cell paths use, so bake coordinates and per-cell coordinates
    /// always agree.
    /// </summary>
    public static (float MinX, float MinY, float MaxX, float MaxY) ChunkQuadBounds(
        MapGridType type,
        int chunkX,
        int chunkY,
        int latticeColumns,
        int latticeRows,
        float tileWidth,
        float tileHeight)
    {
        var rect = ChunkCellRect(chunkX, chunkY, latticeColumns, latticeRows);
        var x0 = rect.X;
        var y0 = rect.Y;
        var x1 = rect.X + rect.Width;   // exclusive
        var y1 = rect.Y + rect.Height;  // exclusive

        switch (type)
        {
            case MapGridType.Isometric:
            {
                // Diamond projection (x−y)·w/2, (x+y)·h/2: extremes sit on the
                // four corner cells of the chunk's cell rect.
                var minXCorner = MapGridMath.CellToWorld(type, x0, y1 - 1, tileWidth, tileHeight);
                var maxXCorner = MapGridMath.CellToWorld(type, x1 - 1, y0, tileWidth, tileHeight);
                var minYCorner = MapGridMath.CellToWorld(type, x0, y0, tileWidth, tileHeight);
                var maxYCorner = MapGridMath.CellToWorld(type, x1 - 1, y1 - 1, tileWidth, tileHeight);
                return (
                    minXCorner.X,
                    minYCorner.Y,
                    maxXCorner.X + tileWidth,
                    maxYCorner.Y + tileHeight);
            }

            case MapGridType.DualGrid:
            {
                // Lattice units are display tiles, offset half a tile.
                var first = MapGridMath.DisplayTileToWorld(x0, y0, tileWidth, tileHeight);
                var last = MapGridMath.DisplayTileToWorld(x1 - 1, y1 - 1, tileWidth, tileHeight);
                return (first.X, first.Y, last.X + tileWidth, last.Y + tileHeight);
            }

            default:
            {
                var first = MapGridMath.CellToWorld(MapGridType.Square, x0, y0, tileWidth, tileHeight);
                return (
                    first.X,
                    first.Y,
                    first.X + rect.Width * tileWidth,
                    first.Y + rect.Height * tileHeight);
            }
        }
    }

    private static int CeilDiv(int value, int divisor)
        => divisor <= 0 ? 1 : (value + divisor - 1) / divisor;
}
