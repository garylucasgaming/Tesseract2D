using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Managers;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using nkast.Aether.Physics2D.Dynamics;
using System.ComponentModel;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6b tilemap collider generation end to end: the play-mode gate, the
/// single static body per collision-enabled map, greedy fixture counts, the
/// incremental dirty-region patch and the switch/visibility/projection gates.
/// </summary>
public class TileMapColliderSystemTests
{
    private static (GameScene Scene, Map Map, TileDataComponent Row) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);

        var row = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Stone",
            TileSize = 32,
            hasCollider = true,
        };
        var database = new Database
        {
            Name = "ColliderDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[row.AssetID] = row;

        var map = new Map(4, 4) { MapName = "Colliders" };
        map.ContextScene = scene;
        map.TileDatabase = database;
        scene.SceneMaps = new BindingList<Map> { map };

        return (scene, map, row);
    }

    /// <summary>Marks one cell solid through the engine write seam (marks data-dirty).</summary>
    private static void PaintSolid(Map map, TileDataComponent row, int x, int y)
        => map.SetTileData(x, y, (DataComponent)row.Clone());

    private static void EraseSolid(Map map, int x, int y)
        => map.SetTileData(x, y, null);

    private static World World(GameScene scene) => scene.Physics.PhysicsSpace;

    [Fact]
    public void DefaultGateIsEnabledAndLegacyDataFinallyCollides()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 0);
        PaintSolid(map, row, 2, 2);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        var bodies = World(scene).BodyList;
        Assert.Single(bodies); // one tilemap collider body for the map
        Assert.Equal(2, bodies[0].FixtureList.Count); // isolated cells stay separate
        Assert.Equal(0f, bodies[0].Position.X, 4);
        Assert.Equal(0f, bodies[0].Position.Y, 4);
        Assert.Equal(BodyType.Static, bodies[0].BodyType);
    }

    [Fact]
    public void CollisionSwitchOffMeansNoColliders()
    {
        var (scene, map, row) = CreateScene();
        map.CollisionEnabled = false;
        PaintSolid(map, row, 0, 0);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Empty(World(scene).BodyList);
    }

    [Fact]
    public void EditModeTicksNeverCreateColliders()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 0);

        scene.TickUpdate(1f / 60f, playModeActive: false);
        Assert.Empty(World(scene).BodyList);

        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Single(World(scene).BodyList);
    }

    [Fact]
    public void FullRowCollapsesIntoOneFixture()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 1);
        PaintSolid(map, row, 1, 1);
        PaintSolid(map, row, 2, 1);
        PaintSolid(map, row, 3, 1);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Equal(1, World(scene).BodyList[0].FixtureList.Count);
    }

    [Fact]
    public void MapOriginBecomesBodyPosition()
    {
        var (scene, map, row) = CreateScene();
        map.Origin = new Microsoft.Xna.Framework.Vector2(640f, 320f);
        PaintSolid(map, row, 0, 0);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        var body = World(scene).BodyList[0];
        Assert.Equal(640f / 64f, body.Position.X, 4);
        Assert.Equal(320f / 64f, body.Position.Y, 4);
    }

    [Fact]
    public void ErasingACellSplitsTheRowRectIncrementally()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 1);
        PaintSolid(map, row, 1, 1);
        PaintSolid(map, row, 2, 1);
        PaintSolid(map, row, 3, 1);
        PaintSolid(map, row, 0, 3);
        PaintSolid(map, row, 1, 3);
        PaintSolid(map, row, 2, 3);
        PaintSolid(map, row, 3, 3);

        scene.TickUpdate(1f / 60f, playModeActive: true);
        var body = World(scene).BodyList[0];
        Assert.Equal(2, body.FixtureList.Count); // two full rows

        // The untouched row's fixture object must survive the patch.
        var untouched = body.FixtureList[1];

        // Erase one cell of row 1: only that row's rect is patched; the
        // untouched row 3 keeps its fixture.
        EraseSolid(map, 2, 1);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Equal(3, body.FixtureList.Count); // split row (2 rects) + row 3
        Assert.Contains(untouched, body.FixtureList); // row 3 was not rebuilt
    }

    [Fact]
    public void PaintingIntoARectRegionPatchesIt()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 1);
        PaintSolid(map, row, 1, 1);
        PaintSolid(map, row, 2, 1);

        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Equal(1, World(scene).BodyList[0].FixtureList.Count);

        // Extend the row: the ring re-merge produces one wider rect.
        PaintSolid(map, row, 3, 1);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Equal(1, World(scene).BodyList[0].FixtureList.Count);
    }

    [Fact]
    public void TurningTheSwitchOffAtRuntimeDetachesTheBody()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 0);
        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Single(World(scene).BodyList);

        map.CollisionEnabled = false;
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Empty(World(scene).BodyList);
    }

    [Fact]
    public void HiddenMapsHaveNoColliders()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 0);
        map.IsEnabled = false;

        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Empty(World(scene).BodyList);
    }

    [Fact]
    public void NonSquareProjectionsAreSkipped()
    {
        var (scene, map, row) = CreateScene();
        map.GridType = MapGridType.Isometric;
        PaintSolid(map, row, 0, 0);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Empty(World(scene).BodyList);
    }

    [Fact]
    public void RemovingTheMapFromTheScenePrunesItsBody()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 0);
        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Single(World(scene).BodyList);

        scene.SceneMaps.Remove(map);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Empty(World(scene).BodyList);
    }

    [Fact]
    public void ResetSimulationStatesDropsAllColliderBodies()
    {
        var (scene, map, row) = CreateScene();
        PaintSolid(map, row, 0, 0);
        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Single(World(scene).BodyList);

        // The simulation-stop hook (SystemsManager.ResetSimulationStates).
        scene.Systems.ResetSimulationStates();

        Assert.Empty(World(scene).BodyList);
    }
}
