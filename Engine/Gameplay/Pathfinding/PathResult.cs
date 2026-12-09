using Microsoft.Xna.Framework;

namespace Engine.Core.Gameplay.Pathfinding;

/// <summary>Outcome of a pathfinding query.</summary>
public enum PathStatus
{
    /// <summary>A walkable cell path was found (a single cell when start == goal).</summary>
    Success,

    /// <summary>No path: blocked or unreachable endpoint, open-set exhaustion,
    /// or the node budget ran out before a route was found.</summary>
    Failed,
}

/// <summary>
/// Result of a pure pathfinding query: a status plus the ordered list of grid
/// cells from start to goal (inclusive). Waypoints are CELL coordinates;
/// callers convert to world space via <see cref="NavigationGrid.CellToWorld"/>.
/// Failed results carry an empty list.
/// </summary>
public sealed class PathResult
{
    private PathResult(PathStatus status, IReadOnlyList<Point> cells)
    {
        Status = status;
        Cells = cells;
    }

    public PathStatus Status { get; }

    /// <summary>Ordered start → goal cell waypoints (inclusive). Empty when failed.</summary>
    public IReadOnlyList<Point> Cells { get; }

    public bool IsSuccess => Status == PathStatus.Success;

    public static PathResult Success(IReadOnlyList<Point> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        return new PathResult(PathStatus.Success, cells);
    }

    public static PathResult Failed() => new(PathStatus.Failed, Array.Empty<Point>());
}
