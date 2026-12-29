using System;
using System.Collections.Generic;
using System.Linq;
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

    private static Map MakeRoleMap(
        int width,
        int height,
        params (int X, int Y, RaycastRole Role, bool HasCollider)[] cells)
    {
        var template = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Tile",
            TileSize = 32,
        };
        var database = new Database
        {
            Name = "RayDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[template.AssetID] = template;

        var map = new Map(width, height) { MapName = "RoleGrid" };
        map.TileDatabase = database;

        foreach (var (x, y, role, hasCollider) in cells)
        {
            var data = (TileDataComponent)template.Clone();
            data.RaycastRole = role;
            data.hasCollider = hasCollider;
            map.SetTileData(x, y, data);
        }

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

    // ------------------------------------------------------------------
    // Per-column lighting (doc 30 plan)
    // ------------------------------------------------------------------

    [Fact]
    public void Attenuation_MatchesFalloffCurve()
    {
        Assert.Equal(1f, RaycastRenderSystem.Attenuation(0f, 256f, 2f), 4);
        Assert.Equal(0.5f, RaycastRenderSystem.Attenuation(128f, 256f, 1f), 4);
        Assert.Equal(0.25f, RaycastRenderSystem.Attenuation(128f, 256f, 2f), 4);
        Assert.Equal(0f, RaycastRenderSystem.Attenuation(256f, 256f, 2f), 4);
        Assert.Equal(0f, RaycastRenderSystem.Attenuation(320f, 256f, 1f), 4);
    }

    [Fact]
    public void ConeFactor_AxisEdgeAndFullCircle()
    {
        // 90° cone (half = 45°) aimed +X from the origin.
        var lightPos = new Vector2(0f, 0f);
        var axis = new Vector2(1f, 0f);
        float half = MathF.PI / 4f;

        Assert.Equal(1f, RaycastRenderSystem.ConeFactor(lightPos, axis, half, 1f, new Vector2(100f, 0f)), 4);
        Assert.Equal(0f, RaycastRenderSystem.ConeFactor(lightPos, axis, half, 1f, new Vector2(0f, 100f)), 4);

        // 45° off-axis (the half-angle edge) with linear falloff → 0;
        // halfway between axis and edge (22.5°) → 0.5.
        float diag = 100f * MathF.Sqrt(0.5f);
        Assert.Equal(0f, RaycastRenderSystem.ConeFactor(lightPos, axis, half, 1f, new Vector2(diag, diag)), 4);
        float midDir = 100f;
        var midPoint = new Vector2(midDir * MathF.Cos(MathF.PI / 8f), midDir * MathF.Sin(MathF.PI / 8f));
        Assert.Equal(0.5f, RaycastRenderSystem.ConeFactor(lightPos, axis, half, 1f, midPoint), 4);

        // A ≥360° cone lights everywhere, including behind the axis.
        Assert.Equal(1f, RaycastRenderSystem.ConeFactor(lightPos, axis, MathF.PI, 1f, new Vector2(-100f, 0f)), 4);
    }

    [Fact]
    public void ShadowBins_WallOccludesBehindAndLitInFront()
    {
        // Wall column x=5; light in cell (2,5) with a 512px radius. The bin
        // pointing +X must stop at the wall (2.5 cells); a point in front of
        // the wall stays lit and a point behind it is occluded.
        var map = MakeMazeMap(10, 10, (5, 5), (5, 4), (5, 6));
        var system = new RaycastRenderSystem();
        var lightPos = new Vector2(2.5f * 32f, 5.5f * 32f);

        var bins = system.AcquireShadowBins(new PointLight2D(), map, lightPos, 512f, 32);

        // Bin 0 covers angle ≈ 0 (+X): first solid cell at x=5 → 2.5 cells.
        Assert.Equal(2.5f, bins[0], 2);
        // Bin pointing −X (angle π → bin index 64): exits the 10-wide grid
        // (2.5 cells to x=0) without hitting anything → capped at the radius.
        Assert.Equal(16f, bins[64], 3);

        Assert.True(RaycastRenderSystem.IsPointLit(bins, MathF.PI * 2f / RaycastRenderSystem.ShadowBinCount, lightPos, new Vector2(3.5f * 32f, 5.5f * 32f), 32));
        Assert.False(RaycastRenderSystem.IsPointLit(bins, MathF.PI * 2f / RaycastRenderSystem.ShadowBinCount, lightPos, new Vector2(6.5f * 32f, 5.5f * 32f), 32));
    }

    [Fact]
    public void RaycastLighting_Sample_BlendsAmbientAdditiveAndMultiplicative()
    {
        var lighting = new RaycastRenderSystem.RaycastLighting { TileSize = 32 };
        lighting.AmbientFloor = new Vector3(0.1f, 0.1f, 0.1f);

        var torch = new RaycastRenderSystem.LightSource
        {
            Position = new Vector2(0f, 0f),
            Color = Vector3.One,
            Intensity = 1f,
            Radius = 100f,
            FalloffPower = 1f,
            BlendMode = LightBlendMode.Additive,
        };
        lighting.Lights.Add(torch);

        var filter = new RaycastRenderSystem.LightSource
        {
            Position = new Vector2(0f, 0f),
            Color = new Vector3(1f, 0.5f, 0.5f),
            Intensity = 1f,
            Radius = 1000f,
            FalloffPower = 1f,
            BlendMode = LightBlendMode.Multiplicative,
        };
        lighting.Lights.Add(filter);

        // Point at 50px from both: torch atten = 0.5, filter atten = 0.95.
        // result = clamp(0.1 + 0.5) * (0.95, 0.475, 0.475).
        var sample = lighting.Sample(new Vector2(50f, 0f));
        Assert.Equal(0.6f * 0.95f, sample.X, 3);
        Assert.Equal(0.6f * 0.475f, sample.Y, 3);

        // Additive contributions clamp at white before the multiplicative
        // region tint applies: 0.1 + 2·0.75 = 1.6 → clamped 1, then × (0.975, 0.4875, 0.4875).
        torch.Intensity = 2f;
        var hot = lighting.Sample(new Vector2(25f, 0f));
        Assert.Equal(0.975f, hot.X, 3);
        Assert.Equal(0.4875f, hot.Y, 3);
    }

    [Fact]
    public void RaycastLighting_Sample_NoLightsIsBlack()
    {
        // The documented opt-in contract: EnableLighting with no lights in
        // the scene shades the frame black (add an AmbientLight2D for a floor).
        var lighting = new RaycastRenderSystem.RaycastLighting { TileSize = 32 };
        Assert.Equal(Vector3.Zero, lighting.Sample(new Vector2(123f, 456f)));
    }

    [Fact]
    public void BillboardShade_NormalizedTint_DoesNotSaturateToWhite()
    {
        // SpriteComponent.Colour is the 0–255 byte contract. Shading in byte
        // space against the float Color ctor (0–1, clamps before ×255)
        // saturated every billboard to white; the tint must be normalized
        // before shading.
        var view = new RaycastViewComponent { DistanceShading = 0f, ViewDistance = 960f };

        var color = RaycastRenderSystem.BillboardShade(
            view, new Vector3(255f, 118f, 105f), distPx: 0f, lighting: null, worldPos: Vector2.Zero);

        // Mult 1 → byte-identical tint: (255, 118, 105), NOT white.
        Assert.Equal(255, color.R);
        Assert.Equal(118, color.G);
        Assert.Equal(105, color.B);
    }

    [Fact]
    public void BillboardShade_DarkLightingSample_DarkensNormalizedTint()
    {
        // With lighting enabled and no lights, only the ambient floor
        // survives: each channel ≈ 0.15 × normalized tint.
        var view = new RaycastViewComponent { DistanceShading = 0f, ViewDistance = 960f };
        var lighting = new RaycastRenderSystem.RaycastLighting { TileSize = 32 };
        lighting.AmbientFloor = new Vector3(0.15f, 0.15f, 0.15f);

        var color = RaycastRenderSystem.BillboardShade(
            view, new Vector3(255f, 118f, 105f), distPx: 0f, lighting: lighting, worldPos: new Vector2(123f, 456f));

        // Color stores 8-bit channels: byte = floor(channel · 255), so
        // 0.15·255 = 38.25 → 38, 0.15·118 = 17.7 → 17, 0.15·105 = 15.75 → 15.
        Assert.Equal(38, color.R);
        Assert.Equal(17, color.G);
        Assert.Equal(15, color.B);
    }

    [Fact]
    public void BillboardShade_DistanceShading_StillApplies()
    {
        // t = 480/960 = 0.5, DistanceShading 0.8 → shade = 1 − 0.8·0.5 = 0.6,
        // applied to the normalized tint.
        var view = new RaycastViewComponent { DistanceShading = 0.8f, ViewDistance = 960f };

        var color = RaycastRenderSystem.BillboardShade(
            view, new Vector3(255f, 118f, 105f), distPx: 480f, lighting: null, worldPos: Vector2.Zero);

        // Byte = floor(channel · 255): 0.6·255 = 153, 0.6·118 = 70.8 → 70,
        // 0.6·105 = 63.
        Assert.Equal(153, color.R);
        Assert.Equal(70, color.G);
        Assert.Equal(63, color.B);
    }

    [Fact]
    public void BuildLighting_GathersAmbientPointAndSpot()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");
        var map = MakeMazeMap(10, 10, (5, 5), (5, 4), (5, 6));

        var torchEntity = scene.Spawn("Torch", 80f, 176f);
        var torch = torchEntity.AddComponent<PointLight2D>();
        torch.Radius = 256f;
        torch.CastShadows = true;

        var spotEntity = scene.Spawn("Spot", 48f, 48f);
        var spot = spotEntity.AddComponent<SpotLight2D>();
        spot.ConeAngle = 90f;

        var ambEntity = scene.Spawn("Ambient", 0f, 0f);
        var ambient = ambEntity.AddComponent<AmbientLight2D>();
        ambient.Color = new Vector3(0.1f, 0.1f, 0.1f);

        var system = new RaycastRenderSystem();
        var lighting = system.BuildLighting(scene, map, 32);

        Assert.Equal(2, lighting.Lights.Count);
        Assert.Equal(new Vector3(0.1f, 0.1f, 0.1f), lighting.AmbientFloor);

        var pointSource = lighting.Lights.Single(l => !l.IsSpot);
        Assert.Equal(new Vector2(80f, 176f), pointSource.Position);
        Assert.NotNull(pointSource.Bins); // CastShadows → angular shadow map

        var spotSource = lighting.Lights.Single(l => l.IsSpot);
        Assert.Equal(MathF.PI / 4f, spotSource.ConeHalfRadians, 4);
        Assert.Equal(new Vector2(1f, 0f), spotSource.ConeDir); // transform rotation 0 → +X axis
        Assert.Null(spotSource.Bins); // CastShadows defaults false
    }

    [Fact]
    public void RaycastLighting_Sample_ObeysShadowMap()
    {
        var map = MakeMazeMap(10, 10, (5, 5), (5, 4), (5, 6));
        var system = new RaycastRenderSystem();
        var torchPos = new Vector2(2.5f * 32f, 5.5f * 32f);

        var lighting = new RaycastRenderSystem.RaycastLighting { TileSize = 32 };
        lighting.Lights.Add(new RaycastRenderSystem.LightSource
        {
            Position = torchPos,
            Color = Vector3.One,
            Intensity = 1f,
            Radius = 512f,
            FalloffPower = 1f,
            BlendMode = LightBlendMode.Additive,
            Bins = system.AcquireShadowBins(new PointLight2D(), map, torchPos, 512f, 32),
            BinStep = MathF.PI * 2f / RaycastRenderSystem.ShadowBinCount,
        });

        // In front of the wall: lit at the falloff value for 32px/512px.
        var front = lighting.Sample(new Vector2(3.5f * 32f, 5.5f * 32f));
        Assert.Equal(0.9375f, front.X, 3);

        // Behind the wall: fully occluded → black.
        var back = lighting.Sample(new Vector2(6.5f * 32f, 5.5f * 32f));
        Assert.Equal(Vector3.Zero, back);
    }

    // ------------------------------------------------------------------
    // Integrated raycast camera component
    // ------------------------------------------------------------------

    [Fact]
    public void FindActiveView_PrefersIntegratedCameraComponent()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");

        // Both view types present: the integrated camera wins deterministically.
        var cameraEntity = scene.Spawn("RayCam", 128f, 64f);
        var camera = cameraEntity.AddComponent<RaycastCameraComponent>();
        var viewEntity = scene.Spawn("LegacyView", 0f, 0f);
        viewEntity.AddComponent<RaycastViewComponent>();

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.Same(camera, system.FindActiveView(scene));

        // …and a disabled integrated camera falls back to the legacy view.
        camera.isEnabled = false;
        var legacy = viewEntity.GetComponent<RaycastViewComponent>()!;
        Assert.Same(legacy, system.FindActiveView(scene));
    }

    [Fact]
    public void ResolveEye_IntegratedCameraUsesOwnTransformPlusOffset()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");

        var cameraEntity = scene.Spawn("RayCam", 128f, 64f);
        var camera = cameraEntity.AddComponent<RaycastCameraComponent>();
        camera.Offset = new Vector2(0f, 16f);

        // The subclass IS a GameCameraComponent through the polymorphic
        // GetComponent path — and the eye resolves from its own entity, with
        // no CameraSystem-driven ActiveCamera needed.
        Assert.Same(camera, cameraEntity.GetComponent<GameCameraComponent>());
        Assert.Equal(new Vector2(128f, 80f), RaycastRenderSystem.ResolveEye(scene, camera));
    }

    [Fact]
    public void OverrideActivates_WithIntegratedCameraComponent()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");

        var cameraEntity = scene.Spawn("RayCam", 128f, 64f);
        cameraEntity.AddComponent<RaycastCameraComponent>();

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.True(system.IsFrameOverrideActive);
    }

    // ------------------------------------------------------------------
    // R2 — role-based multi-map ray solidity
    // ------------------------------------------------------------------

    [Fact]
    public void ResolveRaycastSectors_CollectsFlaggedMapsAndFallsBackToLegacyWhenNoneFlagged()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context, session: new SessionGlobals(context));
        scene.SceneMaps.Clear();
        var unflagged = new Map(16, 16) { MapName = "Flat", IsEnabled = true, TileSetPath = "walls" };
        var sectorA = new Map(16, 16) { MapName = "A", IsEnabled = true, TileSetPath = "walls", IsRaycastGeometry = true };
        var disabled = new Map(16, 16) { MapName = "Disabled", IsEnabled = false, TileSetPath = "walls", IsRaycastGeometry = true };
        var sectorB = new Map(16, 16)
        {
            MapName = "B",
            IsEnabled = true,
            TileSetPath = "walls",
            IsRaycastGeometry = true,
            Origin = new Vector2(64f, 0f),
        };
        scene.SceneMaps.Add(unflagged);
        scene.SceneMaps.Add(sectorA);
        scene.SceneMaps.Add(disabled);
        scene.SceneMaps.Add(sectorB);

        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        Assert.Equal(new[] { sectorA, sectorB }, system.ResolveRaycastSectors(scene).ToArray());

        // No flagged maps → legacy single-map resolution (bit-identical path).
        var legacyContext = new EngineContext { PlayState = true };
        var legacyScene = new GameScene(legacyContext, session: new SessionGlobals(legacyContext));
        legacyScene.SceneMaps.Clear();
        var legacyMap = new Map(16, 16) { MapName = "Legacy", IsEnabled = true, TileSetPath = "walls" };
        legacyScene.SceneMaps.Add(legacyMap);

        var legacySystem = legacyScene.Systems.GetSystem<RaycastRenderSystem>()!;
        var legacySectors = legacySystem.ResolveRaycastSectors(legacyScene);
        Assert.Single(legacySectors);
        Assert.Same(legacyMap, legacySectors[0]);
    }

    [Fact]
    public void CastRay_RoleSolidity_WallBlocksFloorCeilingNeverBlockAndNoneFallsBackToCollider()
    {
        const float fx = 2.5f, fy = 5.5f;

        // Wall role blocks even without hasCollider.
        var wall = MakeRoleMap(10, 10, (5, 5, RaycastRole.Wall, false));
        var wallHit = RaycastRenderSystem.CastRay(wall, fx, fy, 1f, 0f, float.MaxValue);
        Assert.True(wallHit.Hit);
        Assert.Equal((5, 5), (wallHit.CellX, wallHit.CellY));
        Assert.Same(wall, wallHit.Map);

        // None falls back to hasCollider.
        var noneSolid = MakeRoleMap(10, 10, (5, 5, RaycastRole.None, true));
        Assert.True(RaycastRenderSystem.CastRay(noneSolid, fx, fy, 1f, 0f, float.MaxValue).Hit);
        var noneOpen = MakeRoleMap(10, 10, (5, 5, RaycastRole.None, false));
        Assert.False(RaycastRenderSystem.CastRay(noneOpen, fx, fy, 1f, 0f, float.MaxValue).Hit);

        // Floor/Ceiling are never solid, even with hasCollider set.
        var floor = MakeRoleMap(10, 10, (5, 5, RaycastRole.Floor, true));
        Assert.False(RaycastRenderSystem.CastRay(floor, fx, fy, 1f, 0f, float.MaxValue).Hit);
        var ceiling = MakeRoleMap(10, 10, (5, 5, RaycastRole.Ceiling, true));
        Assert.False(RaycastRenderSystem.CastRay(ceiling, fx, fy, 1f, 0f, float.MaxValue).Hit);
    }

    [Fact]
    public void CastColumns_MultiSector_NearestSectorWallOccludesFartherSector()
    {
        // Far sector wall at x=8 (every row); near sector single-cell block at
        // (6,5). Far is listed first to prove selection is by distance, not
        // list order.
        var farCells = new List<(int X, int Y, RaycastRole Role, bool HasCollider)>();
        for (var y = 0; y < 11; y++)
            farCells.Add((8, y, RaycastRole.Wall, true));
        var far = MakeRoleMap(11, 11, farCells.ToArray());
        var near = MakeRoleMap(11, 11, (6, 5, RaycastRole.Wall, true));

        int columns = 65;
        var depth = new float[columns];
        var hits = new RaycastRenderSystem.RayHit[columns];
        RaycastRenderSystem.CastColumns(
            new[] { far, near },
            new Vector2(3.5f * 32f, 5.5f * 32f),
            1f, 0f, 0f, TanHalfFov66,
            columns, viewDistancePx: 1024f,
            depth, hits);

        int center = columns / 2;
        Assert.True(hits[center].Hit);
        Assert.Same(near, hits[center].Map);
        Assert.Equal(1, hits[center].SectorIndex);
        Assert.Equal(6, hits[center].CellX);
        Assert.Equal(2.5f * 32f, depth[center], 2);

        // Oblique edge rays miss the near block and land in the far sector.
        Assert.True(hits[0].Hit);
        Assert.Same(far, hits[0].Map);
        Assert.Equal(0, hits[0].SectorIndex);
        Assert.Equal(8, hits[0].CellX);
        Assert.Equal(4.5f * 32f, depth[0], 2);
    }

    [Fact]
    public void CastColumns_LegacySingleMap_MatchesPreR2ColumnHits()
    {
        var cells = new List<(int X, int Y, RaycastRole Role, bool HasCollider)>();
        for (var y = 0; y < 11; y++)
            cells.Add((8, y, RaycastRole.None, true));
        cells.Add((6, 5, RaycastRole.None, true));
        var map = MakeRoleMap(11, 11, cells.ToArray());

        int columns = 65;
        var oldDepth = new float[columns];
        var oldHits = new RaycastRenderSystem.RayHit[columns];
        RaycastRenderSystem.CastColumns(
            map.Width, map.Height, map.IsCellColliderSolid,
            3.5f, 5.5f, 1f, 0f, 0f, TanHalfFov66,
            columns, tileSize: 32,
            viewDistancePx: 1024f, viewDistCells: 32f,
            oldDepth, oldHits);

        var newDepth = new float[columns];
        var newHits = new RaycastRenderSystem.RayHit[columns];
        RaycastRenderSystem.CastColumns(
            new[] { map },
            new Vector2(3.5f * 32f, 5.5f * 32f),
            1f, 0f, 0f, TanHalfFov66,
            columns, viewDistancePx: 1024f,
            newDepth, newHits);

        int center = columns / 2;
        Assert.Equal(6, newHits[center].CellX);
        Assert.Equal(2.5f * 32f, newDepth[center], 2);

        for (int col = 0; col < columns; col++)
        {
            Assert.Equal(oldDepth[col], newDepth[col]);
            Assert.Equal(oldHits[col].Hit, newHits[col].Hit);
            Assert.Equal(oldHits[col].CellX, newHits[col].CellX);
            Assert.Equal(oldHits[col].CellY, newHits[col].CellY);
            Assert.Equal(oldHits[col].Side, newHits[col].Side);
            Assert.Equal(oldHits[col].PerpCells, newHits[col].PerpCells);
            Assert.Equal(oldHits[col].WallX, newHits[col].WallX);
            Assert.Equal(oldHits[col].RayDirX, newHits[col].RayDirX);
            Assert.Equal(oldHits[col].RayDirY, newHits[col].RayDirY);
            Assert.Same(map, newHits[col].Map);
            Assert.Equal(0, newHits[col].SectorIndex);
        }
    }

    // ------------------------------------------------------------------
    // R3 — floors/ceilings at one height + skybox (doc 36)
    // ------------------------------------------------------------------

    [Fact]
    public void EyeHeight_DefaultsToHalfStandardTile_OnBothViewComponents()
    {
        Assert.Equal(16f, new RaycastCameraComponent().EyeHeight);
        Assert.Equal(16f, new RaycastViewComponent().EyeHeight);
        Assert.Equal(RaycastCameraComponent.DefaultEyeHeight, new RaycastViewComponent().EyeHeight);

        // Default sky color matches the historical clear color (black).
        var camera = new RaycastCameraComponent();
        var legacy = new RaycastViewComponent();
        Assert.Equal(new Vector4(0f, 0f, 0f, 1f), camera.SkyColor);
        Assert.Equal(new Vector4(0f, 0f, 0f, 1f), legacy.SkyColor);
    }

    [Fact]
    public void ComputeWallVerticalBounds_CenteredEyeMatchesLegacyCenterY_AndEyeHeightShiftsStrip()
    {
        const int tileSize = 32;
        const float perp = 2f;
        const float focal = 100f;
        const float horizon = 100f;

        // Legacy centerY layout: lineHeight = focal / perp, centered on horizon.
        float legacyLineHeight = focal / perp;
        float legacyTop = horizon - legacyLineHeight * 0.5f;
        float legacyBottom = horizon + legacyLineHeight * 0.5f;

        // floor 0 / ceiling 32 / eye 16 (default) reproduces the legacy strip.
        RaycastRenderSystem.ComputeWallVerticalBounds(
            16f, 0f, 32f, tileSize, perp, focal, horizon, out float top, out float bottom);
        Assert.Equal(legacyTop, top, 4);
        Assert.Equal(legacyBottom, bottom, 4);

        // Raising the eye to 24 shrinks the ceiling offset above the horizon
        // (top moves toward the horizon) and lowers the floor line on screen.
        RaycastRenderSystem.ComputeWallVerticalBounds(
            24f, 0f, 32f, tileSize, perp, focal, horizon, out top, out bottom);
        Assert.Equal(horizon - (32f - 24f) * focal / (perp * tileSize), top, 4);
        Assert.Equal(horizon + (24f - 0f) * focal / (perp * tileSize), bottom, 4);
        Assert.Equal(87.5f, top, 4);
        Assert.Equal(137.5f, bottom, 4);
        Assert.True(top > legacyTop);
        Assert.True(bottom > legacyBottom);
    }

    [Fact]
    public void RecordColumnSpans_HitDistanceAndEyeHeightProduceUpperAndLowerRanges()
    {
        var sector = new Map(4, 4)
        {
            FloorHeight = 0f,
            HasCeiling = true,
            CeilingHeight = 32f,
        };
        const int vpH = 200;
        const float focal = 100f;
        const float horizon = 100f;
        var hit = new RaycastRenderSystem.RayHit(true, 3, 2, 0, 2f, 0.5f, 1f, 0f)
        {
            Map = sector,
            SectorIndex = 1,
        };

        // eyeZ 16, tile 32, perp 2 cells: half-height = 100*16/(2*32) = 25px.
        RaycastRenderSystem.RecordColumnSpans(
            hit, sector, sectorIndex: 1, tileSize: 32,
            eyeZ: 16f, focal, horizon, vpH, out var upper, out var lower);

        Assert.True(upper.Active);
        Assert.True(upper.IsUpper);
        Assert.Equal(0, upper.YStart);
        Assert.Equal(75, upper.YEnd);
        Assert.Equal(1, upper.SectorIndex);
        Assert.Equal(0f, upper.FloorHeight);
        Assert.Equal(32f, upper.CeilingHeight);
        Assert.True(upper.HasCeiling);

        Assert.True(lower.Active);
        Assert.False(lower.IsUpper);
        Assert.Equal(125, lower.YStart);
        Assert.Equal(vpH, lower.YEnd);
        Assert.Equal(1, lower.SectorIndex);

        // Eye height 24 at the same distance: top 87.5 -> ceil 88, bottom 137.5 -> floor 137.
        RaycastRenderSystem.RecordColumnSpans(
            hit, sector, sectorIndex: 1, tileSize: 32,
            eyeZ: 24f, focal, horizon, vpH, out upper, out lower);
        Assert.Equal(88, upper.YEnd);
        Assert.Equal(137, lower.YStart);

        // Open sky propagates HasCeiling=false on the upper span.
        sector.HasCeiling = false;
        RaycastRenderSystem.RecordColumnSpans(
            hit, sector, sectorIndex: 1, tileSize: 32,
            eyeZ: 16f, focal, horizon, vpH, out upper, out _);
        Assert.False(upper.HasCeiling);

        // Miss: zero-height wall at the horizon splits the column there.
        RaycastRenderSystem.RecordColumnSpans(
            default, sector, sectorIndex: 0, tileSize: 32,
            eyeZ: 16f, focal, horizon, vpH, out upper, out lower);
        Assert.Equal(0, upper.YStart);
        Assert.Equal(100, upper.YEnd);
        Assert.Equal(100, lower.YStart);
        Assert.Equal(vpH, lower.YEnd);
    }

    [Fact]
    public void SpanTextureEncoding_RoundTripsRangesAndHeights()
    {
        var range = RaycastRenderSystem.EncodeSpanRange(75, 200);
        Assert.Equal(75, (range.R << 8) | range.G);
        Assert.Equal(200, (range.B << 8) | range.A);

        var heights = RaycastRenderSystem.EncodeHeightPair(0f, 64f);
        Assert.Equal(0f, ((heights.R << 8) | heights.G) / 16f, 3);
        Assert.Equal(64f, ((heights.B << 8) | heights.A) / 16f, 3);

        var fractional = RaycastRenderSystem.EncodeHeightPair(12.5f, 47.25f);
        Assert.Equal(12.5f, ((fractional.R << 8) | fractional.G) / 16f, 2);
        Assert.Equal(47.25f, ((fractional.B << 8) | fractional.A) / 16f, 2);
    }

    [Fact]
    public void UsesSectorPath_OnlyActivatesForFlaggedMaps_LegacyListStaysLegacy()
    {
        var legacy = new Map(8, 8) { MapName = "Legacy", IsEnabled = true, TileSetPath = "walls", IsRaycastGeometry = false };
        var flagged = new Map(8, 8) { MapName = "Sector", IsEnabled = true, TileSetPath = "walls", IsRaycastGeometry = true };

        Assert.False(RaycastRenderSystem.UsesSectorPath(new[] { legacy }));
        Assert.True(RaycastRenderSystem.UsesSectorPath(new[] { legacy, flagged }));

        // Legacy no-section resolution: the single unflagged map keeps the
        // pre-R3 path (no sky fill, no surface pass, fixed centerY).
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context, session: new SessionGlobals(context));
        scene.SceneMaps.Clear();
        scene.SceneMaps.Add(legacy);
        var system = scene.Systems.GetSystem<RaycastRenderSystem>()!;
        var resolved = system.ResolveRaycastSectors(scene);
        Assert.Single(resolved);
        Assert.False(RaycastRenderSystem.UsesSectorPath(resolved));
    }

    [Fact]
    public void SurfacePass_HeadlessNullDeviceOrMissingEffect_SkipsGracefully()
    {
        // No GL device (headless Engine.Tests) or no loaded effect: the pass
        // reports unavailable instead of throwing, so wall strips still draw.
        var system = new RaycastRenderSystem();
        Assert.False(system.HasSurfaceEffect);
        Assert.False(system.CanDrawSurfacePass(null));
        Assert.False(system.TryEnsureSurfaceEffect(null));
        Assert.False(system.HasSurfaceEffect);
    }

    // ------------------------------------------------------------------
    // R4 — multi-span sector caster + span encoding
    // ------------------------------------------------------------------

    private static Map MakeFullRoleMap(
        int width,
        int height,
        RaycastRole role,
        float floorHeight,
        float ceilingHeight,
        bool hasCeiling = true)
    {
        var cells = new List<(int X, int Y, RaycastRole Role, bool HasCollider)>();
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            cells.Add((x, y, role, false));
        var map = MakeRoleMap(width, height, cells.ToArray());
        map.FloorHeight = floorHeight;
        map.CeilingHeight = ceilingHeight;
        map.HasCeiling = hasCeiling;
        map.IsRaycastGeometry = true;
        map.IsEnabled = true;
        return map;
    }

    private static Map MakeSparseRoleMap(
        int width,
        int height,
        float floorHeight,
        float ceilingHeight,
        bool hasCeiling,
        params (int X, int Y, RaycastRole Role)[] cells)
    {
        var converted = cells.Select(c => (c.X, c.Y, c.Role, false)).ToArray();
        var map = MakeRoleMap(width, height, converted);
        map.FloorHeight = floorHeight;
        map.CeilingHeight = ceilingHeight;
        map.HasCeiling = hasCeiling;
        map.IsRaycastGeometry = true;
        map.IsEnabled = true;
        return map;
    }

    [Fact]
    public void MaxStepUp_DefaultsToQuarterStandardTile_OnBothViewComponents()
    {
        Assert.Equal(8f, new RaycastCameraComponent().MaxStepUp);
        Assert.Equal(8f, new RaycastViewComponent().MaxStepUp);
        Assert.Equal(RaycastCameraComponent.DefaultMaxStepUp, RaycastViewComponent.DefaultMaxStepUp);
        Assert.Equal(8f, RaycastCameraComponent.DefaultMaxStepUp);
    }

    [Fact]
    public void CastSectorColumn_StepFaceIsEmittedAndClippedByBaseSpans()
    {
        // Base sector floor 0 / ceiling 32; platform sector (x = 5..10) floor
        // 8 / ceiling 32. Eye at (2.5, 5.5) cells, eyeZ 16, facing +X.
        var baseMap = MakeFullRoleMap(12, 11, RaycastRole.Floor, 0f, 32f);
        var platformCells = new List<(int X, int Y, RaycastRole Role)>();
        for (var y = 0; y < 11; y++)
        for (var x = 5; x <= 10; x++)
            platformCells.Add((x, y, RaycastRole.Floor));
        var platform = MakeSparseRoleMap(12, 11, 8f, 32f, true, platformCells.ToArray());

        var spans = new RaycastRenderSystem.ColumnSpanRecord[RaycastRenderSystem.MaxSpansPerColumn];
        var faces = new RaycastRenderSystem.WallFaceRecord[RaycastRenderSystem.MaxWallFacesPerColumn];
        RaycastRenderSystem.CastSectorColumn(
            new[] { baseMap, platform },
            eye: new Vector2(2.5f * 32f, 5.5f * 32f),
            eyeZ: 16f,
            rayDirX: 1f, rayDirY: 0f,
            focal: 100f, horizon: 100f, vpH: 200,
            viewDistancePx: 80f,
            spans, out int spanCount, faces, out int faceCount);

        // Boundary at x = 5 is 2.5 cells = 80 px away: step face heights 0..8
        // project to 110..120 at that distance.
        Assert.Equal(1, faceCount);
        var face = faces[0];
        Assert.True(face.Active);
        Assert.True(face.IsStepFace);
        Assert.Equal(1, face.SectorIndex);
        Assert.Equal(0f, face.FaceBottomHeight);
        Assert.Equal(8f, face.FaceTopHeight);
        Assert.Equal(2.5f, face.PerpCells, 3);
        Assert.Equal(110f, face.ScreenTop, 3);
        Assert.Equal(120f, face.ScreenBottom, 3);

        // Base ceiling/floor occupy 0..80 and 120..200; the step face is
        // clipped to the uncovered 80..120 window, leaving 80..110 filled by
        // the final fill (sky above horizon, platform floor below).
        Assert.Equal(4, spanCount);
        var activeSpans = spans[..spanCount].ToArray();
        var baseCeiling = activeSpans.Single(s => s.IsUpper && s.SectorIndex == 0);
        Assert.Equal(0, baseCeiling.YStart);
        Assert.Equal(80, baseCeiling.YEnd);
        var baseFloor = activeSpans.Single(s => !s.IsUpper && s.SectorIndex == 0);
        Assert.Equal(120, baseFloor.YStart);
        Assert.Equal(200, baseFloor.YEnd);
        var platformFloor = activeSpans.Single(s => !s.IsUpper && s.FloorHeight == 8f);
        Assert.Equal(100, platformFloor.YStart);
        Assert.Equal(110, platformFloor.YEnd);
    }

    [Fact]
    public void CastSectorColumn_OverlookingLowerRoom_ClipsLowerFloorAboveUpperFloorEdge()
    {
        // Upper sector (x = 2..4) floor 32 / ceiling 64, eyeZ 48; lower sector
        // full map floor 0 / ceiling 64. Dropping off the ledge emits no step
        // face from above and the lower floor is only visible above the upper
        // floor edge (rows <= 120), never through the upper floor span.
        var upperCells = new List<(int X, int Y, RaycastRole Role)>();
        for (var y = 0; y < 11; y++)
        for (var x = 2; x <= 4; x++)
            upperCells.Add((x, y, RaycastRole.Floor));
        var upper = MakeSparseRoleMap(12, 11, 32f, 64f, true, upperCells.ToArray());
        var lower = MakeFullRoleMap(12, 11, RaycastRole.Floor, 0f, 64f, true);

        var spans = new RaycastRenderSystem.ColumnSpanRecord[RaycastRenderSystem.MaxSpansPerColumn];
        var faces = new RaycastRenderSystem.WallFaceRecord[RaycastRenderSystem.MaxWallFacesPerColumn];
        RaycastRenderSystem.CastSectorColumn(
            new[] { upper, lower },
            eye: new Vector2(2.5f * 32f, 5.5f * 32f),
            eyeZ: 48f,
            rayDirX: 1f, rayDirY: 0f,
            focal: 100f, horizon: 100f, vpH: 200,
            viewDistancePx: 320f,
            spans, out int spanCount, faces, out int faceCount);

        Assert.Equal(0, faceCount);
        var activeSpans = spans[..spanCount].ToArray();
        var upperFloor = activeSpans.Single(s => !s.IsUpper && s.SectorIndex == 0);
        Assert.Equal(120, upperFloor.YStart);
        Assert.Equal(200, upperFloor.YEnd);
        var lowerFloor = activeSpans.Single(s => !s.IsUpper && s.SectorIndex == 1);
        Assert.Equal(0f, lowerFloor.FloorHeight);
        Assert.True(lowerFloor.YEnd <= 120,
            $"Lower floor must stay above the upper floor edge row 120 but was {lowerFloor.YStart}..{lowerFloor.YEnd}");
        Assert.Contains(activeSpans, s => s.IsUpper && s.SectorIndex == 1);
    }

    [Fact]
    public void CastSectorColumns_MultiSpan_FillsTimelineAndNearestWallDepth()
    {
        // Wall at x = 8 in a floor-0/ceiling-32 sector; center column matches
        // the single-column wall test and spans keep ceiling/floor ranges.
        var cells = new List<(int X, int Y, RaycastRole Role)>();
        for (var y = 0; y < 11; y++)
        for (var x = 0; x < 11; x++)
            cells.Add((x, y, x == 8 ? RaycastRole.Wall : RaycastRole.Floor));
        var map = MakeRoleMap(11, 11, cells.Select(c => (c.X, c.Y, c.Role, c.Role == RaycastRole.Wall)).ToArray());
        map.FloorHeight = 0f;
        map.CeilingHeight = 32f;
        map.HasCeiling = true;
        map.IsRaycastGeometry = true;
        map.IsEnabled = true;

        const int columns = 65;
        var spans = new RaycastRenderSystem.ColumnSpanRecord[columns * RaycastRenderSystem.MaxSpansPerColumn];
        var spanCounts = new int[columns];
        var faces = new RaycastRenderSystem.WallFaceRecord[columns * RaycastRenderSystem.MaxWallFacesPerColumn];
        var faceCounts = new int[columns];
        var depth = new float[columns];
        var hits = new RaycastRenderSystem.RayHit[columns];

        RaycastRenderSystem.CastSectorColumns(
            new[] { map },
            new Vector2(3.5f * 32f, 5.5f * 32f),
            eyeZ: 16f,
            dirX: 1f, dirY: 0f, planeX: 0f, planeY: TanHalfFov66,
            columns, viewDistancePx: 1024f,
            focal: 100f, horizon: 100f, vpH: 200,
            spans, spanCounts, faces, faceCounts, hits, depth);

        int center = columns / 2;
        Assert.True(hits[center].Hit);
        Assert.Equal(8, hits[center].CellX);
        Assert.Equal(4.5f * 32f, depth[center], 2);
        Assert.Equal(1, faceCounts[center]);
        Assert.False(faces[center * RaycastRenderSystem.MaxWallFacesPerColumn].IsStepFace);
        Assert.Equal(2, spanCounts[center]);
        var spanBase = center * RaycastRenderSystem.MaxSpansPerColumn;
        var centerSpans = spans[spanBase..(spanBase + 2)];
        Assert.Contains(centerSpans.ToArray(), s => s.IsUpper && s.YStart == 0 && s.YEnd == 89);
        Assert.Contains(centerSpans.ToArray(), s => !s.IsUpper && s.YStart == 112 && s.YEnd == 200);
    }

    [Fact]
    public void SpanTextureEncoding_R4MetaAndFixedSlotLayout()
    {
        Assert.Equal(4, RaycastRenderSystem.MaxSpansPerColumn);
        Assert.Equal(12, RaycastRenderSystem.SpanTextureHeight);

        var meta = RaycastRenderSystem.EncodeSpanMeta(3, hasCeiling: true, isUpper: false);
        Assert.Equal(3, meta.R);
        Assert.Equal(1, meta.G);
        Assert.Equal(0, meta.B);
        Assert.Equal(255, meta.A);

        var sky = RaycastRenderSystem.EncodeSpanMeta(0, hasCeiling: false, isUpper: true);
        Assert.Equal(0, sky.G);
        Assert.Equal(1, sky.B);

        var range = RaycastRenderSystem.EncodeSpanRange(17, 199);
        Assert.Equal(17, (range.R << 8) | range.G);
        Assert.Equal(199, (range.B << 8) | range.A);
    }

    // ------------------------------------------------------------------
    // R5 — billboard elevation, per-span providers, light elevation, pitch
    // ------------------------------------------------------------------

    [Fact]
    public void BillboardBaseProjection_Z0Parity_HigherZShiftsUp_RaisedFloorAnchor()
    {
        const float horizon = 100f;
        const float focal = 100f;
        const float eyeZ = 16f;
        const float depth = 64f;

        // Z=0 on floor 0 is the pre-R5 floor-line anchor:
        // horizon + focal*(eyeZ - floor)/depth = 125.
        float z0Anchor = RaycastRenderSystem.ResolveBillboardAnchorZ(0f, 0f);
        float z0Base = RaycastRenderSystem.ComputeBillboardBaseY(horizon, focal, eyeZ, z0Anchor, depth);
        Assert.Equal(125f, z0Base, 4);
        Assert.Equal(horizon + focal * (eyeZ - 0f) / depth, z0Base, 4);

        // Z=0 on a raised-floor sector anchors to that sector's floor (16),
        // so the sprite stands on the raised floor line instead of floating.
        float raisedAnchor = RaycastRenderSystem.ResolveBillboardAnchorZ(0f, 16f);
        Assert.Equal(16f, raisedAnchor);
        Assert.Equal(100f, RaycastRenderSystem.ComputeBillboardBaseY(horizon, focal, eyeZ, raisedAnchor, depth), 4);

        // Non-zero Z is absolute elevation: +32 px above floor 0 moves the base
        // up by focal*32/depth = 50 px.
        float elevatedAnchor = RaycastRenderSystem.ResolveBillboardAnchorZ(32f, 0f);
        Assert.Equal(32f, elevatedAnchor);
        float elevatedBase = RaycastRenderSystem.ComputeBillboardBaseY(horizon, focal, eyeZ, elevatedAnchor, depth);
        Assert.Equal(z0Base - 50f, elevatedBase, 4);
        Assert.True(elevatedBase < z0Base);
    }

    [Fact]
    public void Pitch_DefaultsZero_ClampsToSixtyDegrees_AndShearsHorizon()
    {
        var camera = new RaycastCameraComponent();
        var legacy = new RaycastViewComponent();
        Assert.Equal(0f, camera.Pitch);
        Assert.Equal(0f, legacy.Pitch);
        Assert.Equal(MathF.PI / 3f, RaycastCameraComponent.MaxPitchRadians, 4);
        Assert.Equal(RaycastCameraComponent.MaxPitchRadians, RaycastViewComponent.MaxPitchRadians, 4);

        camera.Pitch = 10f;
        legacy.Pitch = -10f;
        Assert.Equal(RaycastCameraComponent.MaxPitchRadians, camera.Pitch, 4);
        Assert.Equal(-RaycastCameraComponent.MaxPitchRadians, legacy.Pitch, 4);

        // Zero pitch: no shear (sector path horizon == vpH/2).
        Assert.Equal(0f, RaycastRenderSystem.ComputeHorizonShear(0f, 100f), 4);
        // Positive pitch = look up -> horizon shifts down (+Y in Y-down space).
        Assert.Equal(100f, RaycastRenderSystem.ComputeHorizonShear(MathF.PI / 4f, 100f), 3);
        Assert.Equal(-100f, RaycastRenderSystem.ComputeHorizonShear(-MathF.PI / 4f, 100f), 3);
        // Clamped beyond ±60°.
        Assert.Equal(100f * MathF.Tan(RaycastCameraComponent.MaxPitchRadians),
            RaycastRenderSystem.ComputeHorizonShear(10f, 100f), 3);
    }

    [Fact]
    public void SpanMeta_ProviderSlotEncodedInAlpha_DefaultNoneFallback()
    {
        // Default (3-arg) keeps the sentinel 255 = no provider.
        var none = RaycastRenderSystem.EncodeSpanMeta(3, hasCeiling: true, isUpper: false);
        Assert.Equal(255, none.A);

        // R5 fourth argument selects the sector's surface provider slot.
        var slot1 = RaycastRenderSystem.EncodeSpanMeta(2, hasCeiling: true, isUpper: false, providerSlot: 1);
        Assert.Equal(2, slot1.R);
        Assert.Equal(1, slot1.A);

        // Out-of-range slot clamps to the 255 sentinel.
        var overflow = RaycastRenderSystem.EncodeSpanMeta(0, hasCeiling: true, isUpper: false, providerSlot: 9);
        Assert.Equal(255, overflow.A);
    }

    [Fact]
    public void SpanProviderSlots_SpanInSecondSectorResolvesItsOwnSlot_AndSplitRoleFallback()
    {
        // Sectors: wall-only, floor A, floor B, ceiling map (split-role template layout).
        // MapHasRaycastRole reads the role templates indexed by grid value.
        static Map WithRole(RaycastRole role)
        {
            var map = MakeRoleMap(4, 4);
            map.TileIndexDataDictionary[1] = new TileDataComponent
            {
                AssetID = Guid.NewGuid(),
                DisplayName = role.ToString(),
                TileSize = 32,
                RaycastRole = role,
            };
            return map;
        }

        var wall = WithRole(RaycastRole.Wall);
        var floorA = WithRole(RaycastRole.Floor);
        var floorB = WithRole(RaycastRole.Floor);
        var ceiling = WithRole(RaycastRole.Ceiling);
        var maps = new[] { wall, floorA, floorB, ceiling };
        // Dense provider slots: sector 1 -> 0, sector 2 -> 1, sector 3 -> 2.
        var slotSectorIndices = new List<int> { 1, 2, 3 };

        // Span in sector 2 (floor B) samples its own sector's slot 1, not A's.
        Assert.Equal(1, RaycastRenderSystem.ResolveSurfaceSlot(
            maps, slotSectorIndices, spanSectorIndex: 2, RaycastRole.Floor, fallbackSlot: 0));
        // Span in sector 1 (floor A) samples slot 0.
        Assert.Equal(0, RaycastRenderSystem.ResolveSurfaceSlot(
            maps, slotSectorIndices, spanSectorIndex: 1, RaycastRole.Floor, fallbackSlot: 0));
        // Sector 2 has no Ceiling role -> split ceiling map fallback slot 2.
        Assert.Equal(2, RaycastRenderSystem.ResolveSurfaceSlot(
            maps, slotSectorIndices, spanSectorIndex: 2, RaycastRole.Ceiling, fallbackSlot: 2));
        // Wall-only sector falls back to the global role provider.
        Assert.Equal(0, RaycastRenderSystem.ResolveSurfaceSlot(
            maps, slotSectorIndices, spanSectorIndex: 0, RaycastRole.Floor, fallbackSlot: 0));
        // No provider at all -> 255 sentinel (shader fallback color).
        Assert.Equal(255, RaycastRenderSystem.ResolveSurfaceSlot(
            maps, slotSectorIndices, spanSectorIndex: 0, RaycastRole.Ceiling, fallbackSlot: -1));
        Assert.Equal(4, RaycastRenderSystem.MaxSurfaceSlots);
    }

    [Fact]
    public void SurfaceLightConstants_TorchOnFloorSpan_MatchCpuSamplingAndIncludeElevationTerm()
    {
        var (scene, _) = SceneWithMap(play: true, activeTileSetPath: "walls");
        var map = MakeMazeMap(10, 10, (5, 5));
        var torchEntity = scene.Spawn("Torch", 80f, 176f);
        var torchTransform = torchEntity.GetComponent<TransformComponent>()!;
        torchTransform.Z = 16f; // standing on a 16 px floor span
        var torch = torchEntity.AddComponent<PointLight2D>();
        torch.Color = new Vector3(1f, 0.5f, 0.25f);
        torch.Intensity = 0.8f;
        torch.Radius = 128f;
        torch.FalloffPower = 2f;
        torch.CastShadows = false;

        var system = new RaycastRenderSystem();
        var lighting = system.BuildLighting(scene, map, 32);
        var posRadius = new Vector4[RaycastRenderSystem.MaxSurfaceLights];
        var colorBlend = new Vector4[RaycastRenderSystem.MaxSurfaceLights];
        var elevation = new float[RaycastRenderSystem.MaxSurfaceLights];
        int count = RaycastRenderSystem.PackSurfaceLightConstants(
            lighting, posRadius, colorBlend, elevation, RaycastRenderSystem.MaxSurfaceLights);

        Assert.Equal(1, count);
        Assert.Equal(new Vector4(80f, 176f, 128f, 2f), posRadius[0]);
        Assert.Equal(0.8f, colorBlend[0].X, 3);
        Assert.Equal(0.4f, colorBlend[0].Y, 3);
        Assert.Equal(0.2f, colorBlend[0].Z, 3);
        Assert.Equal(0f, colorBlend[0].W); // additive
        Assert.Equal(16f, elevation[0], 3);
        Assert.Equal(Vector4.Zero, posRadius[1]);
        Assert.Equal(0f, elevation[1]);

        // Planar point 50 px from the torch; floor span Z = 16 == torch Z, so
        // the elevation term is zero and shader constants reproduce the CPU
        // wall sample (position/radius/falloff/color parity).
        const float floorZ = 16f;
        var point = new Vector2(80f + 30f, 176f + 40f);
        float cpuAtten = RaycastRenderSystem.Attenuation(50f, posRadius[0].Z, posRadius[0].W) * 0.8f;
        var cpuSample = lighting.Sample(point);
        Assert.Equal(new Vector3(1f, 0.5f, 0.25f) * cpuAtten, cpuSample);

        float dx = point.X - posRadius[0].X;
        float dy = point.Y - posRadius[0].Y;
        float dz = elevation[0] - floorZ;
        float shaderDist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        Assert.Equal(50f, shaderDist, 3);
        float shaderAtten = RaycastRenderSystem.Attenuation(shaderDist, posRadius[0].Z, posRadius[0].W);
        Assert.Equal(cpuAtten / 0.8f, shaderAtten, 4);

        // Raise the torch to Z=48: the vertical term grows the distance and
        // darkens the floor contribution while the 2D CPU wall sample stays
        // unchanged (walls keep their pre-R5 2D lighting).
        torchTransform.Z = 48f;
        lighting = system.BuildLighting(scene, map, 32);
        RaycastRenderSystem.PackSurfaceLightConstants(
            lighting, posRadius, colorBlend, elevation, RaycastRenderSystem.MaxSurfaceLights);
        Assert.Equal(48f, elevation[0], 3);
        float elevatedDist = MathF.Sqrt(dx * dx + dy * dy + (elevation[0] - floorZ) * (elevation[0] - floorZ));
        Assert.Equal(MathF.Sqrt(50f * 50f + 32f * 32f), elevatedDist, 2);
        Assert.True(elevatedDist > 50f);
        Assert.True(RaycastRenderSystem.Attenuation(elevatedDist, posRadius[0].Z, posRadius[0].W)
            < RaycastRenderSystem.Attenuation(50f, posRadius[0].Z, posRadius[0].W));
        Assert.Equal(cpuSample, lighting.Sample(point));
    }
}
