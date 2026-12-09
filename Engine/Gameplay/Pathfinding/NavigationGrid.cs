using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;

namespace Engine.Core.Gameplay.Pathfinding;

/// <summary>
/// Walkability snapshot + world↔cell conversion for one <see cref="Map"/> —
/// the ONLY tilemap-coupled layer of the pathfinding stack. Everything above
/// it (<see cref="AStarPathfinder"/>, <see cref="PathResult"/>) is pure grid
/// math with no Map reference.
///
/// Walkability is a snapshot of the map's own collider flag, taken eagerly in
/// the constructor (and on demand via <see cref="Rebuild"/>):
/// - empty cell → walkable;
/// - resolved tile data with <see cref="TileDataComponent.hasCollider"/> → blocked;
/// - unresolved/absent data → walkable (graceful degrade, no throw).
/// The blocked check is delegated to <see cref="Map.IsCellColliderSolid"/> —
/// walkability is never re-derived here.
///
/// World coordinates are SCENE coordinates; this class adds/subtracts
/// <see cref="Map.Origin"/> itself and delegates the map-relative projection
/// math to <see cref="MapGridMath"/>, so Square, DualGrid and Isometric maps
/// all work (v1 targets the Square ActiveMap).
///
/// Rebuild seam: Phase 2 adds a <c>Map.Version</c> counter and a thin
/// system-side wrapper that calls <see cref="Rebuild"/> only when the version
/// changes. This class intentionally has no version state of its own.
/// </summary>
public sealed class NavigationGrid
{
    private readonly Map _map;
    private bool[,] _blocked;

    public NavigationGrid(Map map)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        Rebuild();
    }

    /// <summary>The snapshotted map (read-only access for the Phase 2 wrapper).</summary>
    public Map Map => _map;

    /// <summary>Logical grid width in cells (matches <see cref="Map.Width"/>).</summary>
    public int Width => _map.Width;

    /// <summary>Logical grid height in cells (matches <see cref="Map.Height"/>).</summary>
    public int Height => _map.Height;

    /// <summary>Projection of the underlying map (Square by default; absent/legacy YAML loads as Square).</summary>
    public MapGridType GridType => _map.GridType;

    /// <summary>
    /// Rebuilds the walkability snapshot from the map's current state. Called
    /// by the constructor; call again after tile/grid edits (Phase 2's
    /// version-check wrapper automates this).
    /// </summary>
    public void Rebuild()
    {
        var width = _map.Width;
        var height = _map.Height;
        var blocked = new bool[width, height];

        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                blocked[x, y] = _map.IsCellColliderSolid(x, y);
            }
        }

        _blocked = blocked;
    }

    /// <summary>
    /// True when the cell is in-bounds and not collider-solid. Out-of-bounds
    /// cells are never walkable (search treats them as impassable walls).
    /// </summary>
    public bool IsWalkable(int x, int y)
        => (uint)x < (uint)Width && (uint)y < (uint)Height && !_blocked[x, y];

    /// <summary>
    /// True when the cell is in-bounds and collider-solid. Out-of-bounds cells
    /// are NOT reported blocked — they are simply outside the grid; use
    /// <see cref="IsWalkable"/> for passability decisions.
    /// </summary>
    public bool IsBlocked(int x, int y)
        => (uint)x < (uint)Width && (uint)y < (uint)Height && _blocked[x, y];

    /// <summary>
    /// Scene-space point → logical grid cell, or null when the point is
    /// outside the grid. Semantics follow <see cref="MapGridMath.TryWorldToCell"/>
    /// (map-relative after subtracting <see cref="Map.Origin"/>): Square and
    /// DualGrid REJECT negative map-relative coordinates (they never truncate
    /// into cell 0); Isometric accepts negative relative coordinates where
    /// valid diamonds extend left/up of the origin. No clamping — callers
    /// must handle a null result (a world point off the map is not on any cell).
    /// For DualGrid this returns a LOGICAL cell (the walkable lattice), not a
    /// display tile — display tiles are render-only and offset by half a tile.
    /// </summary>
    public Point? WorldToCell(Vector2 world)
    {
        var relative = world - _map.Origin;
        return MapGridMath.TryWorldToCell(
            _map.GridType,
            relative.X,
            relative.Y,
            _map.Width,
            _map.Height,
            _map.TileSize,
            _map.TileSize,
            out var x,
            out var y)
            ? new Point(x, y)
            : null;
    }

    /// <summary>
    /// Logical grid cell → CENTER of that cell in scene space (adds
    /// <see cref="Map.Origin"/> on top of <see cref="MapGridMath.CellToWorld"/>,
    /// which returns the top-left of the cell's bounding box). For DualGrid the
    /// logical cell shares the Square world rect (the DualGrid branch of
    /// <see cref="MapGridMath.CellToWorld"/> returns the render-only DISPLAY
    /// quad, which is wrong for walkable space, so the Square projection is
    /// used). No bounds validation: the projection math is total for any
    /// integer cell; callers bound-check with <see cref="IsWalkable"/> when it
    /// matters.
    /// </summary>
    public Vector2 CellToWorld(Point cell)
    {
        // DualGrid logical cells occupy the same world rects as Square cells;
        // everything else uses its own projection.
        var projection = _map.GridType == MapGridType.DualGrid ? MapGridType.Square : _map.GridType;
        var halfTile = new Vector2(_map.TileSize * 0.5f);
        return MapGridMath.CellToWorld(projection, cell.X, cell.Y, _map.TileSize, _map.TileSize)
               + halfTile
               + _map.Origin;
    }
}
