using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Doc 35 §4.2: <see cref="GridFootprintOccupancyComponent"/> /
/// <see cref="GridFootprintOccupancySystem"/> — multi-cell registration on a
/// tile map, verbatim tile snapshot/restore (never hardcoded replacement
/// tiles), and <see cref="Map.Version"/> bumps driven by the real cell writes.
/// </summary>
public sealed class GridFootprintOccupancyTests
{
    private sealed class TestTileRow : TileDataComponent
    {
    }

    private static (GameScene Scene, Map Map, Database TileDb) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var map = scene.ActiveMap; // scene guarantees one default map

        var tileDb = new Database { Name = "TileDb", DatabaseType = nameof(TileDataComponent) };
        scene.Database.Databases.Add(tileDb);
        // Map.SetTileData/GetTileData resolve rows through the map's tile database.
        map.TileDatabase = tileDb;

        return (scene, map, tileDb);
    }

    private static TestTileRow AddTileRow(Database tileDb, string name, bool hasCollider)
    {
        var row = new TestTileRow { DisplayName = name, TileSize = 32, hasCollider = hasCollider };
        tileDb.ComponentDatabase[row.AssetID] = row;
        return row;
    }

    private static (GameObject Building, GridFootprintOccupancyComponent Footprint) SpawnBuilding(
        GameScene scene, float x, float y)
    {
        var building = scene.Spawn("Building", x, y);
        var footprint = building.AddComponent<GridFootprintOccupancyComponent>();
        return (building, footprint);
    }

    [Fact]
    public void AutoRegisterWritesFootprintCellsAndBumpsMapVersion()
    {
        var (scene, map, _) = CreateScene();
        var (_, footprint) = SpawnBuilding(scene, 96f, 128f); // cell (3, 4) at TileSize 32
        footprint.Width = 2;
        footprint.Height = 2;
        footprint.OccupiedTileValue = 7;

        var versionBefore = map.Version;
        Assert.False(footprint.IsRegistered);

        scene.Update(0.1f, playModeActive: true);

        Assert.True(footprint.IsRegistered);
        Assert.Equal((3, 4), footprint.AnchorCell);
        for(var y = 4; y <= 5; y++)
        {
            for(var x = 3; x <= 4; x++)
            {
                Assert.Equal(7, map.GetGridValue(x, y));
            }
        }

        // Cells outside the footprint stay untouched.
        Assert.Equal(0, map.GetGridValue(2, 4));
        Assert.Equal(0, map.GetGridValue(5, 4));
        Assert.Equal(0, map.GetGridValue(3, 3));

        Assert.Equal(versionBefore + 4, map.Version); // 4 changed cells (same-value writes would not bump)
    }

    [Fact]
    public void UnregisterRestoresOriginalTilesVerbatimAndBumpsVersion()
    {
        var (scene, map, tileDb) = CreateScene();
        var dirt = AddTileRow(tileDb, "Dirt", hasCollider: false);
        map.SetGridValue(3, 4, 5);            // authored base tiles differ per cell
        map.SetGridValue(4, 4, 9);
        map.SetTileData(3, 4, dirt);          // authored tile data must survive

        var (_, footprint) = SpawnBuilding(scene, 96f, 128f);
        footprint.Width = 2;
        footprint.Height = 1;
        footprint.OccupiedTileValue = 7;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(7, map.GetGridValue(3, 4));
        var versionAfterRegister = map.Version;

        footprint.RequestUnregister();
        scene.Update(0.1f, playModeActive: true);

        Assert.False(footprint.IsRegistered);
        Assert.Null(footprint.RegisteredMap);
        Assert.Equal(5, map.GetGridValue(3, 4));
        Assert.Equal(9, map.GetGridValue(4, 4));
        Assert.True(ReferenceEquals(dirt, map.GetTileData(3, 4))); // verbatim restore, not "dirt by name"
        Assert.Equal(versionAfterRegister + 2, map.Version); // two real grid restores; tile data was untouched → no bump
    }

    [Fact]
    public void OccupiedTileDataBindingMakesCellsSolidAndRestoreClearsIt()
    {
        var (scene, map, tileDb) = CreateScene();
        var wall = AddTileRow(tileDb, "Wall", hasCollider: true);

        var (_, footprint) = SpawnBuilding(scene, 96f, 128f);
        footprint.Width = 2;
        footprint.Height = 2;
        footprint.OccupiedTileDataDatabase = "TileDb";
        footprint.OccupiedTileDataName = "Wall";

        scene.Update(0.1f, playModeActive: true);

        for(var y = 4; y <= 5; y++)
        {
            for(var x = 3; x <= 4; x++)
            {
                Assert.True(map.IsCellColliderSolid(x, y), $"cell ({x}, {y}) should be solid");
            }
        }

        Assert.False(map.IsCellColliderSolid(5, 4)); // outside the footprint

        footprint.RequestUnregister();
        scene.Update(0.1f, playModeActive: true);
        Assert.False(map.IsCellColliderSolid(3, 4));
    }

    [Fact]
    public void DisablingTheComponentAutoUnregistersAndRestores()
    {
        var (scene, map, _) = CreateScene();
        var (_, footprint) = SpawnBuilding(scene, 96f, 128f);
        footprint.OccupiedTileValue = 3;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(3, map.GetGridValue(3, 4));

        footprint.isEnabled = false;
        scene.Update(0.1f, playModeActive: true);

        Assert.False(footprint.IsRegistered);
        Assert.Equal(0, map.GetGridValue(3, 4));
    }

    [Fact]
    public void OnDestroyRestoresCellsOutsideTheUpdateLoop()
    {
        var (scene, map, _) = CreateScene();
        var (building, footprint) = SpawnBuilding(scene, 96f, 128f);
        footprint.OccupiedTileValue = 3;

        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(3, map.GetGridValue(3, 4));

        building.Destroy(); // no further scene.Update

        Assert.Equal(0, map.GetGridValue(3, 4));
        Assert.False(footprint.IsRegistered);
    }

    [Fact]
    public void IsAreaOccupiedDetectsRegisteredFootprints()
    {
        var (scene, map, _) = CreateScene();
        var (_, footprint) = SpawnBuilding(scene, 96f, 128f); // (3, 4), 2x2
        footprint.Width = 2;
        footprint.Height = 2;

        var system = scene.Systems.gridFootprintOccupancySystem;
        Assert.False(system.IsAreaOccupied(map, 3, 4, 1, 1)); // not registered yet

        scene.Update(0.1f, playModeActive: true);

        Assert.True(system.IsAreaOccupied(map, 3, 4, 1, 1));
        Assert.True(system.IsAreaOccupied(map, 4, 5, 1, 1));
        Assert.False(system.IsAreaOccupied(map, 6, 6, 1, 1));

        footprint.RequestUnregister();
        scene.Update(0.1f, playModeActive: true);
        Assert.False(system.IsAreaOccupied(map, 3, 4, 1, 1));
    }

    [Fact]
    public void ExplicitOriginAnchorsWithoutATransformPosition()
    {
        var (scene, map, _) = CreateScene();
        var (_, footprint) = SpawnBuilding(scene, 500f, 500f); // transform off the intended area
        footprint.UseExplicitOrigin = true;
        footprint.OriginCellX = 6;
        footprint.OriginCellY = 7;
        footprint.OccupiedTileValue = 4;

        scene.Update(0.1f, playModeActive: true);

        Assert.Equal((6, 7), footprint.AnchorCell);
        Assert.Equal(4, map.GetGridValue(6, 7));
        Assert.Equal(0, map.GetGridValue(5, 7)); // transform position cell untouched
    }
}
