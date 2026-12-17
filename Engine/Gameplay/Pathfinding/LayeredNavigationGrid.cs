namespace Engine.Core.Gameplay.Pathfinding;

/// <summary>A cell in a multi-layer (z-slice) navigation grid.</summary>
public readonly record struct LayeredCell(int X, int Y, int Z);

/// <summary>
/// Pure multi-layer navigation grid with A* pathfinding. No MonoGame or ECS/Map
/// coupling: callers populate walkability and slope flags per (x, y, z) layer.
///
/// Movement rules:
/// - In-layer cardinal moves cost 1.0; diagonals cost sqrt(2) and may not cut
///   corners (both adjacent orthogonal cells must be walkable).
/// - Vertical moves between (x, y, z) and (x, y, z±1) cost 2.0 and are allowed
///   only when both cells are walkable AND at least one is marked as a slope.
/// </summary>
public sealed class LayeredNavigationGrid
{
    private const float CardinalCost = 1.0f;
    private static readonly float DiagonalCost = MathF.Sqrt(2f);
    private const float VerticalCost = 2.0f;

    private readonly bool[] _walkable;
    private readonly bool[] _slope;

    public LayeredNavigationGrid(int width, int height, int layerCount)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (layerCount <= 0) throw new ArgumentOutOfRangeException(nameof(layerCount));

        Width = width;
        Height = height;
        LayerCount = layerCount;
        int size = width * height * layerCount;
        _walkable = new bool[size];
        _slope = new bool[size];
    }

    public int Width { get; }
    public int Height { get; }
    public int LayerCount { get; }

    public bool InBounds(int x, int y, int z)
        => (uint)x < (uint)Width && (uint)y < (uint)Height && (uint)z < (uint)LayerCount;

    public void SetCell(int x, int y, int z, bool walkable, bool isSlope = false)
    {
        if (!InBounds(x, y, z))
            return;

        int i = Index(x, y, z);
        _walkable[i] = walkable;
        _slope[i] = isSlope;
    }

    public bool IsWalkable(int x, int y, int z)
        => InBounds(x, y, z) && _walkable[Index(x, y, z)];

    public bool IsSlope(int x, int y, int z)
        => InBounds(x, y, z) && _slope[Index(x, y, z)];

    private int Index(int x, int y, int z) => (z * Height + y) * Width + x;

    /// <summary>
    /// Finds a path from <paramref name="start"/> to <paramref name="goal"/>
    /// (both inclusive), or null when unreachable/invalid. Deterministic
    /// tie-breaking orders equal-cost frontier cells by (f, h, z, y, x).
    /// </summary>
    public List<LayeredCell>? FindPath(LayeredCell start, LayeredCell goal, bool allowDiagonals = true, int maxExpanded = 65536)
    {
        if (!InBounds(start.X, start.Y, start.Z) || !InBounds(goal.X, goal.Y, goal.Z))
            return null;
        if (!IsWalkable(start.X, start.Y, start.Z) || !IsWalkable(goal.X, goal.Y, goal.Z))
            return null;
        if (start == goal)
            return new List<LayeredCell> { start };
        if (maxExpanded <= 0)
            return null;

        int size = Width * Height * LayerCount;
        var gScore = new float[size];
        var closed = new bool[size];
        var cameFrom = new int[size];
        Array.Fill(gScore, float.PositiveInfinity);
        Array.Fill(cameFrom, -1);

        int startIndex = Index(start.X, start.Y, start.Z);
        int goalIndex = Index(goal.X, goal.Y, goal.Z);
        gScore[startIndex] = 0f;

        var open = new PriorityQueue<int, (float F, float H, int Z, int Y, int X)>();
        float startH = Heuristic(start, goal, allowDiagonals);
        open.Enqueue(startIndex, (startH, startH, start.Z, start.Y, start.X));

        int expanded = 0;
        bool found = false;

        while (open.Count > 0)
        {
            int currentIndex = open.Dequeue();
            if (closed[currentIndex])
                continue;
            closed[currentIndex] = true;

            if (expanded++ >= maxExpanded)
                return null;

            if (currentIndex == goalIndex)
            {
                found = true;
                break;
            }

            var current = CellFromIndex(currentIndex);
            float currentG = gScore[currentIndex];

            // Cardinal neighbors (fixed order for determinism).
            TryRelax(currentIndex, currentG, current.X + 1, current.Y, current.Z, CardinalCost);
            TryRelax(currentIndex, currentG, current.X - 1, current.Y, current.Z, CardinalCost);
            TryRelax(currentIndex, currentG, current.X, current.Y + 1, current.Z, CardinalCost);
            TryRelax(currentIndex, currentG, current.X, current.Y - 1, current.Z, CardinalCost);

            if (allowDiagonals)
            {
                TryDiagonal(currentIndex, current, currentG, +1, +1);
                TryDiagonal(currentIndex, current, currentG, +1, -1);
                TryDiagonal(currentIndex, current, currentG, -1, +1);
                TryDiagonal(currentIndex, current, currentG, -1, -1);
            }

            // Vertical moves: both cells walkable AND either is a slope.
            if (current.Z > 0 && IsWalkable(current.X, current.Y, current.Z - 1)
                && (IsSlope(current.X, current.Y, current.Z) || IsSlope(current.X, current.Y, current.Z - 1)))
                TryRelax(currentIndex, currentG, current.X, current.Y, current.Z - 1, VerticalCost);

            if (current.Z + 1 < LayerCount && IsWalkable(current.X, current.Y, current.Z + 1)
                && (IsSlope(current.X, current.Y, current.Z) || IsSlope(current.X, current.Y, current.Z + 1)))
                TryRelax(currentIndex, currentG, current.X, current.Y, current.Z + 1, VerticalCost);
        }

        if (!found)
            return null;

        var path = new List<LayeredCell>();
        for (int i = goalIndex; i != -1; i = cameFrom[i])
        {
            path.Add(CellFromIndex(i));
            if (i == startIndex)
                break;
        }
        path.Reverse();
        return path;

        void TryRelax(int parentIndex, float currentG, int nx, int ny, int nz, float stepCost)
        {
            if (!IsWalkable(nx, ny, nz))
                return;

            int nIndex = Index(nx, ny, nz);
            if (closed[nIndex])
                return;

            float candidate = currentG + stepCost;
            if (candidate >= gScore[nIndex])
                return;

            var next = new LayeredCell(nx, ny, nz);
            float h = Heuristic(next, goal, allowDiagonals);
            gScore[nIndex] = candidate;
            cameFrom[nIndex] = parentIndex;
            open.Enqueue(nIndex, (candidate + h, h, nz, ny, nx));
        }

        void TryDiagonal(int parentIndex, LayeredCell origin, float currentG, int dx, int dy)
        {
            int nx = origin.X + dx;
            int ny = origin.Y + dy;
            int nz = origin.Z;
            if (!IsWalkable(nx, ny, nz))
                return;
            // No corner cutting: both orthogonal cells must be walkable.
            if (!IsWalkable(origin.X + dx, origin.Y, origin.Z) || !IsWalkable(origin.X, origin.Y + dy, origin.Z))
                return;

            TryRelax(parentIndex, currentG, nx, ny, nz, DiagonalCost);
        }
    }

    /// <summary>
    /// Finds the nearest walkable cell on layer <paramref name="z"/> within a
    /// Chebyshev radius of <paramref name="maxRadius"/> around (x, y), or null.
    /// Ties break deterministically in row-major (y, x) scan order.
    /// </summary>
    public LayeredCell? FindNearestWalkable(int x, int y, int z, int maxRadius = 6)
    {
        if (!InBounds(0, 0, z) || maxRadius < 0)
            return null;

        int bestDist = int.MaxValue;
        LayeredCell? best = null;
        for (int cy = y - maxRadius; cy <= y + maxRadius; cy++)
        {
            if ((uint)cy >= (uint)Height)
                continue;
            for (int cx = x - maxRadius; cx <= x + maxRadius; cx++)
            {
                if ((uint)cx >= (uint)Width)
                    continue;
                if (!IsWalkable(cx, cy, z))
                    continue;

                int dx = cx - x;
                int dy = cy - y;
                int dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = new LayeredCell(cx, cy, z);
                }
            }
        }

        return best;
    }

    private static float Heuristic(LayeredCell from, LayeredCell goal, bool allowDiagonals)
    {
        int dx = Math.Abs(goal.X - from.X);
        int dy = Math.Abs(goal.Y - from.Y);
        int dz = Math.Abs(goal.Z - from.Z);

        float horizontal;
        if (allowDiagonals)
        {
            int min = Math.Min(dx, dy);
            horizontal = Math.Max(dx, dy) + (DiagonalCost - 1f) * min;
        }
        else
        {
            horizontal = dx + dy;
        }

        return horizontal + dz * VerticalCost;
    }

    private LayeredCell CellFromIndex(int index)
    {
        int x = index % Width;
        int rest = index / Width;
        int y = rest % Height;
        int z = rest / Height;
        return new LayeredCell(x, y, z);
    }
}
