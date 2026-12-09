using Microsoft.Xna.Framework;

namespace Engine.Core.Gameplay;

/// <summary>Logical grid cell coordinate.</summary>
public readonly record struct MapCell(int X, int Y);

/// <summary>
/// Axis-aligned rectangle of logical grid cells, [X..X+Width) × [Y..Y+Height).
/// Pure data shared by the backend paint tools (marquee selection, stamp
/// paste) and the viewport overlay preview — no editor dependencies.
/// </summary>
public readonly record struct MapCellRect(int X, int Y, int Width, int Height)
{
    /// <summary>Normalized rect from two corner cells (both inclusive).</summary>
    public static MapCellRect FromCornerCells(MapCell a, MapCell b)
    {
        var minX = Math.Min(a.X, b.X);
        var minY = Math.Min(a.Y, b.Y);
        return new MapCellRect(
            minX,
            minY,
            Math.Max(a.X, b.X) - minX + 1,
            Math.Max(a.Y, b.Y) - minY + 1);
    }
}

/// <summary>
/// Grid math shared by rendering (<see cref="TileMapRenderSystem"/>), viewport
/// picking (<c>ViewportTilePaintController</c>) and future overlays. Pure math
/// over tile size and cell coordinates — it never touches a <c>Map</c> and has
/// no editor dependencies.
///
/// Conventions (locked, keep consistent with the tool UI):
/// - All world coordinates are relative to the map's authored <c>Origin</c>;
///   callers add/subtract <c>Map.Origin</c> themselves.
/// - <see cref="CellToWorld"/> returns the TOP-LEFT corner of the tile quad's
///   bounding box, matching the square renderer's dest-rect top-left. For
///   isometric that box is the bounding box of the half-tile diamond.
/// - <see cref="TryWorldToCell"/> is the picking inverse:
///     Square/DualGrid: floor((px)/w), floor((py)/h); negative relative coords
///     are rejected (edge clicks never truncate into cell 0).
///     Isometric: exact inverse of the diamond projection via the diagonal
///     coordinates a = u + v, b = v − u (u = px/w, v = py/h). Cell x spans
///     a ∈ [x+0.5, x+1.5) and cell y spans b ∈ [y−0.5, y+0.5), so the tie at an
///     exact diamond edge resolves to the greater-x / greater-y cell (floor
///     semantics, mirroring Square).
/// - DualGrid logical cells occupy the SAME world rects as Square (painting
///   always targets logical cells); display tiles are offset by half a tile:
///   display tile (x, y) covers [(x−0.5)·w, (x+0.5)·w) × [(y−0.5)·h, (y+0.5)·h)
///   and resolves from the 4 surrounding logical cells
///   TL=(x−1,y−1), TR=(x,y−1), BL=(x−1,y), BR=(x,y).
/// - Dual tileset layout: 16 slots in row-major sheet order. Slot index =
///   (TL≠0 ? 8:0) | (TR≠0 ? 4:0) | (BL≠0 ? 2:0) | (BR≠0 ? 1:0), where a logical
///   cell counts as filled when its custom int is non-zero. Slot 0 (all empty)
///   draws nothing. DualGrid maps require a 16-slot dual tilesheet.
/// </summary>
public static class MapGridMath
{
    /// <summary>Number of slots in the dual-grid tileset layout.</summary>
    public const int DualSlotCount = 16;

    /// <summary>
    /// Square brush footprint centered on a logical cell: a size×size block
    /// (size 1–4) offset by −((size−1)/2) on both axes, so odd sizes center on
    /// the cell and even sizes extend one cell right/down. Unclamped: callers
    /// skip out-of-bounds cells (a size-4 brush near a map edge paints only
    /// the in-bounds part). Square/DualGrid/Isometric all use the same
    /// logical footprint.
    /// </summary>
    public static IEnumerable<MapCell> BrushFootprint(int centerX, int centerY, int size)
    {
        var clamped = Math.Clamp(size, 1, 4);
        var half = (clamped - 1) / 2;
        for (var y = -half; y < clamped - half; y++)
        {
            for (var x = -half; x < clamped - half; x++)
            {
                yield return new MapCell(centerX + x, centerY + y);
            }
        }
    }

    /// <summary>
    /// Top-left (world, map-relative) of the tile quad for logical cell
    /// (x, y). For <see cref="MapGridType.DualGrid"/> this returns the DISPLAY
    /// tile quad; use <see cref="DisplayTileToWorld"/> explicitly when the
    /// distinction matters.
    /// </summary>
    public static Vector2 CellToWorld(MapGridType type, int x, int y, float tileWidth, float tileHeight)
        => type switch
        {
            MapGridType.Isometric => new Vector2(
                (x - y) * tileWidth * 0.5f,
                (x + y) * tileHeight * 0.5f),
            MapGridType.DualGrid => new Vector2(
                (x - 0.5f) * tileWidth,
                (y - 0.5f) * tileHeight),
            _ => new Vector2(x * tileWidth, y * tileHeight),
        };

    /// <summary>Alias of <see cref="CellToWorld"/> with DualGrid naming.</summary>
    public static Vector2 DisplayTileToWorld(int x, int y, float tileWidth, float tileHeight)
        => new((x - 0.5f) * tileWidth, (y - 0.5f) * tileHeight);

    /// <summary>
    /// Picking inverse. Returns false when the point is outside the grid or on
    /// rejected territory (negative relative coordinates for Square/DualGrid).
    /// Iso accepts negative relative coordinates because valid diamonds extend
    /// left/up of the origin.
    /// </summary>
    public static bool TryWorldToCell(
        MapGridType type,
        float worldX,
        float worldY,
        int columns,
        int rows,
        float tileWidth,
        float tileHeight,
        out int x,
        out int y)
    {
        x = 0;
        y = 0;
        if (tileWidth <= 0 || tileHeight <= 0 || columns <= 0 || rows <= 0)
            return false;

        if (type == MapGridType.Isometric)
        {
            // Exact inverse of the diamond projection: see type doc.
            double u = worldX / tileWidth;
            double v = worldY / tileHeight;
            double a = u + v;
            double b = v - u;
            x = (int)Math.Floor(a - 0.5);
            y = (int)Math.Floor(b + 0.5);
        }
        else
        {
            // Square and DualGrid pick logical cells with floor division;
            // negative coordinates are rejected rather than truncated.
            if (worldX < 0f || worldY < 0f)
                return false;
            x = (int)Math.Floor(worldX / tileWidth);
            y = (int)Math.Floor(worldY / tileHeight);
        }

        if (x < 0 || x >= columns || y < 0 || y >= rows)
            return false;

        return true;
    }

    /// <summary>
    /// Display tile containing a point (DualGrid): display tile (x, y) covers
    /// [(x−0.5)·w, (x+0.5)·w) × [(y−0.5)·h, (y+0.5)·h). For Square/Isometric the
    /// display tile is the cell itself, so this matches the render projection.
    /// Not bounds-checked; callers validate against the display range
    /// (DualGrid: [0, columns] × [0, rows] inclusive).
    /// </summary>
    public static (int X, int Y) WorldToDisplayTile(
        MapGridType type,
        float worldX,
        float worldY,
        float tileWidth,
        float tileHeight)
    {
        if (type == MapGridType.DualGrid)
        {
            return (
                (int)Math.Floor(worldX / tileWidth + 0.5),
                (int)Math.Floor(worldY / tileHeight + 0.5));
        }

        if (type == MapGridType.Isometric)
        {
            TryWorldToCell(type, worldX, worldY, int.MaxValue, int.MaxValue, tileWidth, tileHeight, out var x, out var y);
            return (x, y);
        }

        return ((int)Math.Floor(worldX / tileWidth), (int)Math.Floor(worldY / tileHeight));
    }

    /// <summary>
    /// The 4 logical cells a DualGrid display tile resolves from, in
    /// TL, TR, BL, BR order (the bit order of <see cref="DualSlotIndex"/>).
    /// </summary>
    public static void DualCornerCells(int x, int y, out MapCell topLeft, out MapCell topRight, out MapCell bottomLeft, out MapCell bottomRight)
    {
        topLeft = new MapCell(x - 1, y - 1);
        topRight = new MapCell(x, y - 1);
        bottomLeft = new MapCell(x - 1, y);
        bottomRight = new MapCell(x, y);
    }

    /// <summary>
    /// 16-slot dual layout index: (TL<<3) | (TR<<2) | (BL<<1) | BR, where a set
    /// bit means the corresponding logical cell is filled (non-zero custom int).
    /// </summary>
    public static int DualSlotIndex(bool topLeftFilled, bool topRightFilled, bool bottomLeftFilled, bool bottomRightFilled)
        => (topLeftFilled ? 1 << 3 : 0)
           | (topRightFilled ? 1 << 2 : 0)
           | (bottomLeftFilled ? 1 << 1 : 0)
           | (bottomRightFilled ? 1 : 0);

    /// <summary>
    /// 4-neighborhood in logical grid space: (x±1, y), (x, y±1). Identical for
    /// all grid types today; note for Isometric these project to the screen
    /// diagonals while the grid diagonals (x±1, y±1) project to the screen
    /// cardinal directions.
    /// </summary>
    public static IEnumerable<MapCell> Neighbors4(int x, int y)
    {
        yield return new MapCell(x + 1, y);
        yield return new MapCell(x - 1, y);
        yield return new MapCell(x, y + 1);
        yield return new MapCell(x, y - 1);
    }

    /// <summary>8-neighborhood in logical grid space (all grid types).</summary>
    public static IEnumerable<MapCell> Neighbors8(int x, int y)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx != 0 || dy != 0)
                    yield return new MapCell(x + dx, y + dy);
            }
        }
    }
}
