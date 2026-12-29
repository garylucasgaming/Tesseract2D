using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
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
    public void DualGridProjectionsAreSkipped()
    {
        var (scene, map, row) = CreateScene();
        map.GridType = MapGridType.DualGrid;
        PaintSolid(map, row, 0, 0);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Empty(World(scene).BodyList);
    }

    [Fact]
    public void IsoSolidCellsGetOneDiamondFixtureEach()
    {
        var (scene, map, row) = CreateScene();
        map.GridType = MapGridType.Isometric;
        PaintSolid(map, row, 0, 0);
        PaintSolid(map, row, 2, 2);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        var bodies = World(scene).BodyList;
        Assert.Single(bodies);
        Assert.Equal(2, bodies[0].FixtureList.Count); // one diamond per solid cell
        Assert.All(bodies[0].FixtureList, fixture => Assert.IsType<nkast.Aether.Physics2D.Collision.Shapes.PolygonShape>(fixture.Shape));
    }

    [Fact]
    public void IsoDiamondFootprintMatchesTheRenderProjection()
    {
        var (scene, map, row) = CreateScene();
        map.GridType = MapGridType.Isometric;
        PaintSolid(map, row, 1, 0);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        var body = World(scene).BodyList[0];
        var shape = Assert.IsType<nkast.Aether.Physics2D.Collision.Shapes.PolygonShape>(body.FixtureList[0].Shape);
        Assert.Equal(4, shape.Vertices.Count);

        // Cell (1,0) bounding box: topLeft = ((1-0)*32/2, (1+0)*32/2) = (16,16),
        // diamond corners at (32,16), (48,32), (32,48), (16,32) map-relative px,
        // divided by PPM 64 (fixture coords are body-local, body at Origin 0).
        // Aether's polygon setup may reorder/rebase the vertex list, so match
        // the corner SET (each expected corner present within tolerance).
        var expected = new List<(float X, float Y)>
        {
            (32f / 64f, 16f / 64f),
            (48f / 64f, 32f / 64f),
            (32f / 64f, 48f / 64f),
            (16f / 64f, 32f / 64f),
        };

        foreach(var corner in expected)
        {
            Assert.Contains(shape.Vertices, v =>
                Math.Abs(v.X - corner.X) < 0.002f && Math.Abs(v.Y - corner.Y) < 0.002f);
        }
    }

    [Fact]
    public void IsoPaintAndErasePatchCellFixturesIncrementally()
    {
        var (scene, map, row) = CreateScene();
        map.GridType = MapGridType.Isometric;
        PaintSolid(map, row, 0, 0);
        PaintSolid(map, row, 1, 0);

        scene.TickUpdate(1f / 60f, playModeActive: true);
        var body = World(scene).BodyList[0];
        Assert.Equal(2, body.FixtureList.Count);

        // Cells are created in y-then-x order, so [0] is cell (0,0) — the one
        // the erase must not touch.
        var untouched = body.FixtureList[0];

        EraseSolid(map, 1, 0);
        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Equal(1, body.FixtureList.Count);
        Assert.Contains(untouched, body.FixtureList); // cell (0,0) kept its fixture

        PaintSolid(map, row, 1, 0);
        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Equal(2, body.FixtureList.Count);
    }

    [Fact]
    public void IsoDiamondRowHoldsAFallingBall()
    {
        // The winding of the hand-built diamond polygon must be correct: a
        // dynamic ball dropped onto a row of iso diamonds lands on it (wrong
        // winding would invert the collision normals and eject/tunnel the
        // ball straight through). The diamond sawtooth is a 45° slope and the
        // tile fixtures carry friction 0.2, so the ball SLIDES along the
        // surface — the assertion window covers the riding phase only.
        var (scene, map, row) = CreateScene();
        map.GridType = MapGridType.Isometric;
        map.TileSize = 32;
        for(var x = 0; x < 10; x++)
            PaintSolid(map, row, x, 3);

        // Ball above the strip (cells (x,3) diamonds: surface at y ≈ 48..128px
        // map-relative over the strip's X range).
        var ball = scene.Spawn("Ball", -24f, 40f);
        ball.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            fixedRotation = true,
        });
        ball.AddComponent(new CircleColliderComponent { Radius = 5f, friction = 2f });

        // GravityMagnitude/Gravity are stored settings; the live Aether world
        // gets the vector directly (PhysicsManager only writes it at ctor).
        scene.Physics.PhysicsSpace.Gravity = new Vector2(0f, 12f);

        for(var frame = 0; frame < 30; frame++)
            scene.TickUpdate(1f / 60f, playModeActive: true);

        // Half a second in: the ball is still on/near the strip surface —
        // not ejected upward (Y < 40 would mean wrong-facing normals pushed
        // it) and not tunneled below (Y > 115 would mean it fell through).
        var transform = ball.GetComponent<TransformComponent>()!;
        Assert.InRange(transform.WorldPosition.Y, 40f, 115f);
        Assert.True(transform.WorldPosition.X > -24f, "ball must have slid along the surface (contact was made)");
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

    // ------------------------------------------------------------------
    // Doc 36 R4 — raycast-scene z-gated collision + step-up
    // ------------------------------------------------------------------

    private static Map MakeRaycastRoleMap(
        int width,
        int height,
        float floorHeight,
        float ceilingHeight,
        bool hasCeiling,
        params (int X, int Y, RaycastRole Role, bool HasCollider)[] cells)
    {
        var template = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Tile",
            TileSize = 32,
        };
        var database = new Database { Name = "RayDb", DatabaseType = nameof(TileDataComponent) };
        database.ComponentDatabase[template.AssetID] = template;

        var map = new Map(width, height)
        {
            MapName = "RoleMap",
            TileSize = 32,
            TileDatabase = database,
            IsEnabled = true,
            IsRaycastGeometry = true,
            FloorHeight = floorHeight,
            CeilingHeight = ceilingHeight,
            HasCeiling = hasCeiling,
        };
        foreach (var (x, y, role, hasCollider) in cells)
        {
            var data = (TileDataComponent)template.Clone();
            data.RaycastRole = role;
            data.hasCollider = hasCollider;
            map.SetTileData(x, y, data);
        }
        return map;
    }

    private static Map MakeFullFloorMap(int width, int height, float floor, float ceiling)
    {
        var cells = new List<(int X, int Y, RaycastRole Role, bool HasCollider)>();
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            cells.Add((x, y, RaycastRole.Floor, false));
        return MakeRaycastRoleMap(width, height, floor, ceiling, true, cells.ToArray());
    }

    [Fact]
    public void SpansIntersect_IsHalfOpen_AndWallCellBlocksOnlyWhenSpansIntersect()
    {
        Assert.True(TileMapColliderSystem.SpansIntersect(0f, 32f, 0f, 32f));
        Assert.True(TileMapColliderSystem.SpansIntersect(0f, 32f, 20f, 64f));
        Assert.False(TileMapColliderSystem.SpansIntersect(0f, 32f, 32f, 64f)); // touching head/floor does not intersect
        Assert.False(TileMapColliderSystem.SpansIntersect(0f, 32f, 40f, 64f)); // overpass above head

        // Wall cell in a sector spanning 40..64: mover 0..32 passes under it,
        // mover 40..72 (on a raised floor) intersects and blocks.
        var wallMap = MakeRaycastRoleMap(4, 4, 40f, 64f, true, (2, 2, RaycastRole.Wall, true));
        Assert.True(RaycastRenderSystem.IsRaycastCellSolid(wallMap, 2, 2));
        Assert.False(TileMapColliderSystem.IsWallCellBlockingSpan(wallMap, 2, 2, 0f, 32f));
        Assert.True(TileMapColliderSystem.IsWallCellBlockingSpan(wallMap, 2, 2, 40f, 72f));

        // Floor role is never a blocking wall even with hasCollider set.
        var floorMap = MakeRaycastRoleMap(4, 4, 0f, 64f, true, (2, 2, RaycastRole.Floor, true));
        Assert.False(TileMapColliderSystem.IsWallCellBlockingSpan(floorMap, 2, 2, 0f, 32f));
    }

    [Fact]
    public void RaycastScene_FixtureSolidMaskUsesRoleSolidity_FlatSceneStaysHasCollider()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var floorCell = MakeRaycastRoleMap(4, 4, 0f, 64f, true, (1, 1, RaycastRole.Floor, true));
        scene.SceneMaps = new BindingList<Map> { floorCell };

        scene.TickUpdate(1f / 60f, playModeActive: true);
        // Raycast scene: Floor role is never solid even though hasCollider=true.
        Assert.Single(World(scene).BodyList);
        Assert.Equal(0, World(scene).BodyList[0].FixtureList.Count);

        // Without IsRaycastGeometry the scene is flat 2D: hasCollider wins.
        floorCell.IsRaycastGeometry = false;
        scene.TickUpdate(1f / 60f, playModeActive: true);
        Assert.Equal(1, World(scene).BodyList[0].FixtureList.Count);
    }

    [Fact]
    public void TryQueryRaycastCell_PassUnderHighWall_BlocksIntersectingWall_AndStepRules()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var floorMap = MakeFullFloorMap(6, 6, 0f, 64f);
        // Overpass wall cell at (3,2) spanning 40..64 (above the 0..32 mover).
        var overpass = MakeRaycastRoleMap(6, 6, 40f, 64f, true, (3, 2, RaycastRole.Wall, true));
        scene.SceneMaps = new BindingList<Map> { floorMap, overpass };

        var point = new Vector2(3.5f * 32f, 2.5f * 32f);
        Assert.True(TileMapColliderSystem.TryQueryRaycastCell(scene, point, 0f, 32f, 8f, out float support));
        Assert.Equal(0f, support);

        // Same wall cell lowered into the mover span blocks.
        overpass.FloorHeight = 20f;
        Assert.False(TileMapColliderSystem.TryQueryRaycastCell(scene, point, 0f, 32f, 8f, out _));

        // Step-up: platform sector floor 8 on cell (4,4). Allowed with maxStep 8,
        // rejected with maxStep 4; low ceiling rejects headroom.
        var platform = MakeRaycastRoleMap(6, 6, 8f, 64f, true, (4, 4, RaycastRole.Floor, false));
        scene.SceneMaps = new BindingList<Map> { floorMap, platform };
        var platformPoint = new Vector2(4.5f * 32f, 4.5f * 32f);
        Assert.True(TileMapColliderSystem.TryQueryRaycastCell(scene, platformPoint, 0f, 32f, 8f, out support));
        Assert.Equal(8f, support);
        Assert.False(TileMapColliderSystem.TryQueryRaycastCell(scene, platformPoint, 0f, 32f, 4f, out _));

        platform.CeilingHeight = 30f;
        Assert.False(TileMapColliderSystem.TryQueryRaycastCell(scene, platformPoint, 0f, 32f, 8f, out _));
    }

    [Fact]
    public void TryMoveRaycastCircle_StepsUpSmallStep_TweensZ_AndRejectsHighStep()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var floorMap = MakeFullFloorMap(8, 8, 0f, 64f);
        var stepMap = MakeRaycastRoleMap(8, 8, 8f, 64f, true, (4, 4, RaycastRole.Floor, false));
        var highMap = MakeRaycastRoleMap(8, 8, 16f, 64f, true, (4, 3, RaycastRole.Floor, false));
        scene.SceneMaps = new BindingList<Map> { floorMap, stepMap, highMap };

        var mover = new TransformComponent
        {
            WorldPosition = new Vector2(3.5f * 32f, 4.5f * 32f),
            Z = 0f,
            BodyHeight = 32f,
        };

        // Move +X into the floor-8 cell (step within MaxStepUp 8).
        Assert.True(TileMapColliderSystem.TryMoveRaycastCircle(
            scene, mover, new Vector2(32f, 0f), radius: 0f, maxStepUp: 8f, deltaSeconds: 1f / 60f));
        Assert.True(mover.WorldPosition.X > 3.5f * 32f);
        // Z tweens (does not snap): one 1/60s frame at 160 px/s ≈ 2.67 px.
        Assert.InRange(mover.Z, 0.1f, 7.9f);
        Assert.True(mover.IsZTweening);
        mover.TickZTween(1f);
        Assert.Equal(8f, mover.Z, 3);
        Assert.False(mover.IsZTweening);

        // Floor-16 cell at (4,3) rejects with MaxStepUp 8 and stays put.
        mover.WorldPosition = new Vector2(3.5f * 32f, 3.5f * 32f);
        mover.Z = 0f;
        var before = mover.WorldPosition;
        Assert.False(TileMapColliderSystem.TryMoveRaycastCircle(
            scene, mover, new Vector2(32f, 0f), radius: 0f, maxStepUp: 8f, deltaSeconds: 1f / 60f));
        Assert.Equal(before, mover.WorldPosition);
    }
}
