using System;
using System.Collections.Generic;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// Headless coverage for the doom-like raycast pass (doc 29 §3): DDA hit/
/// miss/distance/direction math against real Maps with hasCollider tile data
/// (the AStarPathfinderTests fixture pattern), per-column depth-buffer
/// ordering, billboard camera-plane projection, and the play-mode frame
/// takeover gating. No GraphicsDevice involved — the math and state, like the
/// other render-system tests.
/// </summary>
public class RaycastRenderSystemTests
{
    private const float TanHalfFov66 = 0.649408f; // tan(66° / 2)

    private static Map MakeMazeMap(int width, int height, params (int X, int Y)[] solidCells)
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
            Name = "RayDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[solid.AssetID] = solid;

        var map = new Map(width, height) { MapName = "RayGrid" };
        map.TileDatabase = database;

        foreach (var (x, y) in solidCells)
            map.SetTileData(x, y, (DataComponent)solid.Clone());

        return map;
    }

    // ------------------------------------------------------------------
    // DDA correctness
    // ------------------------------------------------------------------

    [Fact]
    public void CastRay_FrontFacingWall_ReportsCellSidePerpDistanceAndWallX()
    {
        // Wall column x=5 in a 10×10 grid; eye in cell (2,5) facing +X.
        var map = MakeMazeMap(10, 10, (5, 5), (5, 4), (5, 6));

        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, 2.5f, 5.5f, 1f, 0f, float.MaxValue);

        Assert.True(hit.Hit);
        Assert.Equal(5, hit.CellX);
        Assert.Equal(5, hit.CellY);
        Assert.Equal(0, hit.Side);
        Assert.Equal(2.5f, hit.PerpCells, 3);
        Assert.Equal(0.5f, hit.WallX, 3);
        Assert.Equal(1f, hit.RayDirX, 3);
    }

    [Fact]
    public void CastRay_VerticalWall_ReportsSideOneAndWallXFromFx()
    {
        // Wall row y=8; eye in cell (2,5) facing +Y. Perp = 8 − 5.5 cells.
        var map = MakeMazeMap(10, 10, (2, 8), (3, 8), (4, 8));

        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, 2.5f, 5.5f, 0f, 1f, float.MaxValue);

        Assert.True(hit.Hit);
        Assert.Equal((2, 8), (hit.CellX, hit.CellY));
        Assert.Equal(1, hit.Side);
        Assert.Equal(2.5f, hit.PerpCells, 3);
        Assert.Equal(0.5f, hit.WallX, 3);
    }

    [Fact]
    public void CastRay_ViewDistanceCap_EndsBeforeFartherWall()
    {
        var map = MakeMazeMap(10, 10, (5, 5));

        // First boundary crossing is at 0.5 cells, the second at 1.5 — a cap
        // of 2.0 lets the march reach cell 4 but not the wall at 5 (2.5).
        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, 2.5f, 5.5f, 1f, 0f, 2f);

        Assert.False(hit.Hit);
    }

    [Fact]
    public void CastRay_StartingInsideSolidCell_HitsAtZeroDistance()
    {
        var map = MakeMazeMap(10, 10, (2, 5));

        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, 2.5f, 5.5f, 1f, 0f, float.MaxValue);

        Assert.True(hit.Hit);
        Assert.Equal((2, 5), (hit.CellX, hit.CellY));
        Assert.Equal(0f, hit.PerpCells, 3);
    }

    [Fact]
    public void CastRay_EyeOutsideTheGrid_OutOfBoundsCellsAreNotSolid()
    {
        // Eye left of the grid; the wall column is still reachable across the
        // out-of-bounds cells (IsCellColliderSolid's out-of-bounds contract).
        var map = MakeMazeMap(10, 10, (5, 5), (5, 4), (5, 6));

        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, -1.5f, 5.5f, 1f, 0f, float.MaxValue);

        Assert.True(hit.Hit);
        Assert.Equal((5, 5), (hit.CellX, hit.CellY));
        Assert.Equal(6.5f, hit.PerpCells, 3);
    }

    // ------------------------------------------------------------------
    // Depth buffer ordering
    // ------------------------------------------------------------------

    [Fact]
    public void CastColumns_FlatWall_EveryColumnReportsTheSamePerpDistance()
    {
        // Full solid column x=8 (every row). A wall parallel to the camera
        // plane is equidistant from every column — all strips project the same
        // height (the classic flat-wall read).
        var solidCells = new List<(int X, int Y)>();
        for (var y = 0; y < 11; y++)
            solidCells.Add((8, y));
        var map = MakeMazeMap(11, 11, solidCells.ToArray());

        int columns = 65;
        var depth = new float[columns];
        var hits = new RaycastRenderSystem.RayHit[columns];
        RaycastRenderSystem.CastColumns(
            map.Width, map.Height, map.IsCellColliderSolid,
            3.5f, 5.5f,
            1f, 0f, 0f, TanHalfFov66,
            columns, tileSize: 32,
            viewDistancePx: 1024f, viewDistCells: 32f,
            depth, hits);

        int center = columns / 2; // cameraX ≈ 0 → straight ahead
        Assert.True(hits[center].Hit);
        Assert.Equal(8, hits[center].CellX);
        Assert.Equal(0, hits[center].Side);
        Assert.Equal(4.5f * 32f, depth[center], 2); // 8 − 3.5 cells → 144 px

        for (var col = 0; col < columns; col++)
        {
            Assert.True(hits[col].Hit, $"column {col} missed the flat wall");
            Assert.Equal(depth[center], depth[col], 2);
        }
    }

    [Fact]
    public void CastColumns_NearerObstruction_WinsTheDepthTest()
    {
        // A block one row thick at x=6 sits 2.5 cells from the eye; rays that
        // pass through it stop there, the oblique rays that miss continue to
        // the flat wall at x=8.
        var solidCells = new List<(int X, int Y)>();
        for (var y = 0; y < 11; y++)
            solidCells.Add((8, y));
        solidCells.Add((6, 5));
        var map = MakeMazeMap(11, 11, solidCells.ToArray());

        int columns = 65;
        var depth = new float[columns];
        var hits = new RaycastRenderSystem.RayHit[columns];
        RaycastRenderSystem.CastColumns(
            map.Width, map.Height, map.IsCellColliderSolid,
            3.5f, 5.5f,
            1f, 0f, 0f, TanHalfFov66,
            columns, tileSize: 32,
            viewDistancePx: 1024f, viewDistCells: 32f,
            depth, hits);

        int center = columns / 2;
        Assert.True(hits[center].Hit);
        Assert.Equal(6, hits[center].CellX);
        Assert.Equal(2.5f * 32f, depth[center], 2); // 6 − 3.5 cells → 80 px

        // Edge rays clear the single-cell block and reach the far wall.
        Assert.Equal(8, hits[0].CellX);
        Assert.True(depth[0] > depth[center]);
    }

    [Fact]
    public void CastColumns_MissColumns_StoreTheViewDistanceCeiling()
    {
        var map = MakeMazeMap(11, 11); // no colliders at all

        int columns = 9;
        var depth = new float[columns];
        var hits = new RaycastRenderSystem.RayHit[columns];
        RaycastRenderSystem.CastColumns(
            map.Width, map.Height, map.IsCellColliderSolid,
            5.5f, 5.5f,
            1f, 0f, 0f, TanHalfFov66,
            columns, tileSize: 32,
            viewDistancePx: 320f, viewDistCells: 10f,
            depth, hits);

        foreach (var hit in hits)
            Assert.False(hit.Hit);
        foreach (var value in depth)
            Assert.Equal(320f, value, 2);
    }

    // ------------------------------------------------------------------
    // Billboard camera-plane projection
    // ------------------------------------------------------------------

    [Fact]
    public void ProjectBillboard_AheadOfTheCamera_CentersAtForwardDistance()
    {
        var (tx, ty) = RaycastRenderSystem.ProjectBillboard(100f, 0f, 1f, 0f, 0f, TanHalfFov66);

        Assert.Equal(100f, ty, 3); // forward distance in px
        Assert.Equal(0f, tx, 3);   // dead center → screenX = width/2
    }

    [Fact]
    public void ProjectBillboard_ToTheScreenRight_LandsRightOfCenter()
    {
        // Facing +X: screen-right is +Y (Y-down screen space).
        var (tx, ty) = RaycastRenderSystem.ProjectBillboard(100f, 50f, 1f, 0f, 0f, TanHalfFov66);

        Assert.True(ty > 0f);
        float screenX = 1280f * 0.5f * (1f + tx / ty);
        Assert.True(screenX > 640f, $"expected right of center, got {screenX}");
    }

    [Fact]
    public void ProjectBillboard_BehindTheCamera_NegativeDepth()
    {
        var (_, ty) = RaycastRenderSystem.ProjectBillboard(-100f, 0f, 1f, 0f, 0f, TanHalfFov66);

        Assert.True(ty < 0f); // the pass skips anything with ty <= 0
    }

    [Fact]
    public void BillboardDepthOrder_SortsFarToNear()
    {
        var far = new RaycastRenderSystem.Billboard { DepthPx = 200f };
        var near = new RaycastRenderSystem.Billboard { DepthPx = 100f };

        // Negative = far sorts before near (painter's order).
        Assert.True(RaycastRenderSystem.DepthOrderForTests.Compare(far, near) < 0);
        Assert.True(RaycastRenderSystem.DepthOrderForTests.Compare(near, far) > 0);
    }

    // ------------------------------------------------------------------
    // Bounded march (H1) + texture mirroring (H2)
    // ------------------------------------------------------------------

    [Fact]
    public void CastRay_EyeOutsideGridFacingAway_UnlimitedCapMissesWithoutHanging()
    {
        var map = MakeMazeMap(10, 10);

        // Eye left of the grid marching further left with no view-distance
        // cap: the slab-exit bound proves the miss (the rectangle lies
        // entirely behind the ray) instead of marching ~2³¹ steps.
        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, -1.5f, 5.5f, -1f, 0f, float.MaxValue);

        Assert.False(hit.Hit);
    }

    [Fact]
    public void CastRay_OpenBorderMap_UnlimitedCapTerminates()
    {
        // No colliders at all; eye inside facing +X with no cap — the march
        // must end at the slab exit, not wrap after ~2³¹ steps.
        var map = MakeMazeMap(10, 10);

        var hit = RaycastRenderSystem.CastRay(map.Width, map.Height, map.IsCellColliderSolid, 5.5f, 5.5f, 1f, 0f, float.MaxValue);

        Assert.False(hit.Hit);
    }

    [Fact]
    public void WallTextureColumn_ApproachDirectionsMirrorTheSameFace()
    {
        // The same hit position on the same wall face, approached from both
        // sides (asymmetric 4-texel face, wallX = 0.25 → texel 1 un-mirrored):
        // the ray approaching along −X (side 0) is the face that flips with
        // this camera plane's handedness.
        int forward = RaycastRenderSystem.WallTextureColumn(0.25f, side: 0, rayDirX: +1f, rayDirY: 0f, faceTexelWidth: 4);
        int backward = RaycastRenderSystem.WallTextureColumn(0.25f, side: 0, rayDirX: -1f, rayDirY: 0f, faceTexelWidth: 4);

        Assert.Equal(1, forward);            // straight map: (int)(0.25 * 4)
        Assert.Equal(2, backward);           // mirrored: 4 − 1 − 1

        // Side 1 mirrors on the +Y approach instead (inverted from Lodev's
        // rule, same handedness reason).
        int down = RaycastRenderSystem.WallTextureColumn(0.25f, side: 1, rayDirX: 0f, rayDirY: +1f, faceTexelWidth: 4);
        int up = RaycastRenderSystem.WallTextureColumn(0.25f, side: 1, rayDirX: 0f, rayDirY: -1f, faceTexelWidth: 4);

        Assert.Equal(2, down);
        Assert.Equal(1, up);
    }

    // ------------------------------------------------------------------
    // Eye precedence (H3)
    // ------------------------------------------------------------------

    [Fact]
    public void ResolveEye_ViewEntityCameraWinsOverActiveCamera()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");

        // Camera entity at (128, 64) with an offset of (0, 16): the eye must
        // resolve to the transform + offset anchor even though no
        // CameraSystem-driven ActiveCamera exists.
        var cameraEntity = scene.Spawn("ViewCam", 128f, 64f);
        cameraEntity.AddComponent(new GameCameraComponent { Offset = new Vector2(0f, 16f) });
        var view = cameraEntity.AddComponent<RaycastViewComponent>();

        Assert.Equal(new Vector2(128f, 80f), RaycastRenderSystem.ResolveEye(scene, view));
    }

    [Fact]
    public void ResolveEye_FallsBackToActiveCamera_WhenViewEntityHasNoCamera()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");

        // A separate camera entity drives ActiveCamera via CameraSystem.
        var cameraEntity = scene.Spawn("MainCam", 256f, 128f);
        cameraEntity.AddComponent(new GameCameraComponent());
        var viewEntity = scene.Spawn("View", 0f, 0f);
        var view = viewEntity.AddComponent<RaycastViewComponent>();

        scene.Update(1f / 60f, playModeActive: true);
        Assert.True(scene.HasActiveCamera);

        Assert.Equal(scene.ActiveCamera.Position, RaycastRenderSystem.ResolveEye(scene, view));
    }

    // ------------------------------------------------------------------
    // Frame takeover gating
    // ------------------------------------------------------------------

    private static (GameScene Scene, EngineContext Context) SceneWithMap(bool play, string activeTileSetPath)
    {
        var context = new EngineContext { PlayState = play };
        var session = new SessionGlobals(context);
        var scene = new GameScene(context, session: session);

        scene.SceneMaps.Clear();
        scene.SceneMaps.Add(new Map(16, 16) { MapName = "Primary", IsEnabled = true, TileSetPath = activeTileSetPath });
        return (scene, context);
    }

    [Fact]
    public void OverrideActivates_InPlayModeWithViewAndTexturedSquareMap()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.NotNull(system);

        // No view yet → the standard passes run.
        Assert.False(system.IsFrameOverrideActive);

        var entity = scene.Spawn("Player", 64f, 64f);
        entity.AddComponent(new RaycastViewComponent());

        Assert.True(system.IsFrameOverrideActive);

        // …and a disabled view opts back out.
        var view = entity.GetComponent<RaycastViewComponent>()!;
        view.isEnabled = false;
        Assert.False(system.IsFrameOverrideActive);
    }

    [Fact]
    public void OverrideStaysOff_InEditMode()
    {
        var (scene, _) = SceneWithMap(play: false, activeTileSetPath: "walls");

        var entity = scene.Spawn("Player", 64f, 64f);
        entity.AddComponent(new RaycastViewComponent());

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.False(system.IsFrameOverrideActive);
    }

    [Fact]
    public void OverrideStaysOff_WhenNoTexturedSquareMapResolves()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: string.Empty);

        var entity = scene.Spawn("Player", 64f, 64f);
        entity.AddComponent(new RaycastViewComponent());

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.False(system.IsFrameOverrideActive);
        Assert.Null(system.ResolveRaycastMap(scene));
    }

    [Fact]
    public void ResolveRaycastMap_FallsBackToFirstSquareTexturedMap()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context, session: new SessionGlobals(context));
        scene.SceneMaps.Clear();
        scene.SceneMaps.Add(new Map(16, 16) { MapName = "Flat", IsEnabled = true, TileSetPath = string.Empty });
        var textured = new Map(16, 16) { MapName = "Maze", IsEnabled = true, TileSetPath = "walls" };
        scene.SceneMaps.Add(textured);

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.Same(textured, system.ResolveRaycastMap(scene));
    }
}
