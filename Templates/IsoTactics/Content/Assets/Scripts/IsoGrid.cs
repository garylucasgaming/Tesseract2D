#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;

/// <summary>
/// Isometric grid helpers shared by the turn system and fog system. Every
/// conversion goes through the engine's <see cref="MapGridMath"/> /
/// <see cref="NavigationGrid"/> so the template never duplicates projection
/// math: CellToWorld returns the diamond centre the engine's iso depth merge
/// expects as the sprite anchor.
/// </summary>
public static class IsoGrid
{
    public static Vector2 CellCenter(Map map, int x, int y)
    {
        if (map.GridType == MapGridType.Isometric)
        {
            var half = new Vector2(map.TileSize * 0.5f);
            return MapGridMath.CellToWorld(MapGridType.Isometric, x, y, map.TileSize, map.TileSize)
                   + half + map.Origin;
        }

        var grid = new NavigationGrid(map);
        return grid.CellToWorld(new Point(x, y));
    }

    public static bool TryWorldToCell(Map map, Vector2 world, out int x, out int y)
    {
        var relative = world - map.Origin;
        if (MapGridMath.TryWorldToCell(map.GridType, relative.X, relative.Y,
                map.Width, map.Height, map.TileSize, map.TileSize, out x, out y))
            return true;
        x = 0;
        y = 0;
        return false;
    }

    public static int Manhattan(int ax, int ay, int bx, int by)
        => Math.Abs(ax - bx) + Math.Abs(ay - by);

    /// <summary>
    /// Single source of truth for combat reach: distance must fall inside
    /// [AttackRangeMin, AttackRangeMax]. The coral attack-range overlay
    /// (TurnSystem.BuildAttackRangeRegion) mirrors this same band so too-close
    /// tiles are excluded everywhere.
    /// </summary>
    public static bool InAttackRange(TacticalUnit attacker, int fromX, int fromY, TacticalUnit target)
    {
        if (!attacker.IsAlive || !target.IsAlive)
            return false;
        var distance = Manhattan(fromX, fromY, target.X, target.Y);
        return distance >= attacker.Stats.AttackRangeMin && distance <= attacker.Stats.AttackRangeMax;
    }

    public static int PredictDamage(TacticalUnit attacker, TacticalUnit target)
        => Math.Max(1, attacker.Stats.Attack - target.Stats.Defense);

    /// <summary>
    /// BFS reachable cells for one unit (4-neighbour steps, blocked by collider
    /// tiles and living units). Returns the parent map so shortest paths can be
    /// rebuilt without another search.
    /// </summary>
    public static Dictionary<Point, Point> ReachableCells(
        NavigationGrid navigation, int originX, int originY, int moveRange,
        HashSet<Point> occupied, out List<Point> cells)
    {
        var parents = new Dictionary<Point, Point>();
        cells = new List<Point>();
        var start = new Point(originX, originY);
        parents[start] = start;
        if (moveRange <= 0)
            return parents;

        var queue = new Queue<(Point Cell, int Steps)>();
        queue.Enqueue((start, 0));
        var dirs = new[] { new Point(1, 0), new Point(-1, 0), new Point(0, 1), new Point(0, -1) };
        while (queue.Count > 0)
        {
            var (cell, steps) = queue.Dequeue();
            if (steps >= moveRange)
                continue;
            foreach (var d in dirs)
            {
                var next = new Point(cell.X + d.X, cell.Y + d.Y);
                if (parents.ContainsKey(next))
                    continue;
                if (!navigation.IsWalkable(next.X, next.Y))
                    continue;
                if (occupied.Contains(next))
                    continue;
                parents[next] = cell;
                cells.Add(next);
                queue.Enqueue((next, steps + 1));
            }
        }
        cells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        return parents;
    }

    public static List<Point> RebuildPath(Dictionary<Point, Point> parents, Point goal)
    {
        var path = new List<Point>();
        if (!parents.ContainsKey(goal))
            return path;
        var current = goal;
        while (!parents[current].Equals(current))
        {
            path.Add(current);
            current = parents[current];
        }
        path.Reverse();
        return path;
    }

    /// <summary>
    /// Uses the engine's pure <see cref="AStarPathfinder"/> for the final path
    /// to a chosen cell, with living units stamped in as extra blocked cells.
    /// Falls back to the BFS parent chain if A* rejects the goal.
    /// </summary>
    public static List<Point> FindPath(
        NavigationGrid navigation, Point start, Point goal, HashSet<Point> occupied,
        Dictionary<Point, Point>? fallbackParents = null)
    {
        if (start == goal)
            return new List<Point>();

        var extra = new List<Point>();
        foreach (var cell in occupied)
            if (cell != start && cell != goal)
                extra.Add(cell);

        var result = AStarPathfinder.FindPath(navigation, start, goal, new AStarOptions
        {
            AllowDiagonals = false,
            ExtraBlockedCells = extra,
        });
        if (result.Status == PathStatus.Success && result.Cells.Count > 1)
        {
            var trimmed = new List<Point>(result.Cells.Count - 1);
            for (var i = 1; i < result.Cells.Count; i++)
                trimmed.Add(result.Cells[i]);
            return trimmed;
        }

        if (fallbackParents != null && fallbackParents.ContainsKey(goal))
            return RebuildPath(fallbackParents, goal);
        return new List<Point>();
    }
}
