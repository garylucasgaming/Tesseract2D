using Engine.Core.Gameplay;
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Pure geometry for the Phase 3a tilemap grid overlay. Every coordinate is in
/// MAP-RELATIVE world units — callers add/subtract the map's authored origin
/// themselves. All cell and lattice conventions come from <see cref="MapGridMath"/>
/// only: square lattice, isometric diamond projection
/// <c>((x−y)w/2, (x+y)h/2)</c>, and the dual-grid half-offset display lattice
/// with the 16-slot corner convention. The model draws nothing and knows
/// nothing about the sprite batch, camera, or theme, so it is unit-testable.
/// </summary>
public static class TilemapOverlayModel
{
    /// <summary>One lattice segment in map-relative world units.</summary>
    public readonly record struct OverlayLine(Vector2 Start, Vector2 End);

    /// <summary>
    /// Visible-cell window guard for logical corner markers: above this many
    /// markers in view (extreme zoom-out), markers are skipped so a 100×100 map
    /// cannot emit ten thousand point draws per frame.
    /// </summary>
    public const int MaxDualCornerMarkers = 2500;

    /// <summary>
    /// Map-relative world AABB covering everything the map can draw: the cell
    /// quads plus each projection's overhang (isometric diamonds extend left/up
    /// of the origin, dual display tiles extend half a tile right/bottom).
    /// Callers translate by the map origin before comparing with a world-space
    /// visible rect.
    /// </summary>
    public static (Vector2 Min, Vector2 Max) MapWorldBounds(
        MapGridType type, int columns, int rows, float tileWidth, float tileHeight)
    {
        if (type == MapGridType.DualGrid)
        {
            // Display range is inclusive: display tiles (0..columns, 0..rows).
            var first = MapGridMath.DisplayTileToWorld(0, 0, tileWidth, tileHeight);
            var last = MapGridMath.DisplayTileToWorld(columns, rows, tileWidth, tileHeight);
            return (first, last + new Vector2(tileWidth, tileHeight));
        }

        var min = MapGridMath.CellToWorld(type, 0, 0, tileWidth, tileHeight);
        var max = min + new Vector2(tileWidth, tileHeight);
        foreach (var (cornerX, cornerY) in new[] { (columns - 1, 0), (0, rows - 1), (columns - 1, rows - 1) })
        {
            var topLeft = MapGridMath.CellToWorld(type, cornerX, cornerY, tileWidth, tileHeight);
            min = Vector2.Min(min, topLeft);
            max = Vector2.Max(max, topLeft + new Vector2(tileWidth, tileHeight));
        }

        return (min, max);
    }

    /// <summary>
    /// Lattice-line window along one axis for the square projection: integer
    /// lattice lines at k·tile, k ∈ [0..count], only those inside [relMin, relMax].
    /// An empty window (From &gt; To) means the axis is off-screen.
    /// </summary>
    public static (int From, int To) LatticeWindow(float relMin, float relMax, float tile, int count)
    {
        if (tile <= 0 || count <= 0)
            return (0, -1);

        var from = Math.Max(0, (int)Math.Ceiling(relMin / tile));
        var to = Math.Min(count, (int)Math.Floor(relMax / tile));
        return (from, to);
    }

    /// <summary>
    /// All lattice segments for one map that can touch the map-relative visible
    /// rect — square: axis-aligned lines at cell boundaries; isometric: the two
    /// diamond edge families per visible cell (window grown by one tile
    /// diagonal, per the refactor plan); dual: display-tile boundaries at
    /// (k+0.5)·tile (half-offset square lattice).
    /// </summary>
    public static List<OverlayLine> CollectGridLines(
        MapGridType type,
        int columns,
        int rows,
        float tileWidth,
        float tileHeight,
        float relMinX,
        float relMinY,
        float relMaxX,
        float relMaxY)
    {
        var lines = new List<OverlayLine>();
        if (tileWidth <= 0 || tileHeight <= 0 || columns <= 0 || rows <= 0)
            return lines;

        switch (type)
        {
            case MapGridType.Isometric:
                CollectIsometricLines(lines, columns, rows, tileWidth, tileHeight, relMinX, relMinY, relMaxX, relMaxY);
                break;
            case MapGridType.DualGrid:
                CollectDualLines(lines, columns, rows, tileWidth, tileHeight, relMinX, relMinY, relMaxX, relMaxY);
                break;
            default:
                CollectSquareLines(lines, columns, rows, tileWidth, tileHeight, relMinX, relMinY, relMaxX, relMaxY);
                break;
        }

        return lines;
    }

    private static void CollectSquareLines(
        List<OverlayLine> lines, int columns, int rows, float tileWidth, float tileHeight,
        float relMinX, float relMinY, float relMaxX, float relMaxY)
    {
        var (x0, x1) = LatticeWindow(relMinX, relMaxX, tileWidth, columns);
        var (y0, y1) = LatticeWindow(relMinY, relMaxY, tileHeight, rows);
        if (x0 > x1 || y0 > y1)
            return;

        for (var x = x0; x <= x1; x++)
            lines.Add(new OverlayLine(
                new Vector2(x * tileWidth, y0 * tileHeight),
                new Vector2(x * tileWidth, y1 * tileHeight)));

        for (var y = y0; y <= y1; y++)
            lines.Add(new OverlayLine(
                new Vector2(x0 * tileWidth, y * tileHeight),
                new Vector2(x1 * tileWidth, y * tileHeight)));
    }

    private static void CollectDualLines(
        List<OverlayLine> lines, int columns, int rows, float tileWidth, float tileHeight,
        float relMinX, float relMinY, float relMaxX, float relMaxY)
    {
        // Display tile (x, y) covers [(x−0.5)w, (x+0.5)w) × [(y−0.5)h, (y+0.5)h),
        // so boundaries sit at (k+0.5)·tile for k ∈ [−1..count].
        var (kx0, kx1) = DualLatticeWindow(relMinX, relMaxX, tileWidth, columns);
        var (ky0, ky1) = DualLatticeWindow(relMinY, relMaxY, tileHeight, rows);
        if (kx0 > kx1 || ky0 > ky1)
            return;

        for (var k = kx0; k <= kx1; k++)
            lines.Add(new OverlayLine(
                new Vector2((k + 0.5f) * tileWidth, ky0 * tileHeight),
                new Vector2((k + 0.5f) * tileWidth, ky1 * tileHeight)));

        for (var k = ky0; k <= ky1; k++)
            lines.Add(new OverlayLine(
                new Vector2(kx0 * tileWidth, (k + 0.5f) * tileHeight),
                new Vector2(kx1 * tileWidth, (k + 0.5f) * tileHeight)));
    }

    private static (int From, int To) DualLatticeWindow(float relMin, float relMax, float tile, int count)
    {
        if (tile <= 0 || count <= 0)
            return (0, -1);

        var from = Math.Max(-1, (int)Math.Ceiling(relMin / tile - 0.5f));
        var to = Math.Min(count, (int)Math.Floor(relMax / tile - 0.5f));
        return (from, to);
    }

    private static void CollectIsometricLines(
        List<OverlayLine> lines, int columns, int rows, float tileWidth, float tileHeight,
        float relMinX, float relMinY, float relMaxX, float relMaxY)
    {
        // Diagonal coordinates of the projection: a = u+v, b = v−u with
        // u = px/w, v = py/h (the TryWorldToCell inverse). A cell x spans
        // a ∈ [x+0.5, x+1.5) and a cell y spans b ∈ [y−0.5, y+0.5). Grow the
        // visible range by one full tile diagonal before flooring so edge lines
        // just off the window are still emitted (conservative culling).
        var u0 = relMinX / tileWidth;
        var u1 = relMaxX / tileWidth;
        var v0 = relMinY / tileHeight;
        var v1 = relMaxY / tileHeight;
        var aMin = Math.Min(Math.Min(u0 + v0, u1 + v0), Math.Min(u0 + v1, u1 + v1)) - 1f;
        var aMax = Math.Max(Math.Max(u0 + v0, u1 + v0), Math.Max(u0 + v1, u1 + v1)) + 1f;
        var bMin = Math.Min(Math.Min(v0 - u0, v0 - u1), Math.Min(v1 - u0, v1 - u1)) - 1f;
        var bMax = Math.Max(Math.Max(v0 - u0, v0 - u1), Math.Max(v1 - u0, v1 - u1)) + 1f;

        var x0 = Math.Max(0, (int)Math.Floor(aMin - 1.5f));
        var x1 = Math.Min(columns - 1, (int)Math.Ceiling(aMax - 0.5f));
        var y0 = Math.Max(0, (int)Math.Floor(bMin - 0.5f));
        var y1 = Math.Min(rows - 1, (int)Math.Ceiling(bMax + 0.5f));
        if (x0 > x1 || y0 > y1)
            return;

        // Lattice corners live in grid-corner space (x ∈ [0..columns],
        // y ∈ [0..rows]); each visible corner emits its +x edge and +y edge.
        // Corner (x, y) projects to ((x−y)w/2, (x+y)h/2) — CellToWorld of the
        // corner coordinates.
        var cx1 = Math.Min(columns, x1 + 1);
        var cy1 = Math.Min(rows, y1 + 1);
        for (var cy = Math.Max(0, y0); cy <= cy1; cy++)
        {
            for (var cx = Math.Max(0, x0); cx < cx1; cx++)
            {
                lines.Add(new OverlayLine(
                    MapGridMath.CellToWorld(MapGridType.Isometric, cx, cy, tileWidth, tileHeight),
                    MapGridMath.CellToWorld(MapGridType.Isometric, cx + 1, cy, tileWidth, tileHeight)));
            }
        }

        for (var cy = Math.Max(0, y0); cy < cy1; cy++)
        {
            for (var cx = Math.Max(0, x0); cx <= cx1; cx++)
            {
                lines.Add(new OverlayLine(
                    MapGridMath.CellToWorld(MapGridType.Isometric, cx, cy, tileWidth, tileHeight),
                    MapGridMath.CellToWorld(MapGridType.Isometric, cx, cy + 1, tileWidth, tileHeight)));
            }
        }
    }

    /// <summary>
    /// Logical corner markers for the dual-grid lattice: small dots at integer
    /// lattice intersections inside the visible rect (the corner-logical cells
    /// painting targets). Empty above <see cref="MaxDualCornerMarkers"/> so
    /// extreme zoom-out on large maps stays cheap.
    /// </summary>
    public static List<Vector2> CollectDualCornerMarkers(
        int columns, int rows, float tileWidth, float tileHeight,
        float relMinX, float relMinY, float relMaxX, float relMaxY,
        int maxMarkers = MaxDualCornerMarkers)
    {
        var markers = new List<Vector2>();
        var (i0, i1) = LatticeWindow(relMinX, relMaxX, tileWidth, columns);
        var (j0, j1) = LatticeWindow(relMinY, relMaxY, tileHeight, rows);
        if (i0 > i1 || j0 > j1 || (long)(i1 - i0 + 1) * (j1 - j0 + 1) > maxMarkers)
            return markers;

        for (var j = j0; j <= j1; j++)
        {
            for (var i = i0; i <= i1; i++)
            {
                markers.Add(new Vector2(i * tileWidth, j * tileHeight));
            }
        }

        return markers;
    }

    /// <summary>
    /// The four quad corners of one cell in map-relative world units. For
    /// Square/DualGrid these are the logical cell's W×H bounding-box corners
    /// (DualGrid: the logical rect, NOT the half-offset display quad
    /// <see cref="MapGridMath.CellToWorld"/> returns for DualGrid); for
    /// Isometric they are the diamond vertices inside that box (matching the
    /// renderer's W×H dest rect with a diamond-authored sprite).
    /// </summary>
    public static Vector2[] CellQuadCorners(MapGridType type, int x, int y, float tileWidth, float tileHeight)
    {
        var topLeft = type == MapGridType.DualGrid
            ? new Vector2(x * tileWidth, y * tileHeight)
            : MapGridMath.CellToWorld(type, x, y, tileWidth, tileHeight);
        if (type == MapGridType.Isometric)
        {
            return
            [
                new Vector2(topLeft.X + tileWidth * 0.5f, topLeft.Y),
                new Vector2(topLeft.X + tileWidth, topLeft.Y + tileHeight * 0.5f),
                new Vector2(topLeft.X + tileWidth * 0.5f, topLeft.Y + tileHeight),
                new Vector2(topLeft.X, topLeft.Y + tileHeight * 0.5f),
            ];
        }

        return
        [
            topLeft,
            new Vector2(topLeft.X + tileWidth, topLeft.Y),
            new Vector2(topLeft.X + tileWidth, topLeft.Y + tileHeight),
            new Vector2(topLeft.X, topLeft.Y + tileHeight),
        ];
    }

    /// <summary>
    /// Resolves the 16-slot dual tile a display tile would use from the fill
    /// state of its 4 surrounding logical cells (slot = (TL&lt;&lt;3)|(TR&lt;&lt;2)|
    /// (BL&lt;&lt;1)|BR). <paramref name="isFilled"/> must treat out-of-bounds
    /// cells as empty (matches <c>Map.GetGridValue</c> returning 0 outside the
    /// grid). <paramref name="pendingFillCell"/> is the logical cell about to be
    /// painted/erased; it counts as <paramref name="pendingFill"/> so the ghost
    /// shows the RESULTING display tile under the cursor.
    /// </summary>
    public static int ResolveDualGhostSlot(
        Func<int, int, bool> isFilled,
        int displayX,
        int displayY,
        MapCell? pendingFillCell = null,
        bool pendingFill = true)
    {
        ArgumentNullException.ThrowIfNull(isFilled);
        MapGridMath.DualCornerCells(displayX, displayY, out var topLeft, out var topRight, out var bottomLeft, out var bottomRight);
        return MapGridMath.DualSlotIndex(
            Filled(topLeft),
            Filled(topRight),
            Filled(bottomLeft),
            Filled(bottomRight));

        bool Filled(MapCell cell)
            => pendingFillCell is { } pending && pending.X == cell.X && pending.Y == cell.Y
                ? pendingFill
                : isFilled(cell.X, cell.Y);
    }

    /// <summary>Grid fill lookup over a row-major flattened value array; out-of-bounds is not filled.</summary>
    public static bool IsGridCellFilled(IReadOnlyList<int>? gridValues, int columns, int rows, int x, int y)
        => gridValues is not null
           && x >= 0 && x < columns && y >= 0 && y < rows
           && gridValues[(y * columns) + x] != 0;

    /// <summary>
    /// In-bounds cells of the square brush footprint around a hover cell: the
    /// same <see cref="MapGridMath.BrushFootprint"/> math painting uses
    /// (size 1–4, odd sizes centered, even sizes extend right/down), clamped
    /// to the map. Logical cells on every grid type; the eraser hover preview
    /// draws this footprint in the erase tone.
    /// </summary>
    public static List<MapCell> BrushFootprintCells(int hoverX, int hoverY, int brushSize, int columns, int rows)
    {
        var cells = new List<MapCell>();
        foreach (var cell in MapGridMath.BrushFootprint(hoverX, hoverY, brushSize))
        {
            if (cell.X >= 0 && cell.X < columns && cell.Y >= 0 && cell.Y < rows)
                cells.Add(cell);
        }

        return cells;
    }

    /// <summary>Color with an explicit alpha byte (independent of the platform's Color* operator semantics).</summary>
    public static Color WithAlpha(Color color, float alpha)
        => new(
            color.R,
            color.G,
            color.B,
            (byte)Math.Clamp((int)(alpha * 255f), 0, 255));
}
