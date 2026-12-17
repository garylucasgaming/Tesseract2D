using Engine.Core.Gameplay.Pathfinding;
using Xunit;

namespace Engine.Tests;

public class LayeredNavigationGridTests
{
    private static LayeredNavigationGrid OpenGrid(int width, int height, int layers)
    {
        var grid = new LayeredNavigationGrid(width, height, layers);
        for (int z = 0; z < layers; z++)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                    grid.SetCell(x, y, z, walkable: true);
            }
        }
        return grid;
    }

    [Fact]
    public void FlatPathAvoidsBlockedCells()
    {
        var grid = OpenGrid(5, 5, 1);
        for (int y = 0; y < 4; y++)
            grid.SetCell(2, y, 0, walkable: false);

        var start = new LayeredCell(0, 0, 0);
        var goal = new LayeredCell(4, 0, 0);
        var path = grid.FindPath(start, goal);

        Assert.NotNull(path);
        Assert.Equal(start, path![0]);
        Assert.Equal(goal, path[^1]);
        foreach (var cell in path)
        {
            Assert.True(grid.IsWalkable(cell.X, cell.Y, cell.Z), $"blocked cell on path: {cell}");
            Assert.False(cell.X == 2 && cell.Y < 4, $"wall cell on path: {cell}");
        }
    }

    [Fact]
    public void CornerCuttingIsPreventedForDiagonals()
    {
        var grid = new LayeredNavigationGrid(2, 2, 1);
        grid.SetCell(0, 0, 0, walkable: true);
        grid.SetCell(1, 1, 0, walkable: true);
        // Both orthogonal neighbors of the diagonal are blocked.
        grid.SetCell(1, 0, 0, walkable: false);
        grid.SetCell(0, 1, 0, walkable: false);

        var path = grid.FindPath(new LayeredCell(0, 0, 0), new LayeredCell(1, 1, 0), allowDiagonals: true);
        Assert.Null(path);
    }

    [Fact]
    public void CrossLayerPathMovesVerticallyOnlyAtSlope()
    {
        var grid = OpenGrid(3, 2, 2);
        grid.SetCell(2, 0, 0, walkable: true, isSlope: true);

        var start = new LayeredCell(0, 0, 0);
        var goal = new LayeredCell(0, 0, 1);
        var path = grid.FindPath(start, goal);

        Assert.NotNull(path);
        Assert.Equal(start, path![0]);
        Assert.Equal(goal, path[^1]);
        Assert.Contains(path, c => c.Z == 0);
        Assert.Contains(path, c => c.Z == 1);

        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            if (a.Z != b.Z)
            {
                Assert.Equal(a.X, b.X);
                Assert.Equal(a.Y, b.Y);
                Assert.Equal(2, a.X);
                Assert.Equal(0, a.Y);
                Assert.True(grid.IsSlope(a.X, a.Y, a.Z) || grid.IsSlope(b.X, b.Y, b.Z));
            }
        }
    }

    [Fact]
    public void NoPathBetweenLayersWithoutSlope()
    {
        var grid = OpenGrid(3, 3, 2);
        var path = grid.FindPath(new LayeredCell(0, 0, 0), new LayeredCell(0, 0, 1));
        Assert.Null(path);
    }

    [Fact]
    public void VerticalWaypointsCarryZ()
    {
        var grid = OpenGrid(2, 1, 3);
        grid.SetCell(0, 0, 0, walkable: true, isSlope: true);
        grid.SetCell(0, 0, 1, walkable: true, isSlope: true);

        var path = grid.FindPath(new LayeredCell(0, 0, 0), new LayeredCell(0, 0, 2));
        Assert.NotNull(path);
        Assert.Equal(new[] { 0, 1, 2 }, path!.Select(c => c.Z).ToArray());
        Assert.All(path, c => Assert.Equal(0, c.X));
        Assert.All(path, c => Assert.Equal(0, c.Y));
    }

    [Fact]
    public void FindNearestWalkableFindsClosestCellOnSameLayer()
    {
        var grid = new LayeredNavigationGrid(5, 5, 2);
        grid.SetCell(2, 2, 0, walkable: true);
        // A walkable cell on another layer must not be returned.
        grid.SetCell(1, 1, 1, walkable: true);

        var nearest = grid.FindNearestWalkable(0, 0, 0, maxRadius: 3);
        Assert.Equal(new LayeredCell(2, 2, 0), nearest);

        Assert.Null(grid.FindNearestWalkable(0, 0, 0, maxRadius: 1));
        Assert.Equal(new LayeredCell(1, 1, 1), grid.FindNearestWalkable(0, 0, 1, maxRadius: 1));
    }

    [Fact]
    public void FindNearestWalkableReturnsSelfWhenWalkableAndNullWhenNone()
    {
        var grid = new LayeredNavigationGrid(3, 3, 1);
        grid.SetCell(1, 1, 0, walkable: true);
        Assert.Equal(new LayeredCell(1, 1, 0), grid.FindNearestWalkable(1, 1, 0));

        var empty = new LayeredNavigationGrid(3, 3, 1);
        Assert.Null(empty.FindNearestWalkable(1, 1, 0, maxRadius: 6));
    }
}
