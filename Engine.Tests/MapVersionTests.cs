using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 2: <see cref="Map"/>.Version bumps on every actual grid/data mutation
/// and stays put on no-ops (same-value writes, untouched maps). Pathfinding's
/// NavigationGrid wrapper keys its snapshot rebuilds off this counter, so an
/// under-bump would serve stale walkability and an over-bump would churn.
/// </summary>
public class MapVersionTests
{
    private static Database MakeDatabase()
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
            Name = "VersionDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[solid.AssetID] = solid;
        return database;
    }

    [Fact]
    public void UntouchedMap_StartsAtZeroAndNeverBumps()
    {
        var map = new Map(4, 4) { MapName = "Untouched" };

        Assert.Equal(0, map.Version);

        // Pure readers never mutate.
        _ = map.GetGridValue(0, 0);
        _ = map.GetTileData(0, 0);
        _ = map.IsCellColliderSolid(0, 0);
        _ = map.Width;
        _ = map.Height;

        Assert.Equal(0, map.Version);
    }

    [Fact]
    public void SetGridValue_BumpsOnChange_ButNotOnSameValue()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.SetGridValue(1, 1, 3);
        Assert.Equal(before + 1, map.Version);

        // Same-value write is a no-op for snapshot consumers.
        var afterChange = map.Version;
        map.SetGridValue(1, 1, 3);
        Assert.Equal(afterChange, map.Version);

        map.SetGridValue(1, 1, 0);
        Assert.Equal(afterChange + 1, map.Version);
    }

    [Fact]
    public void Resize_Bumps()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.Resize(6, 5);

        Assert.Equal(before + 1, map.Version);
    }

    [Fact]
    public void TileSize_BumpsOnChange_ButNotOnSameValue()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.TileSize = 64;
        Assert.Equal(before + 1, map.Version);

        var afterChange = map.Version;
        map.TileSize = 64;
        Assert.Equal(afterChange, map.Version);
    }

    [Fact]
    public void TileSetPath_BumpsOnChange_ButNotOnSameValue()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.TileSetPath = "tiles/sheet.png";
        Assert.Equal(before + 1, map.Version);

        var afterChange = map.Version;
        map.TileSetPath = "tiles/sheet.png";
        Assert.Equal(afterChange, map.Version);
    }

    [Fact]
    public void GridPropertySetter_Bumps()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.Grid = new int[8, 8];

        Assert.Equal(before + 1, map.Version);
    }

    [Fact]
    public void TileDataGridPropertySetter_Bumps()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.TileDataGrid = new DataComponent[4, 4];

        Assert.Equal(before + 1, map.Version);
    }

    [Fact]
    public void GridFlattenedSetter_Bumps()
    {
        var map = new Map(4, 4);
        var before = map.Version;

        map.GridFlattened = new List<int>(new int[16]);

        Assert.Equal(before + 1, map.Version);
    }

    [Fact]
    public void SetTileData_BumpsOnNewData_NoBumpOnSameInstance()
    {
        var map = new Map(4, 4) { TileDatabase = MakeDatabase() };
        var data = new TileDataComponent { AssetID = Guid.NewGuid(), DisplayName = "Wall", hasCollider = true };
        var before = map.Version;

        map.SetTileData(2, 2, data);
        Assert.Equal(before + 1, map.Version);

        // Writing the identical instance back is a no-op.
        var afterChange = map.Version;
        map.SetTileData(2, 2, data);
        Assert.Equal(afterChange, map.Version);

        // A different instance (per-cell clone) is a real change.
        map.SetTileData(2, 2, (DataComponent)((TileDataComponent)data).Clone());
        Assert.Equal(afterChange + 1, map.Version);
    }

    [Fact]
    public void SetTileData_WithNullDatabase_IsANoOpAndNeverBumps()
    {
        var map = new Map(4, 4); // TileDatabase stays null (graceful degrade)
        var before = map.Version;

        map.SetTileData(0, 0, new TileDataComponent { AssetID = Guid.NewGuid(), hasCollider = true });

        Assert.Equal(before, map.Version);
    }

    [Fact]
    public void RebuildTileDataGrid_BumpsWhenItStampsData()
    {
        var map = new Map(4, 4) { TileDatabase = MakeDatabase() };
        map.SetGridValue(0, 0, 1);
        map.TileIndexDataDictionary = new Dictionary<int, DataComponent>
        {
            { 1, new TileDataComponent { AssetID = Guid.NewGuid(), DisplayName = "Wall", hasCollider = true } },
        };
        var before = map.Version;

        // Rebuild re-stamps fresh per-cell clones → real data writes → bump.
        map.RebuildTileDataGrid();

        Assert.True(map.Version > before);
    }
}
