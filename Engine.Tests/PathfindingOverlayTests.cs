using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 2: <see cref="AStarOptions.ExtraBlockedCells"/> — the per-query
/// agent-overlap overlay. Overlay cells are walls for traversal, but the goal
/// cell itself stays enterable (no reservations, decision-8 caveat).
/// </summary>
public class PathfindingOverlayTests
{
    private static NavigationGrid MakeGrid(int width, int height)
    {
        // No tile data → every in-bounds cell walkable (graceful degrade).
        var map = new Map(width, height) { MapName = "OverlayGrid" };
        return new NavigationGrid(map);
    }

    [Fact]
    public void WithoutOverlay_PathIsDirect()
    {
        var grid = MakeGrid(5, 1);
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(4, 0));

        Assert.Equal(PathStatus.Success, result.Status);
    }

    [Fact]
    public void Overlay_CutsOffTheOnlyRoute_Fails()
    {
        var grid = MakeGrid(5, 1);

        // Single row: blocking the middle cell removes all traversal routes.
        var options = new AStarOptions { ExtraBlockedCells = new[] { new Point(2, 0) } };
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(4, 0), options);

        Assert.Equal(PathStatus.Failed, result.Status);
    }

    [Fact]
    public void Overlay_ForcesDetourAroundOccupiedCells()
    {
        var grid = MakeGrid(3, 3);

        // The center cell is occupied but never the only route: A* must route
        // around it rather than through it.
        var options = new AStarOptions { ExtraBlockedCells = new[] { new Point(1, 1) } };
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(2, 2), options);

        Assert.Equal(PathStatus.Success, result.Status);
        foreach(var cell in result.Cells)
            Assert.NotEqual(new Point(1, 1), cell);
    }

    [Fact]
    public void Overlay_GoalCellStaysEnterable()
    {
        var grid = MakeGrid(3, 3);

        // Another agent stands ON the goal: the goal remains reachable (no
        // reservations — nearest-walkable already ran on the base grid).
        var options = new AStarOptions { ExtraBlockedCells = new[] { new Point(2, 2) } };
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(2, 2), options);

        Assert.Equal(PathStatus.Success, result.Status);
        Assert.Equal(new Point(2, 2), result.Cells[result.Cells.Count - 1]);
    }

    [Fact]
    public void Overlay_EmptyOrNullBehavesLikeNoOverlay()
    {
        var grid = MakeGrid(5, 1);

        var empty = AStarPathfinder.FindPath(
            grid, new Point(0, 0), new Point(4, 0),
            new AStarOptions { ExtraBlockedCells = Array.Empty<Point>() });
        var none = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(4, 0));

        Assert.Equal(none.Status, empty.Status);
        Assert.Equal(none.Cells.Count, empty.Cells.Count);
    }

    // ------------------------------------------------------------------
    // Phase 4: the LOS smoothing pass must honor the overlay too
    // ------------------------------------------------------------------

    [Fact]
    public void Overlay_BlocksSmoothingSegmentBetweenMutuallyVisibleWaypoints()
    {
        var grid = MakeGrid(5, 2);

        // 4-neighbor route dips to row 1 around the occupied cell. Without
        // overlay-aware smoothing the pass would merge (0,0) → (4,0) into one
        // straight segment that clips (2,0) — the exact Phase 3 defect.
        var options = new AStarOptions
        {
            SmoothPath = true,
            AllowDiagonals = false,
            ExtraBlockedCells = new[] { new Point(2, 0) },
        };
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(4, 0), options);

        Assert.Equal(PathStatus.Success, result.Status);
        Assert.Equal(new Point(0, 0), result.Cells[0]);
        Assert.Equal(new Point(4, 0), result.Cells[^1]);
        // The only 2-waypoint form is the straight (0,0)→(4,0) line, which
        // crosses (2,0): a correct smoothing needs an intermediate waypoint.
        Assert.True(result.Cells.Count > 2,
            $"smoothing merged across the overlay cell: {string.Join(' ', result.Cells)}");
        foreach (var cell in result.Cells)
            Assert.NotEqual(new Point(2, 0), cell);
    }

    [Fact]
    public void Overlay_Absent_SmoothingStillMergesTheSameCorridor()
    {
        var grid = MakeGrid(5, 2);

        var options = new AStarOptions { SmoothPath = true, AllowDiagonals = false };
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(4, 0), options);

        Assert.Equal(PathStatus.Success, result.Status);
        Assert.Equal(2, result.Cells.Count); // unobstructed straight run merges
        Assert.Equal(new Point(0, 0), result.Cells[0]);
        Assert.Equal(new Point(4, 0), result.Cells[^1]);
    }

    [Fact]
    public void Overlay_GoalCellNeverBlocksSmoothing()
    {
        var grid = MakeGrid(5, 1);

        // The goal cell itself is occupied: traversal keeps it enterable, so
        // smoothing must still merge the straight run all the way onto it.
        var options = new AStarOptions
        {
            SmoothPath = true,
            ExtraBlockedCells = new[] { new Point(4, 0) },
        };
        var result = AStarPathfinder.FindPath(grid, new Point(0, 0), new Point(4, 0), options);

        Assert.Equal(PathStatus.Success, result.Status);
        Assert.Equal(2, result.Cells.Count);
        Assert.Equal(new Point(4, 0), result.Cells[^1]);
    }
}
