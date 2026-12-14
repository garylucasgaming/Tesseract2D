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
    public void KinematicCharacterLoopLandsOnTilemapFloor()
    {
        // Reproduces the aitest3 platformer setup end to end: an 18px-tile map
        // with a painted floor row, and a CharacterController-driven player with
        // a Dynamic physics body + box collider. The transform -> teleport ->
        // Step -> push-out loop must hold the player on the tilemap floor
        // instead of falling through it.
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);

        var row = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Dirt",
            TileSize = 18,
            hasCollider = true,
        };
        var database = new Database
        {
            Name = "Tiles",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[row.AssetID] = row;

        var map = new Map(8, 24) { MapName = "Level1", TileSize = 18 };
        map.ContextScene = scene;
        map.TileDatabase = database;
        scene.SceneMaps = new BindingList<Map> { map };
        for (var x = 0; x < 8; x++)
            PaintSolid(map, row, x, 20); // floor row: top edge at 20 * 18 = 360px

        var player = scene.Spawn("Player", 41f, 313f);
        player.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            ignoreGravity = true,
            fixedRotation = true,
        });
        player.AddComponent(new BoxColliderComponent
        {
            Size = new Microsoft.Xna.Framework.Vector2(12f, 20f),
            Offset = new Microsoft.Xna.Framework.Vector2(6f, 4f),
        });
        player.AddComponent(new CharacterControllerComponent
        {
            UseGravity = true,
            Gravity = 980f,
            MaxFallSpeed = 1000f,
        });

        // FrontendGame's loop shape: a variable-delta frame Update (the
        // CharacterController integrates velocity into the transform) plus
        // fixed 1/60 ticks (TileMapColliderSystem attaches, PhysicsSystem
        // teleports the body to the transform, steps, and syncs back).
        var accumulator = 0f;
        for (var frame = 0; frame < 240; frame++)
        {
            scene.Update(1f / 60f, playModeActive: true);
            accumulator += 1f / 60f;
            while (accumulator >= 1f / 60f)
            {
                scene.TickUpdate(1f / 60f, playModeActive: true);
                accumulator -= 1f / 60f;
            }
        }

        var transform = player.GetComponent<TransformComponent>();
        // Collider bottom = transform.Y + Offset.Y + Height/2 = Y + 14; resting
        // on the floor top means Y ~= 346. Falling through means Y keeps
        // growing past the floor band (360-378px).
        Assert.InRange(transform.WorldPosition.Y, 330f, 385f);
    }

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
