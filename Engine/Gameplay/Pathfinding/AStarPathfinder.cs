using Microsoft.Xna.Framework;
using System.Collections.Generic;

namespace Engine.Core.Gameplay.Pathfinding;

/// <summary>
/// Per-query agent settings for <see cref="AStarPathfinder"/>. Defaults match
/// the locked planning decisions: diagonals allowed, ~4096 expansion budget,
/// LOS smoothing off (validated default-on in the polish phase).
/// </summary>
public sealed class AStarOptions
{
    /// <summary>8-neighbor movement with corner-cutting prevention when true; 4-neighbor otherwise.</summary>
    public bool AllowDiagonals = true;

    /// <summary>Maximum expanded nodes before the query gives up and fails.</summary>
    public int MaxExpansions = 4096;

    /// <summary>Bresenham LOS string-pulling pass over the raw cell path. Off by default here.</summary>
    public bool SmoothPath = false;

    /// <summary>
    /// Optional per-query overlay of cells to treat as blocked on top of the
    /// grid's own walkability. Phase 2's systems use this for agent-overlap
    /// avoidance (cells occupied by OTHER <c>PathfinderComponent</c> agents when
    /// <c>AllowAgentOverlap == false</c>). Overlay cells are impassable for
    /// TRAVERSAL, but the goal cell itself stays enterable — there are no cell
    /// reservations, so simultaneous movers can touch for a frame and an agent
    /// standing on the goal keeps it reachable (documented decision-8 caveats).
    /// The corner-cutting rule stays base-grid-only (agents are soft, per-frame
    /// obstacles). The LOS smoothing pass honors the overlay the same way: a
    /// merged straight segment may not clip an overlaid cell, except when that
    /// cell is the path's goal. Null/empty = no overlay.
    /// </summary>
    public IReadOnlyCollection<Point>? ExtraBlockedCells = null;
}

/// <summary>
/// Pure, static, map-agnostic A* over a <see cref="NavigationGrid"/> snapshot.
/// No ECS, no scene, no Map reference: input is a walkability grid, cell
/// coordinates and options; output is a <see cref="PathResult"/> of cells.
///
/// Implementation notes (locked planning decisions):
/// - Binary min-heap open set; flat <c>int[] cameFrom</c> + <c>float[] gCost</c>
///   indexed <c>y * width + x</c>. Only per-call flat buffers are allocated —
///   no per-node objects.
/// - Manhattan heuristic for 4-neighbor queries, octile for 8-neighbor.
///   Costs: orthogonal 1.0, diagonal √2.
/// - Corner-cutting prevention: a diagonal move requires BOTH adjacent
///   orthogonal cells walkable.
/// - Node budget exhausted (default 4096) or open set drained → Failed.
/// - Optional Bresenham LOS smoothing pass merges visible/collinear waypoints
///   (flag-gated, off by default).
/// </summary>
public static class AStarPathfinder
{
    public const float OrthogonalCost = 1f;
    public static readonly float DiagonalCost = MathF.Sqrt(2f);

    private static readonly (int Dx, int Dy)[] FourNeighbors = { (1, 0), (-1, 0), (0, 1), (0, -1) };
    private static readonly (int Dx, int Dy)[] EightNeighbors =
    {
        (1, 0), (-1, 0), (0, 1), (0, -1),
        (1, 1), (1, -1), (-1, 1), (-1, -1),
    };

    /// <summary>
    /// Finds a walkable cell path from <paramref name="start"/> to
    /// <paramref name="goal"/>. Both endpoints must be in-bounds and walkable —
    /// callers resolve a blocked goal first via
    /// <see cref="FindNearestWalkableCell"/>. Returns
    /// <see cref="PathStatus.Failed"/> with an empty path when no route exists.
    /// </summary>
    public static PathResult FindPath(NavigationGrid grid, Point start, Point goal, AStarOptions? options = null)
    {
        options ??= new AStarOptions();

        if (grid == null || !grid.IsWalkable(start.X, start.Y) || !grid.IsWalkable(goal.X, goal.Y))
            return PathResult.Failed();

        var raw = Search(grid, start, goal, options);
        if (raw == null)
            return PathResult.Failed();

        var cells = options.SmoothPath ? Smooth(grid, raw, options) : raw;
        return PathResult.Success(cells);
    }

    /// <summary>
    /// Resolves a blocked (or in-bounds walkable) goal cell to the nearest
    /// walkable cell, searching rings outward up to <paramref name="maxRadius"/>
    /// cells (planning decision: ≤ 8). Returns the center itself when walkable.
    /// Distance metric: Manhattan, ties broken by scan order (ascending y, then
    /// x). Returns null when nothing walkable exists within the radius.
    /// Pure helper so Phase 2's systems can unit-test blocked-goal resolution.
    /// </summary>
    public static Point? FindNearestWalkableCell(NavigationGrid grid, Point center, int maxRadius = 8)
    {
        if (grid == null || maxRadius < 0)
            return null;

        if (grid.IsWalkable(center.X, center.Y))
            return center;

        // Ring radius ascending; stop once the best found distance can no
        // longer be beaten (any cell in ring r' > r has Manhattan ≥ r').
        Point? best = null;
        var bestDistance = int.MaxValue;
        for (var radius = 1; radius <= maxRadius && bestDistance > radius - 1; radius++)
        {
            var minX = center.X - radius;
            var maxX = center.X + radius;
            var minY = center.Y - radius;
            var maxY = center.Y + radius;

            for (var y = minY; y <= maxY; y++)
            {
                for (var x = minX; x <= maxX; x++)
                {
                    // Perimeter only: interior cells belong to earlier rings.
                    var onPerimeter = x == minX || x == maxX || y == minY || y == maxY;
                    if (!onPerimeter || !grid.IsWalkable(x, y))
                        continue;

                    var distance = Math.Abs(x - center.X) + Math.Abs(y - center.Y);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = new Point(x, y);
                    }
                }
            }
        }

        return best;
    }

    // ------------------------------------------------------------------
    // Core search
    // ------------------------------------------------------------------

    private static List<Point>? Search(NavigationGrid grid, Point start, Point goal, AStarOptions options)
    {
        int width = grid.Width, height = grid.Height;
        var nodeCount = width * height;

        var gCost = new float[nodeCount];
        var fCost = new float[nodeCount];
        var cameFrom = new int[nodeCount];
        var closed = new bool[nodeCount];
        Array.Fill(gCost, float.PositiveInfinity);
        Array.Fill(cameFrom, -1);

        var heap = new int[nodeCount];
        var heapCount = 0;

        var startIndex = start.Y * width + start.X;
        var goalIndex = goal.Y * width + goal.X;
        gCost[startIndex] = 0f;
        fCost[startIndex] = Heuristic(start, goal, options.AllowDiagonals);
        Push(heap, ref heapCount, fCost, startIndex);

        // Materialize the optional agent-overlap overlay once as node indices
        // (same y * width + x encoding as the flat arrays). Out-of-bounds and
        // duplicate overlay cells collapse away; an empty overlay disables it.
        HashSet<int>? extraBlocked = null;
        if(options.ExtraBlockedCells is { Count: > 0 })
        {
            var set = new HashSet<int>();
            foreach(var cell in options.ExtraBlockedCells)
            {
                if((uint)cell.X < (uint)width && (uint)cell.Y < (uint)height)
                    set.Add(cell.Y * width + cell.X);
            }
            if(set.Count > 0)
                extraBlocked = set;
        }

        var expansions = 0;
        while (heapCount > 0)
        {
            var current = Pop(heap, ref heapCount, fCost);
            if (closed[current])
                continue;
            closed[current] = true;

            if (current == goalIndex)
                return Reconstruct(cameFrom, current, width);

            if (++expansions > options.MaxExpansions)
                return null;

            var cx = current % width;
            var cy = current / width;
            var neighbors = options.AllowDiagonals ? EightNeighbors : FourNeighbors;
            foreach (var (dx, dy) in neighbors)
            {
                var nx = cx + dx;
                var ny = cy + dy;

                if (!grid.IsWalkable(nx, ny))
                    continue;

                // Corner-cutting prevention: a diagonal move requires BOTH
                // adjacent orthogonal cells walkable.
                if (dx != 0 && dy != 0 && (!grid.IsWalkable(cx + dx, cy) || !grid.IsWalkable(cx, cy + dy)))
                    continue;

                var neighborIndex = ny * width + nx;

                // Agent-overlap overlay: occupied cells are walls for traversal,
                // except the goal cell itself, which stays enterable (no
                // reservations — an agent standing on the goal must remain
                // reachable). The corner-cutting check above stays base-grid
                // only: agents are soft, per-frame obstacles.
                if (extraBlocked != null && neighborIndex != goalIndex && extraBlocked.Contains(neighborIndex))
                    continue;

                if (closed[neighborIndex])
                    continue;

                var stepCost = dx != 0 && dy != 0 ? DiagonalCost : OrthogonalCost;
                var tentativeG = gCost[current] + stepCost;
                if (tentativeG >= gCost[neighborIndex])
                    continue;

                gCost[neighborIndex] = tentativeG;
                cameFrom[neighborIndex] = current;
                fCost[neighborIndex] = tentativeG + Heuristic(new Point(nx, ny), goal, options.AllowDiagonals);
                Push(heap, ref heapCount, fCost, neighborIndex);
            }
        }

        return null; // open set exhausted, no route
    }

    private static float Heuristic(Point a, Point b, bool allowDiagonals)
    {
        var dx = Math.Abs(a.X - b.X);
        var dy = Math.Abs(a.Y - b.Y);
        if (!allowDiagonals)
            return (dx + dy) * OrthogonalCost;

        // Octile: max + (√2 − 1) * min — admissible for 8-neighbor movement.
        var (max, min) = dx > dy ? (dx, dy) : (dy, dx);
        return max + (DiagonalCost - OrthogonalCost) * min;
    }

    private static List<Point> Reconstruct(int[] cameFrom, int goalIndex, int width)
    {
        var path = new List<Point>();
        for (var index = goalIndex; index >= 0; index = cameFrom[index])
            path.Add(new Point(index % width, index / width));

        path.Reverse();
        return path;
    }

    // ------------------------------------------------------------------
    // LOS smoothing (flag-gated; planning decision 6 / polish phase)
    // ------------------------------------------------------------------

    /// <summary>
    /// Greedy string-pulling: from each anchor, keep the farthest path
    /// waypoint reachable by a straight walkable Bresenham line. Collinear
    /// waypoints merge automatically (a straight line always has LOS), so
    /// this collapses cell-by-cell staircases into few world waypoints.
    ///
    /// The agent-overlap overlay blocks smoothed segments too (Phase 4): a
    /// merged straight line may not clip a cell occupied by another agent,
    /// even when the base grid there is walkable. Same rule as traversal —
    /// the goal cell itself stays exempt (no reservations), and the
    /// diagonal corner-cut check stays base-grid-only (agents are soft).
    /// </summary>
    private static List<Point> Smooth(NavigationGrid grid, List<Point> path, AStarOptions options)
    {
        if (path.Count <= 2)
            return path;

        var goal = path[path.Count - 1];
        int width = grid.Width, height = grid.Height;

        // Materialize the overlay once as node indices (same y * width + x
        // encoding as the search), minus the exempt goal cell.
        HashSet<int>? extraBlocked = null;
        if (options.ExtraBlockedCells is { Count: > 0 })
        {
            var set = new HashSet<int>();
            foreach (var cell in options.ExtraBlockedCells)
            {
                if ((uint)cell.X < (uint)width && (uint)cell.Y < (uint)height && cell != goal)
                    set.Add(cell.Y * width + cell.X);
            }
            if (set.Count > 0)
                extraBlocked = set;
        }

        var result = new List<Point> { path[0] };
        var anchor = 0;
        while (anchor < path.Count - 1)
        {
            var far = path.Count - 1;
            while (far > anchor + 1 && !HasLineOfSight(grid, path[anchor], path[far], extraBlocked, width))
                far--;

            result.Add(path[far]);
            anchor = far;
        }

        return result;
    }

    /// <summary>
    /// Bresenham walkability raycast between two cells (endpoints included in
    /// spirit: the start is walkable by construction, every stepped cell must
    /// be walkable). Diagonal steps additionally check both orthogonal
    /// intermediate cells so a smoothed segment never corners tighter than the
    /// search's corner-cutting rule allows. <paramref name="extraBlocked"/>
    /// (agent-overlap overlay, goal cell already filtered out by the caller)
    /// blocks stepped cells on top of the base grid.
    /// </summary>
    private static bool HasLineOfSight(NavigationGrid grid, Point a, Point b, HashSet<int>? extraBlocked, int width)
    {
        var dx = Math.Abs(b.X - a.X);
        var dy = Math.Abs(b.Y - a.Y);
        var sx = a.X < b.X ? 1 : -1;
        var sy = a.Y < b.Y ? 1 : -1;
        var error = dx - dy;

        var x = a.X;
        var y = a.Y;
        while (x != b.X || y != b.Y)
        {
            var previousX = x;
            var previousY = y;
            var doubled = 2 * error;
            if (doubled > -dy)
            {
                error -= dy;
                x += sx;
            }

            if (doubled < dx)
            {
                error += dx;
                y += sy;
            }

            if (!grid.IsWalkable(x, y))
                return false;

            // Overlay cells block smoothed segments as well (the exempt goal
            // cell was filtered out when the set was materialized).
            if (extraBlocked != null && extraBlocked.Contains(y * width + x))
                return false;

            if (x != previousX && y != previousY &&
                (!grid.IsWalkable(previousX, y) || !grid.IsWalkable(x, previousY)))
                return false;
        }

        return true;
    }

    // ------------------------------------------------------------------
    // Binary min-heap over node indices, keyed by fCost
    // ------------------------------------------------------------------

    private static void Push(int[] heap, ref int count, float[] keys, int node)
    {
        heap[count++] = node;
        var child = count - 1;
        while (child > 0)
        {
            var parent = (child - 1) / 2;
            if (keys[heap[parent]] <= keys[heap[child]])
                break;

            (heap[parent], heap[child]) = (heap[child], heap[parent]);
            child = parent;
        }
    }

    private static int Pop(int[] heap, ref int count, float[] keys)
    {
        var top = heap[0];
        count--;

        if (count > 0)
        {
            heap[0] = heap[count];
            var parent = 0;
            while (true)
            {
                var left = 2 * parent + 1;
                if (left >= count)
                    break;

                var child = left;
                var right = left + 1;
                if (right < count && keys[heap[right]] < keys[heap[left]])
                    child = right;

                if (keys[heap[parent]] <= keys[heap[child]])
                    break;

                (heap[parent], heap[child]) = (heap[child], heap[parent]);
                parent = child;
            }
        }

        return top;
    }
}
