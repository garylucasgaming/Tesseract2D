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
}
