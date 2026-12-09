using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 1 pure-A* coverage: straight-line, around-obstacle, unreachable,
/// corner-cut rejection, node-budget timeout and the blocked-goal ring search.
/// Grids are real Maps with hasCollider tile data (FixtureMapTests /
/// TileMapColliderSystemTests pattern) so the NavigationGrid seam is
/// exercised too.
/// </summary>
public class AStarPathfinderTests
{
    private static NavigationGrid MakeGrid(int width, int height, params (int X, int Y)[] blocked)
    {
        var solid = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Wall",
            TileSize = 32,
            hasCollider = true,
        };
        var database = new Database
        {
            Name = "PathDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[solid.AssetID] = solid;

        var map = new Map(width, height) { MapName = "PathGrid" };
        map.TileDatabase = database;

        foreach (var (x, y) in blocked)
        {
            map.SetTileData(x, y, (DataComponent)solid.Clone());
        }

        return new NavigationGrid(map);
    }

    /// <summary>Asserts Success plus structural validity of the cell path.</summary>
    private static void AssertValidPath(
        NavigationGrid grid,
        PathResult result,
        Point start,
        Point goal,
        bool allowDiagonals)
    {
        Assert.Equal(PathStatus.Success, result.Status);
        Assert.True(result.IsSuccess);
        Assert.NotEmpty(result.Cells);
        Assert.Equal(start, result.Cells[0]);
        Assert.Equal(goal, result.Cells[^1]);

        for (var i = 0; i < result.Cells.Count; i++)
        {
            Assert.True(grid.IsWalkable(result.Cells[i].X, result.Cells[i].Y), $"cell {result.Cells[i]} not walkable");

            if (i == 0)
                continue;

            var dx = result.Cells[i].X - result.Cells[i - 1].X;
            var dy = result.Cells[i].Y - result.Cells[i - 1].Y;
            Assert.True(Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1, $"step {i} is not a neighbor step");

            if (dx != 0 && dy != 0)
            {
                Assert.True(allowDiagonals, $"diagonal step {i} with diagonals disabled");
                var from = result.Cells[i - 1];
                Assert.True(grid.IsWalkable(from.X + dx, from.Y), $"corner cut at step {i} via ({from.X + dx},{from.Y})");
                Assert.True(grid.IsWalkable(from.X, from.Y + dy), $"corner cut at step {i} via ({from.X},{from.Y + dy})");
            }
        }
    }

    [Fact]
    public void OpenGridStraightLineFourNeighbors()
    {
        var grid = MakeGrid(10, 10);
        var options = new AStarOptions { AllowDiagonals = false };

        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(9, 0), options);

        AssertValidPath(grid, result, new Point(0, 0), new Point(9, 0), allowDiagonals: false);
        Assert.Equal(10, result.Cells.Count); // Manhattan distance + 1, no detours on an open row
    }

    [Fact]
    public void DiagonalsShortenOpenGridPath()
    {
        var grid = MakeGrid(10, 10);

        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(9, 9));

        AssertValidPath(grid, result, new Point(0, 0), new Point(9, 9), allowDiagonals: true);
        Assert.Equal(10, result.Cells.Count); // 9 octile-optimal diagonal steps
    }

    [Fact]
    public void PathRoutesAroundObstacle()
    {
        // Wall at x=3 with a gap in the last row; the direct row (y=2) is sealed.
        var blocked = new List<(int X, int Y)>();
        for (var y = 0; y < 4; y++)
            blocked.Add((3, y));
        var grid = MakeGrid(7, 5, blocked.ToArray());

        var result = AStarPathfinder.FindPath(grid, new Point(0, 2), new Point(6, 2));

        AssertValidPath(grid, result, new Point(0, 2), new Point(6, 2), allowDiagonals: true);
        Assert.DoesNotContain(new Point(3, 2), result.Cells);
        Assert.Contains(new Point(3, 4), result.Cells); // routed through the gap
    }

    [Fact]
    public void UnreachableGoalFails()
    {
        // Goal fully ringed by collider cells: no 4- or 8-neighbor escape
        // (corner-cutting prevention seals the diagonals too).
        var blocked = new List<(int X, int Y)>();
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx != 0 || dy != 0)
                    blocked.Add((5 + dx, 5 + dy));
            }
        }
        var grid = MakeGrid(10, 10, blocked.ToArray());

        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(5, 5));

        Assert.Equal(PathStatus.Failed, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Empty(result.Cells);
    }

    [Fact]
    public void CornerCutIsRejected()
    {
        // (1,0) and (0,1) blocked: the (0,0)→(1,1) diagonal would cut both.
        var grid = MakeGrid(3, 3, (1, 0), (0, 1));

        Assert.Equal(PathStatus.Failed, AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(1, 1)).Status);
        Assert.Equal(
            PathStatus.Failed,
            AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(1, 1), new AStarOptions { AllowDiagonals = false }).Status);

        // Positive control: unblock one adjacent orthogonal and the diagonal detour exists.
        var openGrid = MakeGrid(3, 3, (0, 1));
        var result = AStarPathfinder.FindPath(openGrid, new Point(0, 0), new Point(1, 1));
        AssertValidPath(openGrid, result, new Point(0, 0), new Point(1, 1), allowDiagonals: true);
    }

    [Fact]
    public void NodeBudgetExhaustionFails()
    {
        var grid = MakeGrid(64, 64);
        var tightBudget = new AStarOptions { MaxExpansions = 10 };

        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(63, 63), tightBudget);

        Assert.Equal(PathStatus.Failed, result.Status);
        Assert.Empty(result.Cells);

        // Control: the same query with the default budget succeeds.
        var defaultBudget = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(63, 63));
        Assert.Equal(PathStatus.Success, defaultBudget.Status);
    }

    [Fact]
    public void BlockedEndpointsFail()
    {
        var grid = MakeGrid(5, 5, (2, 2));

        Assert.Equal(PathStatus.Failed, AStarPathfinder.FindPath(grid, new Point(2, 2), new Point(4, 4)).Status);
        Assert.Equal(PathStatus.Failed, AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(2, 2)).Status);
    }

    [Fact]
    public void StartEqualsGoalReturnsSingleCell()
    {
        var grid = MakeGrid(5, 5);

        var result = AStarPathfinder.FindPath(grid, new Point(3, 2), new Point(3, 2));

        Assert.Equal(PathStatus.Success, result.Status);
        Assert.Single(result.Cells);
        Assert.Equal(new Point(3, 2), result.Cells[0]);
    }

    [Fact]
    public void OutOfBoundsEndpointsFail()
    {
        var grid = MakeGrid(5, 5);

        Assert.Equal(PathStatus.Failed, AStarPathfinder.FindPath(grid, new Point(-1, 0), new Point(4, 4)).Status);
        Assert.Equal(PathStatus.Failed, AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(5, 4)).Status);
    }

    [Fact]
    public void PathSmoothingCollapsesOpenGridToTwoWaypoints()
    {
        var grid = MakeGrid(10, 10);
        var smoothing = new AStarOptions { SmoothPath = true };

        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(9, 9), smoothing);

        Assert.Equal(PathStatus.Success, result.Status);
        Assert.Equal(2, result.Cells.Count); // whole staircase merged: start + goal
        Assert.Equal(new Point(0, 0), result.Cells[0]);
        Assert.Equal(new Point(9, 9), result.Cells[^1]);

        // Default is OFF (Phase 4 validates default-on): raw cell path stays.
        var raw = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(9, 9));
        Assert.Equal(10, raw.Cells.Count);
    }

    // ------------------------------------------------------------------
    // Blocked-goal ring search
    // ------------------------------------------------------------------

    [Fact]
    public void NearestWalkableReturnsCenterWhenWalkable()
    {
        var grid = MakeGrid(5, 5);

        var found = AStarPathfinder.FindNearestWalkableCell(grid, new Point(2, 2));

        Assert.Equal(new Point(2, 2), found);
    }

    [Fact]
    public void NearestWalkableFindsCardinalNeighbor()
    {
        // Center blocked; only the east neighbor of the ring is walkable.
        var grid = MakeGrid(5, 5, (2, 2), (1, 1), (2, 1), (3, 1), (1, 2), (1, 3), (2, 3), (3, 3));

        var found = AStarPathfinder.FindNearestWalkableCell(grid, new Point(2, 2));

        Assert.NotNull(found);
        Assert.Equal(new Point(3, 2), found);
        Assert.True(grid.IsWalkable(found.Value.X, found.Value.Y));
    }

    [Fact]
    public void NearestWalkableSearchesOutwardAcrossRings()
    {
        // Center + entire ring 1 blocked; the nearest walkable cells sit on
        // ring 2 at Manhattan 2 (the four cardinal cells). Scan order (row
        // major, ascending y then x) breaks the tie deterministically north.
        var blocked = new List<(int X, int Y)> { (3, 3) };
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                blocked.Add((3 + dx, 3 + dy));
            }
        }
        var grid = MakeGrid(8, 8, blocked.ToArray());

        var found = AStarPathfinder.FindNearestWalkableCell(grid, new Point(3, 3));

        Assert.NotNull(found);
        Assert.Equal(new Point(3, 1), found); // north cardinal, Manhattan 2 — first ring-2 cell at that distance in scan order
        Assert.True(grid.IsWalkable(found.Value.X, found.Value.Y));
    }

    [Fact]
    public void NearestWalkableHonorsMaxRadius()
    {
        // Everything is solid except (3,0), three cells north of the blocked
        // center: radius 2 finds nothing, radius 3 finds the escape.
        var blocked = new List<(int X, int Y)>();
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                if (x != 3 || y != 0)
                    blocked.Add((x, y));
            }
        }
        var grid = MakeGrid(8, 8, blocked.ToArray());

        Assert.Null(AStarPathfinder.FindNearestWalkableCell(grid, new Point(3, 3), maxRadius: 2));
        Assert.Equal(new Point(3, 0), AStarPathfinder.FindNearestWalkableCell(grid, new Point(3, 3), maxRadius: 3));
    }

    [Fact]
    public void NearestWalkableReturnsNullWhenFullyBlocked()
    {
        var blocked = new List<(int X, int Y)>();
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                blocked.Add((x, y));
            }
        }
        var grid = MakeGrid(4, 4, blocked.ToArray());

        Assert.Null(AStarPathfinder.FindNearestWalkableCell(grid, new Point(1, 1), maxRadius: 8));
    }
}
