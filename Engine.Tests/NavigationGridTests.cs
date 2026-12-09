using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 1 NavigationGrid coverage: snapshot walkability (empty / collider /
/// unresolved-data cells), the explicit Rebuild seam, world↔cell round trips
/// (Square default — v1 targets the Square ActiveMap — plus an Isometric
/// variant since the projection comes free via MapGridMath) and the
/// Map.Origin offset contract.
/// </summary>
public class NavigationGridTests
{
    private static Database MakeDatabaseWithSolidTile(out TileDataComponent solid)
    {
        solid = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Stone",
            TileSize = 32,
            hasCollider = true,
        };
        var database = new Database
        {
            Name = "NavDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[solid.AssetID] = solid;
        return database;
    }

    private static void PaintSolid(Map map, TileDataComponent solid, int x, int y)
        => map.SetTileData(x, y, (DataComponent)solid.Clone());

    [Fact]
    public void FreshMapCellsAreWalkable()
    {
        var map = new Map(6, 4);
        var grid = new NavigationGrid(map);

        Assert.Equal(6, grid.Width);
        Assert.Equal(4, grid.Height);
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                Assert.True(grid.IsWalkable(x, y), $"({x},{y}) should be walkable");
                Assert.False(grid.IsBlocked(x, y));
            }
        }
    }

    [Fact]
    public void ColliderCellsAreBlockedOthersWalkable()
    {
        var database = MakeDatabaseWithSolidTile(out var solid);
        var map = new Map(5, 5) { MapName = "Nav" };
        map.TileDatabase = database;
        PaintSolid(map, solid, 1, 1);
        PaintSolid(map, solid, 2, 3);

        var grid = new NavigationGrid(map);

        Assert.False(grid.IsWalkable(1, 1));
        Assert.True(grid.IsBlocked(1, 1));
        Assert.False(grid.IsWalkable(2, 3));
        // Everything else stays walkable, including cells with no data at all.
        Assert.True(grid.IsWalkable(0, 0));
        Assert.True(grid.IsWalkable(4, 4));
        Assert.True(grid.IsWalkable(2, 1));
    }

    [Fact]
    public void RebuildPicksUpTileDataChanges()
    {
        var database = MakeDatabaseWithSolidTile(out var solid);
        var map = new Map(4, 4);
        map.TileDatabase = database;

        var grid = new NavigationGrid(map);
        Assert.True(grid.IsWalkable(2, 2)); // snapshot taken before the paint

        PaintSolid(map, solid, 2, 2);
        Assert.True(grid.IsWalkable(2, 2)); // still stale — snapshots don't live-update

        grid.Rebuild();
        Assert.False(grid.IsWalkable(2, 2)); // explicit rebuild refreshes
    }

    [Fact]
    public void UnresolvedTileDataStaysWalkable()
    {
        // Graceful degrade: SetTileData no-ops without a TileDatabase, and the
        // snapshot treats absent/unresolvable data as walkable (no throw).
        var map = new Map(4, 4);
        map.SetTileData(1, 1, new TileDataComponent { AssetID = Guid.NewGuid(), hasCollider = true });

        var grid = new NavigationGrid(map);

        Assert.True(grid.IsWalkable(1, 1));
        Assert.Equal(16, CountWalkable(grid));
    }

    [Fact]
    public void OutOfBoundsIsNeverWalkable()
    {
        var grid = new NavigationGrid(new Map(4, 4));

        Assert.False(grid.IsWalkable(-1, 0));
        Assert.False(grid.IsWalkable(0, -1));
        Assert.False(grid.IsWalkable(4, 0));
        Assert.False(grid.IsWalkable(0, 4));
        Assert.False(grid.IsBlocked(-1, 0)); // outside the grid, not "blocked"
    }

    [Fact]
    public void WorldCellRoundTripSquareDefault()
    {
        // Square is the default/legacy projection (v1 target). CellToWorld is
        // the cell CENTER; picking it back must return the same cell.
        var map = new Map(8, 6);
        var grid = new NavigationGrid(map);
        var tileSize = map.TileSize; // flows from GameWorldManager.TileSize in the Map ctor

        Assert.Equal(MapGridType.Square, grid.GridType);

        foreach (var cell in new[] { new Point(0, 0), new Point(3, 2), new Point(7, 5) })
        {
            var center = grid.CellToWorld(cell);
            Assert.Equal(cell.X * tileSize + tileSize * 0.5f, center.X, 4);
            Assert.Equal(cell.Y * tileSize + tileSize * 0.5f, center.Y, 4);
            Assert.Equal(cell, grid.WorldToCell(center));
        }
    }

    [Fact]
    public void WorldCellRoundTripIsometricProjection()
    {
        // Iso math comes free via MapGridMath delegation; cell centers still
        // round-trip through the diamond picking inverse.
        var map = new Map(6, 6) { GridType = MapGridType.Isometric };
        var grid = new NavigationGrid(map);

        Assert.Equal(MapGridType.Isometric, grid.GridType);

        foreach (var cell in new[] { new Point(0, 0), new Point(2, 3), new Point(5, 5), new Point(0, 5) })
        {
            Assert.Equal(cell, grid.WorldToCell(grid.CellToWorld(cell)));
        }
    }

    [Fact]
    public void WorldCellRoundTripDualGridUsesLogicalCells()
    {
        // DualGrid logical cells (the walkable lattice) share the Square world
        // rects; display tiles are render-only and offset by half a tile, so
        // CellToWorld must NOT use the display-quad projection.
        var map = new Map(5, 5) { GridType = MapGridType.DualGrid };
        var grid = new NavigationGrid(map);
        var tileSize = map.TileSize;

        foreach (var cell in new[] { new Point(0, 0), new Point(2, 2), new Point(4, 4) })
        {
            var center = grid.CellToWorld(cell);
            Assert.Equal(cell.X * tileSize + tileSize * 0.5f, center.X, 4);
            Assert.Equal(cell.Y * tileSize + tileSize * 0.5f, center.Y, 4);
            Assert.Equal(cell, grid.WorldToCell(center));
        }
    }

    [Fact]
    public void WorldToCellRespectsMapOrigin()
    {
        // All world coords are scene coords; NavigationGrid subtracts the
        // authored Map.Origin itself before projecting (map-relative contract).
        var map = new Map(4, 4) { Origin = new Vector2(100f, 50f) };
        var grid = new NavigationGrid(map);
        var tileSize = map.TileSize;

        var center = grid.CellToWorld(new Point(1, 2));
        Assert.Equal(100f + 1 * tileSize + tileSize * 0.5f, center.X, 4);
        Assert.Equal(50f + 2 * tileSize + tileSize * 0.5f, center.Y, 4);
        Assert.Equal(new Point(1, 2), grid.WorldToCell(center));
    }

    [Fact]
    public void WorldToCellOutsideGridReturnsNull()
    {
        var map = new Map(4, 4);
        var grid = new NavigationGrid(map);
        var tileSize = map.TileSize;

        // Beyond the far edges.
        Assert.Null(grid.WorldToCell(new Vector2(4 * tileSize + 1f, tileSize * 0.5f)));
        Assert.Null(grid.WorldToCell(new Vector2(tileSize * 0.5f, 4 * tileSize + 1f)));
        // Negative map-relative coordinates are rejected, never truncated into cell 0.
        Assert.Null(grid.WorldToCell(new Vector2(-1f, tileSize * 0.5f)));
        Assert.Null(grid.WorldToCell(new Vector2(tileSize * 0.5f, -0.5f)));
        // Origin offsets apply to the rejection too.
        map.Origin = new Vector2(2 * tileSize, 0f);
        Assert.Null(grid.WorldToCell(new Vector2(2 * tileSize - 1f, tileSize * 0.5f))); // map-relative x = -1
        Assert.Equal(new Point(0, 0), grid.WorldToCell(new Vector2(2.5f * tileSize, tileSize * 0.5f)));
    }

    [Fact]
    public void WorldToCellFloorsWithinTile()
    {
        var map = new Map(4, 4);
        var grid = new NavigationGrid(map);
        var tileSize = map.TileSize;

        Assert.Equal(new Point(0, 0), grid.WorldToCell(Vector2.Zero));
        Assert.Equal(new Point(0, 0), grid.WorldToCell(new Vector2(tileSize - 0.1f, 0.1f)));
        Assert.Equal(new Point(2, 1), grid.WorldToCell(new Vector2(2.2f * tileSize, 1.2f * tileSize)));
    }

    private static int CountWalkable(NavigationGrid grid)
    {
        var count = 0;
        for (var y = 0; y < grid.Height; y++)
        {
            for (var x = 0; x < grid.Width; x++)
            {
                if (grid.IsWalkable(x, y))
                    count++;
            }
        }

        return count;
    }
}
