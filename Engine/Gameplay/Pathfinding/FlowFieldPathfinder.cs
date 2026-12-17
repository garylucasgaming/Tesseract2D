using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.Gameplay.Pathfinding;

/// <summary>Per-field build settings for <see cref="FlowFieldPathfinder"/>.</summary>
public sealed class FlowFieldOptions
{
    /// <summary>8-neighbor integration with corner-cutting prevention when true; 4-neighbor otherwise.</summary>
    public bool AllowDiagonals = true;
}

/// <summary>
/// One shared flow field: an integrated distance field over a
/// <see cref="NavigationGrid"/> snapshot plus a unit direction vector per
/// cell pointing down the gradient toward <see cref="Target"/>.
/// Pure grid math — no ECS, no Map reference. Built once per target by
/// <see cref="FlowFieldPathfinder.BuildField"/> and shared by any number of
/// followers.
/// </summary>
public sealed class FlowField
{
    private readonly float[] _cost;
    private readonly Vector2[] _directions;

    internal FlowField(int width, int height, Point target, float[] cost, Vector2[] directions)
    {
        Width = width;
        Height = height;
        Target = target;
        _cost = cost;
        _directions = directions;
    }

    /// <summary>Logical grid width in cells.</summary>
    public int Width { get; }

    /// <summary>Logical grid height in cells.</summary>
    public int Height { get; }

    /// <summary>Walkable goal cell of the field (the nearest walkable cell when the requested target was blocked).</summary>
    public Point Target { get; }

    /// <summary>Integrated path cost from the cell to <see cref="Target"/>; +Infinity when blocked or unreachable.</summary>
    public float CostAt(int x, int y)
        => InBounds(x, y) ? _cost[y * Width + x] : float.PositiveInfinity;

    /// <summary>True when the cell is in-bounds, walkable and can reach the field target.</summary>
    public bool IsReachable(int x, int y)
        => InBounds(x, y) && !float.IsPositiveInfinity(_cost[y * Width + x]);

    /// <summary>Unit direction from the cell toward the field target (zero at the target, blocked or unreachable cells).</summary>
    public Vector2 DirectionAt(int x, int y)
        => InBounds(x, y) ? _directions[y * Width + x] : Vector2.Zero;

    /// <summary>Unit direction from the cell toward the field target.</summary>
    public Vector2 DirectionAt(Point cell) => DirectionAt(cell.X, cell.Y);

    private bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;
}

/// <summary>
/// Pure, static flow-field builder over a <see cref="NavigationGrid"/> snapshot
/// — the group-pathfinding sibling of <see cref="AStarPathfinder"/>. A single
/// Dijkstra integration pass from the target produces one shared field that
/// many agents can sample per frame instead of running N independent A* queries.
/// </summary>
public static class FlowFieldPathfinder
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
    /// Builds a flow field toward <paramref name="target"/>. A blocked target is
    /// resolved to the nearest walkable cell (the same ring search as A*);
    /// returns null when the target is off-grid or no walkable cell is reachable.
    /// </summary>
    public static FlowField? BuildField(NavigationGrid grid, Point target, FlowFieldOptions? options = null)
    {
        if(grid == null)
            return null;
        if((uint)target.X >= (uint)grid.Width || (uint)target.Y >= (uint)grid.Height)
            return null;

        options ??= new FlowFieldOptions();

        var goal = target;
        if(!grid.IsWalkable(goal.X, goal.Y))
        {
            var resolved = AStarPathfinder.FindNearestWalkableCell(grid, goal);
            if(resolved == null)
                return null;
            goal = resolved.Value;
        }

        int width = grid.Width, height = grid.Height;
        var nodeCount = width * height;
        var cost = new float[nodeCount];
        Array.Fill(cost, float.PositiveInfinity);

        var heap = new int[nodeCount];
        var heapCount = 0;
        var goalIndex = goal.Y * width + goal.X;
        cost[goalIndex] = 0f;
        Push(heap, ref heapCount, cost, goalIndex);

        var neighbors = options.AllowDiagonals ? EightNeighbors : FourNeighbors;
        var closed = new bool[nodeCount];

        while(heapCount > 0)
        {
            var current = Pop(heap, ref heapCount, cost);
            if(closed[current])
                continue;
            closed[current] = true;

            var cx = current % width;
            var cy = current / width;
            var currentCost = cost[current];

            foreach(var (dx, dy) in neighbors)
            {
                var nx = cx + dx;
                var ny = cy + dy;
                if(!grid.IsWalkable(nx, ny))
                    continue;

                // Corner-cutting prevention: a diagonal step requires both
                // adjacent orthogonal cells walkable (matches A*).
                if(dx != 0 && dy != 0 && (!grid.IsWalkable(cx + dx, cy) || !grid.IsWalkable(cx, cy + dy)))
                    continue;

                var neighborIndex = ny * width + nx;
                if(closed[neighborIndex])
                    continue;

                var stepCost = dx != 0 && dy != 0 ? DiagonalCost : OrthogonalCost;
                var tentative = currentCost + stepCost;
                if(tentative >= cost[neighborIndex])
                    continue;

                cost[neighborIndex] = tentative;
                Push(heap, ref heapCount, cost, neighborIndex);
            }
        }

        // Second pass: per-cell steepest-descent direction vectors.
        var directions = new Vector2[nodeCount];
        for(var y = 0; y < height; y++)
        {
            for(var x = 0; x < width; x++)
            {
                var index = y * width + x;
                if(!grid.IsWalkable(x, y) || float.IsPositiveInfinity(cost[index]))
                    continue;
                if(x == goal.X && y == goal.Y)
                    continue;

                var bestCost = float.PositiveInfinity;
                var bestDx = 0;
                var bestDy = 0;
                foreach(var (dx, dy) in neighbors)
                {
                    var nx = x + dx;
                    var ny = y + dy;
                    if(!grid.IsWalkable(nx, ny))
                        continue;
                    if(dx != 0 && dy != 0 && (!grid.IsWalkable(x + dx, y) || !grid.IsWalkable(x, y + dy)))
                        continue;

                    var neighborCost = cost[ny * width + nx];
                    if(float.IsPositiveInfinity(neighborCost))
                        continue;

                    var candidate = neighborCost + (dx != 0 && dy != 0 ? DiagonalCost : OrthogonalCost);
                    if(candidate < bestCost)
                    {
                        bestCost = candidate;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }

                if(bestDx != 0 || bestDy != 0)
                {
                    var dir = new Vector2(bestDx, bestDy);
                    dir.Normalize();
                    directions[index] = dir;
                }
            }
        }

        return new FlowField(width, height, goal, cost, directions);
    }

    private static void Push(int[] heap, ref int count, float[] keys, int node)
    {
        heap[count++] = node;
        var child = count - 1;
        while(child > 0)
        {
            var parent = (child - 1) / 2;
            if(keys[heap[parent]] <= keys[heap[child]])
                break;
            (heap[parent], heap[child]) = (heap[child], heap[parent]);
            child = parent;
        }
    }

    private static int Pop(int[] heap, ref int count, float[] keys)
    {
        var top = heap[0];
        count--;
        if(count > 0)
        {
            heap[0] = heap[count];
            var parent = 0;
            while(true)
            {
                var left = 2 * parent + 1;
                if(left >= count)
                    break;
                var child = left;
                var right = left + 1;
                if(right < count && keys[heap[right]] < keys[heap[left]])
                    child = right;
                if(keys[heap[parent]] <= keys[heap[child]])
                    break;
                (heap[parent], heap[child]) = (heap[child], heap[parent]);
                parent = child;
            }
        }
        return top;
    }
}
