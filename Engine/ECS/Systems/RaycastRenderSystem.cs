using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Doom-like column caster (doc 29 §3): while the simulation plays and a
    /// scene carries an enabled raycast view — an integrated
    /// <see cref="RaycastCameraComponent"/> or a legacy
    /// <see cref="RaycastViewComponent"/> — this system renders the scene's
    /// square <see cref="Map"/> as first-person wall strips instead of the
    /// flat 2D tile pass.
    /// <para>
    /// Frame takeover is opt-in and conditional: <see cref="IsFrameOverrideActive"/>
    /// (checked by <c>GameScene.Render</c> and <c>SystemsManager.Render</c>)
    /// is true only when play mode is on AND an active view exists AND a
    /// textured square map resolves — otherwise the standard tile/sprite
    /// passes run unchanged, so edit mode and non-raycast scenes are untouched.
    /// When it IS active, the tile pass and the <c>SpriteRenderSystem</c>/
    /// <c>LightingSystem</c> draws are skipped for that scene and this pass
    /// drives the frame (walls first, then billboard sprites far→near with a
    /// per-column depth test against the wall depth buffer).
    /// </para>
    /// <para>
    /// Solid cells come from the same source <c>TileMapColliderSystem</c> uses
    /// (<see cref="Map.IsCellColliderSolid"/>) and wall textures are the map's
    /// own tileset sampled at the hit cell's tile source rect (the same
    /// <c>TileDisplayResolver</c> resolution the flat tile pass draws) — no
    /// new wall-texture data or database coupling. Update policy is
    /// <see cref="SystemUpdatePolicy.Manual"/>: the work is render-pass only
    /// and everything self-gates inside <see cref="Render"/> on
    /// <c>Context.PlayState</c>, so nothing runs in edit mode
    /// (<c>UsedInEditor</c> stays false).
    /// </para>
    /// </summary>
    public class RaycastRenderSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }

        // Wired per frame by SystemsManager.Render (the SetContentManager
        // pattern AudioSystem/AnimationSystem/LightingSystem use) — the tileset
        // loads through the project content root like the tile pass's textures.
        private ContentManager? _content;

        // Grow-only per-frame buffers: the wall depth (px) + raw hit per
        // screen column and the billboard candidate pool. No per-column
        // allocations per frame.
        private float[] _depthColumns = Array.Empty<float>();
        private RayHit[] _columnHits = Array.Empty<RayHit>();
        // R4 multi-span timeline buffers (per column, fixed capacity, reusable).
        private ColumnSpanRecord[] _columnSpans = Array.Empty<ColumnSpanRecord>();
        private int[] _columnSpanCounts = Array.Empty<int>();
        private WallFaceRecord[] _columnFaces = Array.Empty<WallFaceRecord>();
        private int[] _columnFaceCounts = Array.Empty<int>();
        private readonly List<Billboard> _billboards = new();
        private readonly Dictionary<string, Texture2D> _textureCache = new();
        private readonly Dictionary<string, (DateTime Stamp, TileRuleset? Ruleset)> _rulesetCache = new();

        // Cached per-light 1D angular shadow maps (per-bin unoccluded depth
        // over the wall grid). Reused whenever a light's grid-relevant
        // snapshot (map, position, radius, tile size) is unchanged — static
        // and dynamic lights alike; a moving light simply misses the cache
        // and rebuilds, so the ILight2D.Static flag stays inert here.
        private readonly Dictionary<GameComponent, CachedShadowMap> _shadowCache = new();

        // ---- R3 sector-path surface pass (doc 36 §3/§6) ----
        // One pixel-only Effect (Effects/raycast_floor) draws every floor and
        // ceiling span of the frame from a per-column span texture (CPU
        // written each frame) plus per-frame constants. Absent/uncompiled ->
        // the pass is skipped gracefully (legacy wall strips still draw).
        private const string SurfaceEffectKey = "raycast_floor";
        // R4 fixed per-column span slots: each span occupies 3 texture rows
        // (range, heights, meta) -> 4 spans * 3 rows = 12 row span texture.
        internal const int MaxSpansPerColumn = 4;
        internal const int SpanTextureRowsPerSpan = 3;
        internal const int SpanTextureHeight = MaxSpansPerColumn * SpanTextureRowsPerSpan;
        internal const int MaxWallFacesPerColumn = 8;
        internal const int MaxSurfaceLights = 16;
        // R5 per-span surface providers: up to one provider slot per resolved
        // sector that carries Floor/Ceiling roles (capped at the 4 span slots).
        internal const int MaxSurfaceSlots = MaxSpansPerColumn;
        private Effect? _surfaceEffect;
        private bool _surfaceEffectLoadFailed;
        private GraphicsDevice? _surfaceDevice;
        private Texture2D? _whitePixel;
        private Texture2D? _spanTexture;
        private readonly Texture2D?[] _surfaceGridTextures = new Texture2D?[MaxSurfaceSlots];
        private readonly RenderedSector?[] _surfaceSlotSectors = new RenderedSector?[MaxSurfaceSlots];
        private readonly List<int> _surfaceSlotSectorIndices = new(MaxSurfaceSlots);
        private readonly List<Map> _sectorMapsScratch = new();
        private Color[] _spanPixels = Array.Empty<Color>();
        private Color[] _gridPixels = Array.Empty<Color>();
        private readonly Vector4[] _lightPosRadius = new Vector4[MaxSurfaceLights];
        private readonly Vector4[] _lightColorBlend = new Vector4[MaxSurfaceLights];
        private readonly float[] _lightElevation = new float[MaxSurfaceLights];
        // One-shot/low-noise diagnostics for the sector surface pass.
        private bool _surfaceDiagSectorLogged;
        private bool _surfaceDiagNoEffectLogged;
        private bool _surfaceDiagNoDeviceLogged;
        private bool _surfaceDiagDrawLogged;

        // Per-frame provider role cache (sector index -> role flags / provider
        // slot) so span encoding never re-scans tile dictionaries per column.
        private bool[] _sectorHasFloorRole = Array.Empty<bool>();
        private bool[] _sectorHasCeilingRole = Array.Empty<bool>();
        private int[] _sectorToSurfaceSlot = Array.Empty<int>();

        // Provider grid textures only re-upload when their key changes.
        private struct GridCacheKey
        {
            public Map? Map;
            public int MapVersion;
            public int TilePropertiesVersion;
            public TileRuleset? Ruleset;
            public int TexColumns;
            public int Width;
            public int Height;

            public bool Matches(RenderedSector provider)
            {
                var map = provider.Map;
                return ReferenceEquals(Map, map)
                    && MapVersion == map.Version
                    && TilePropertiesVersion == map.TilePropertiesVersion
                    && ReferenceEquals(Ruleset, provider.Ruleset)
                    && TexColumns == provider.TexColumns
                    && Width == map.Width
                    && Height == map.Height;
            }

            public void Capture(RenderedSector provider)
            {
                var map = provider.Map;
                Map = map;
                MapVersion = map.Version;
                TilePropertiesVersion = map.TilePropertiesVersion;
                Ruleset = provider.Ruleset;
                TexColumns = provider.TexColumns;
                Width = map.Width;
                Height = map.Height;
            }
        }

        private readonly GridCacheKey[] _gridTextureCache = new GridCacheKey[MaxSurfaceSlots];
        // Reused sector-grid event scratch (was allocated every frame).
        [ThreadStatic]
        private static SectorGridEvent[]? _sectorEventScratch;
        [ThreadStatic]
        private static byte[][]? _sectorCellFlags;

        public RaycastRenderSystem()
        {
            // The warm cache mirrors the view entities (manual policy never
            // iterates it in buckets); view discovery uses the insertion-ordered
            // component bucket for deterministic "first view wins" like
            // CameraSystem's camera selection.
            RequiredComponents = Query.Has<RaycastViewComponent>().And<TransformComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.Manual;
        }

        /// <summary>Wired by SystemsManager.Render, like LightingSystem's content manager.</summary>
        public void SetContentManager(ContentManager cm)
        {
            if (ReferenceEquals(_content, cm))
                return;

            _content = cm;
            // A different content root may compile a new effect: drop the
            // cached instance and retry the lazy load on the next frame.
            if (_surfaceEffect != null && !_surfaceEffect.IsDisposed)
                _surfaceEffect.Dispose();
            _surfaceEffect = null;
            _surfaceEffectLoadFailed = false;
            _surfaceDiagSectorLogged = false;
            _surfaceDiagNoEffectLogged = false;
            _surfaceDiagDrawLogged = false;
        }

        /// <summary>Manual policy: render-pass only; nothing to tick.</summary>
        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
        }

        // ------------------------------------------------------------------
        // Frame takeover
        // ------------------------------------------------------------------

        /// <summary>
        /// True when this pass should replace the flat 2D passes for the frame:
        /// play mode AND an enabled <see cref="RaycastViewComponent"/> AND a
        /// textured square map. Read by <c>GameScene.Render</c> (tile pass) and
        /// <c>SystemsManager.Render</c> (sprite/lighting passes).
        /// </summary>
        public bool IsFrameOverrideActive
        {
            get
            {
                var scene = ContextScene;
                if (scene?.Context.PlayState != true)
                    return false;

                if (FindActiveView(scene) == null)
                    return false;

                return ResolveRaycastSectors(scene).Count > 0;
            }
        }

        /// <summary>
        /// First enabled raycast view in the scene's insertion-ordered
        /// component buckets (deterministic, mirrors CameraSystem's "first
        /// camera wins" selection): an integrated
        /// <see cref="RaycastCameraComponent"/> wins over a legacy
        /// <see cref="RaycastViewComponent"/>.
        /// </summary>
        public IRaycastView? FindActiveView(GameScene scene)
        {
            if (scene.Entities == null)
                return null;

            return (IRaycastView?)FindEnabledView<RaycastCameraComponent>(scene)
                   ?? FindEnabledView<RaycastViewComponent>(scene);
        }

        private static T? FindEnabledView<T>(GameScene scene)
            where T : GameComponent, IRaycastView
        {
            foreach (var entity in scene.Entities!.GetEntitiesWithComponent(typeof(T)))
            {
                if (!entity.isActive)
                    continue;

                var view = entity.GetComponent<T>();
                if (view is null || !view.isEnabled)
                    continue;

                return view;
            }

            return null;
        }

        /// <summary>
        /// R2 sector resolution: every enabled square textured map flagged
        /// <see cref="Map.IsRaycastGeometry"/> in <see cref="GameScene.SceneMaps"/>,
        /// in scene order. Scenes with none flagged keep the legacy single-map
        /// resolution (<see cref="ResolveRaycastMap"/>), preserving the exact
        /// pre-R2 render path. Flagged maps without a tileset are skipped
        /// (the override needs wall textures to drive the frame).
        /// </summary>
        internal IReadOnlyList<Map> ResolveRaycastSectors(GameScene scene)
        {
            List<Map>? sectors = null;
            foreach (var map in scene.SceneMaps)
            {
                if (map != null && IsSquareTexturedMap(map) && map.IsRaycastGeometry)
                    (sectors ??= new List<Map>()).Add(map);
            }

            if (sectors != null)
                return sectors;

            var legacy = ResolveRaycastMap(scene);
            return legacy != null ? new[] { legacy } : Array.Empty<Map>();
        }

        /// <summary>
        /// Legacy single-map resolution: the map the raycast runs over is the
        /// scene's active map when it is a square grid with a tileset path,
        /// else the first square textured map. Maps without a tileset fall back
        /// to the normal 2D passes (the override needs wall textures to drive
        /// the frame).
        /// </summary>
        internal Map? ResolveRaycastMap(GameScene scene)
        {
            if (IsSquareTexturedMap(scene.ActiveMap))
                return scene.ActiveMap;

            foreach (var map in scene.SceneMaps)
            {
                if (IsSquareTexturedMap(map))
                    return map;
            }

            return null;
        }

        private static bool IsSquareTexturedMap(Map? map)
            => map is { IsEnabled: true, GridType: MapGridType.Square, Grid: not null }
               && !string.IsNullOrWhiteSpace(map.TileSetPath);

        // ------------------------------------------------------------------
        // Render pass
        // ------------------------------------------------------------------

        // One-time frame-time probe: logs average raycast Render CPU time over
        // the first 120 frames, then disables itself for the rest of the session.
        private const int PerfProbeFrames = 120;
        private int _perfProbeCount;
        private long _perfProbeTicks;
        private bool _perfProbeDone;

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            if (_perfProbeDone)
            {
                RenderCore(gameObjects, spriteBatch, batchState);
                return;
            }

            long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            RenderCore(gameObjects, spriteBatch, batchState);
            long elapsedTicks = System.Diagnostics.Stopwatch.GetTimestamp() - startTicks;
            _perfProbeTicks += elapsedTicks;
            _perfProbeCount++;
            if (_perfProbeCount >= PerfProbeFrames)
            {
                _perfProbeDone = true;
                double avgMs = _perfProbeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _perfProbeCount;
                Log.Info($"[RaycastRenderSystem] Perf probe: avg Render {avgMs:F2} ms over {_perfProbeCount} frames");
            }
        }

        private void RenderCore(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState)
        {
            var scene = ContextScene;
            if (scene?.Context.PlayState != true)
                return;

            var viewComponent = FindActiveView(scene);
            if (viewComponent == null)
                return;

            IRaycastView view = viewComponent;

            var sectors = ResolveRaycastSectors(scene);
            if (sectors.Count == 0)
                return;

            // Hard invariant (doc 36 §5): scenes with NO IsRaycastGeometry map
            // keep the exact pre-R3 legacy path — fixed centerY placement, no
            // sky fill, no floor/ceiling shader pass. Everything R3 activates
            // only when at least one resolved sector is flagged.
            bool sectorPath = UsesSectorPath(sectors);

            var content = _content;
            if (content == null)
                return;

            // R2: each resolved sector renders with its own tileset/tile — a
            // wall strip samples the sector its nearest hit landed in. Sectors
            // whose tileset fails to load are dropped (exactly the legacy
            // early-return for the single-map path).
            var renderSectors = new List<RenderedSector>(sectors.Count);
            var castMaps = new List<Map>(sectors.Count);
            foreach (var sector in sectors)
            {
                var sectorTexture = GetOrLoadWallTexture(content, sector);
                if (sectorTexture == null)
                    continue;

                int sectorTileSize = sector.TileSize > 0 ? sector.TileSize : 32;
                renderSectors.Add(new RenderedSector(
                    sector,
                    sectorTexture,
                    sectorTileSize,
                    ComputeTextureColumns(sector, sectorTexture, sectorTileSize),
                    GetRuleset(sector),
                    sector.SprSheetMetrics));
                castMaps.Add(sector);
            }

            if (renderSectors.Count == 0)
                return;

            var viewport = spriteBatch.GraphicsDevice.Viewport;
            int vpW = Math.Max(1, viewport.Width);
            int vpH = Math.Max(1, viewport.Height);

            var eye = ResolveEye(scene, (GameComponent)viewComponent);

            // Camera basis: dir from the yaw, plane = perpendicular scaled by
            // tan(fov/2). With Y-down screen space the plane points to the
            // viewer's screen-right, so cameraX +1 (right column) adds plane.
            float fovRad = Math.Clamp(view.FovDegrees * MathF.PI / 180f, 0.02f, MathF.PI - 0.02f);
            float tanHalf = MathF.Tan(fovRad * 0.5f);
            float dirX = MathF.Cos(view.ViewYawRadians);
            float dirY = MathF.Sin(view.ViewYawRadians);
            float planeX = -dirY * tanHalf;
            float planeY = dirX * tanHalf;

            // Focal length over the horizontal FOV — walls and billboards
            // project with the same focal so world sizes stay consistent
            // (a tileSize-px wall at distance d fills focal*tileSize/d px).
            float focal = vpW * 0.5f / tanHalf;

            int columns = Math.Clamp((int)MathF.Round(vpW * view.ResolutionScale), 1, 8192);
            float stripW = (float)vpW / columns;
            EnsureDepthCapacity(columns);

            float centerY = vpH * 0.5f;
            // R5 stretch: pitch shears the horizon on the sector path only
            // (positive pitch = look up -> horizon shifts down in Y-down space).
            float horizon = sectorPath ? centerY + ComputeHorizonShear(view.Pitch, focal) : centerY;
            float eyeZ = view.EyeHeight + ResolveEyeZ(scene, (GameComponent)viewComponent);

            // R4: the sector path runs the multi-span timeline caster (merged
            // sector-boundary events + front-to-back vertical span clipping);
            // legacy no-sector scenes keep the R2 nearest-hit caster untouched.
            if (sectorPath)
            {
                // ViewDistance is a shading/billboard range, not a geometry
                // cutoff: the sector timeline must march to the enclosing map
                // geometry so far walls still render (instead of leaving the
                // uncovered-screen fallback gap as a floor/texture sliver).
                float marchDistancePx = ComputeSectorMarchDistance(castMaps, eye);
                CastSectorColumns(
                    castMaps, eye, eyeZ, dirX, dirY, planeX, planeY, columns,
                    view.ViewDistance, focal, horizon, vpH,
                    _columnSpans, _columnSpanCounts, _columnFaces, _columnFaceCounts,
                    _columnHits, _depthColumns, marchDistancePx);
            }
            else
            {
                CastColumns(castMaps, eye, dirX, dirY, planeX, planeY, columns, view.ViewDistance, _depthColumns, _columnHits);
            }

            // Per-column raycast lighting: scene lights shade the wall strips
            // in world space (occluded by the wall grid itself). Null when the
            // view opts out or the scene has no lights — the strips then keep
            // the plain distance-shading look, bit-identical to the pre-
            // lighting pass. R2 keeps lighting on the first resolved sector.
            var primarySector = renderSectors[0];
            var lighting = view.EnableLighting ? BuildLighting(scene, primarySector.Map, primarySector.TileSize) : null;

            // R3 sector path draw order (doc 36 §3): skybox fill -> floor/
            // ceiling shader pass -> wall strips -> billboards. Legacy scenes
            // skip all three new steps and stay bit-identical.
            if (sectorPath)
            {
                if (!_surfaceDiagSectorLogged)
                {
                    _surfaceDiagSectorLogged = true;
                    Log.Info($"[RaycastRenderSystem] Sector path engaged: sectors={renderSectors.Count} columns={columns} viewport={vpW}x{vpH} focal={focal:F1} horizon={horizon:F1} eyeZ={eyeZ:F1}");
                }
                DrawSkyFill(spriteBatch, vpW, vpH, view.SkyColor);
                DrawSurfacePass(
                    scene, spriteBatch, batchState, renderSectors, columns, vpW, vpH,
                    focal, horizon, eyeZ, eye, dirX, dirY, planeX, planeY, view, lighting);
            }

            if (sectorPath)
            {
                // R4 multi-span wall strips: every clipped face recorded by the
                // timeline caster (solid walls, step risers, upper bulkheads).
                for (int col = 0; col < columns; col++)
                {
                    int faceBase = col * MaxWallFacesPerColumn;
                    int faceCount = _columnFaceCounts[col];
                    for (int f = 0; f < faceCount; f++)
                    {
                        var face = _columnFaces[faceBase + f];
                        if (!face.Active)
                            continue;
                        DrawTimelineFace(
                            spriteBatch, face, renderSectors, view, lighting,
                            eye, dirX, dirY, planeX, planeY, columns, stripW,
                            col, eyeZ, focal, horizon);
                    }
                }
            }
            else
            {
                for (int col = 0; col < columns; col++)
                {
                    var hit = _columnHits[col];
                    if (!hit.Hit)
                        continue;

                    var sector = renderSectors[hit.SectorIndex];
                    var map = sector.Map;
                    var tileset = sector.Texture;
                    int tileSize = sector.TileSize;
                    int texColumns = sector.TexColumns;

                    // A ray starting inside a solid cell reports perp 0 — clamp so
                    // the projected wall height stays finite.
                    float perp = MathF.Max(hit.PerpCells, 1e-4f);
                    float distPx = perp * tileSize;

                    if (!TileDisplayResolver.TryResolveBaseTile(map, sector.Ruleset, map.GetGridValue(hit.CellX, hit.CellY), hit.CellX, hit.CellY, texColumns, out var baseTile))
                        continue; // unmapped grid value: hole, matching the tile pass

                    var cellRect = TileDisplayResolver.SourceRect(baseTile, tileSize, texColumns, tileset.Width, tileset.Height, sector.Metrics);
                    if (cellRect.Width <= 0 || cellRect.Height <= 0)
                        continue;

                    // Fractional hit position along the wall face → the 1px-wide
                    // texture column. Side-based mirroring keeps each face's
                    // texture un-mirrored from its approach direction (classic
                    // Wolf3D behavior, inverted for this camera plane's handedness
                    // — see WallTextureColumn).
                    int texX = WallTextureColumn(hit.WallX, hit.Side, hit.RayDirX, hit.RayDirY, cellRect.Width);

                    var slice = new Rectangle(cellRect.X + texX, cellRect.Y, 1, cellRect.Height);
                    float lineHeight = focal / perp;
                    float top = centerY - lineHeight * 0.5f;

                    var stripTint = WallShade(view, distPx, hit.Side);
                    if (lighting != null)
                    {
                        // World-space hit point for the lighting sample: the
                        // unnormalized per-column ray direction is dir + plane·cameraX,
                        // and the camera-axis distance in px is distPx (perp × tileSize),
                        // so hit = eye + rayDir·distPx.
                        float cameraX = (col + 0.5f) / columns * 2f - 1f;
                        var hitPx = new Vector2(eye.X + (dirX + planeX * cameraX) * distPx, eye.Y + (dirY + planeY * cameraX) * distPx);
                        var lit = stripTint.ToVector3() * lighting.Sample(hitPx);
                        stripTint = new Color(new Vector4(lit, 1f));
                    }

                    spriteBatch.Draw(
                        tileset,
                        new Vector2(col * stripW, top),
                        slice,
                        stripTint,
                        0f,
                        Vector2.Zero,
                        new Vector2(stripW, lineHeight / cellRect.Height),
                        SpriteEffects.None,
                        0f);
                }
            }

            DrawBillboards(
                scene, spriteBatch, eye, dirX, dirY, planeX, planeY, focal, vpW, vpH, view,
                columns, stripW, horizon, lighting, sectorPath, eyeZ, renderSectors);
        }

        /// <summary>
        /// Eye position: a <see cref="GameCameraComponent"/> on the view's own
        /// entity wins — anchored at its transform plus the camera offset (the
        /// same anchor formula CameraSystem uses, pre-smoothing, so a secondary
        /// camera still resolves deterministically) — then the
        /// CameraSystem-driven <c>ActiveCamera</c>, then the bare transform.
        /// </summary>
        internal static Vector2 ResolveEye(GameScene scene, GameComponent viewComponent)
        {
            var owner = viewComponent.gameObject;
            var ownCamera = owner?.GetComponent<GameCameraComponent>();
            if (ownCamera != null)
            {
                var ownTransform = owner?.GetComponent<TransformComponent>();
                return (ownTransform?.WorldPosition ?? Vector2.Zero) + ownCamera.Offset;
            }

            if (scene.HasActiveCamera)
                return scene.ActiveCamera.Position;

            var transform = owner?.GetComponent<TransformComponent>();
            return transform?.WorldPosition ?? Vector2.Zero;
        }

        /// <summary>
        /// Camera elevation for the sector path (doc 36 R4): the view entity's
        /// <see cref="TransformComponent.Z"/> is added to the view's
        /// <see cref="IRaycastView.EyeHeight"/> (step-up movers sync their
        /// camera child Z). Flat scenes keep transform Z at 0.
        /// </summary>
        internal static float ResolveEyeZ(GameScene scene, GameComponent viewComponent)
        {
            var transform = viewComponent.gameObject?.GetComponent<TransformComponent>();
            return transform?.Z ?? 0f;
        }

        /// <summary>
        /// R5 stretch pitch shearing: horizon shift in screen pixels (Y-down)
        /// for <paramref name="pitch"/> radians clamped to ±60°, positive
        /// pitch = looking up (horizon moves down: <c>+focal·tan(pitch)</c>).
        /// </summary>
        internal static float ComputeHorizonShear(float pitch, float focal)
        {
            float clamped = Math.Clamp(pitch, -RaycastCameraComponent.MaxPitchRadians, RaycastCameraComponent.MaxPitchRadians);
            return focal * MathF.Tan(clamped);
        }

        /// <summary>
        /// R5 billboard elevation anchor rule: an entity at
        /// <c>TransformComponent.Z == 0</c> anchors to its containing sector's
        /// floor; any non-zero Z is treated as an absolute world elevation in
        /// pixels (including raised sectors where movers sync Z to the floor).
        /// </summary>
        internal static float ResolveBillboardAnchorZ(float transformZ, float sectorFloor)
            => transformZ == 0f ? sectorFloor : transformZ;

        /// <summary>
        /// R5 billboard base projection (screen Y-down): base =
        /// horizon + focal·(eyeZ − anchorZ)/depthPx. Z=0 with floor 0 and the
        /// default eye height reproduces the pre-R5 floor-line anchor.
        /// </summary>
        internal static float ComputeBillboardBaseY(float horizon, float focal, float eyeZ, float anchorZ, float depthPx)
            => horizon + focal * (eyeZ - anchorZ) / MathF.Max(depthPx, 1e-4f);

        /// <summary>Draws one clipped timeline wall face (solid wall, step riser, or upper bulkhead) as a 1px texture column strip.</summary>
        private static void DrawTimelineFace(
            SpriteBatch spriteBatch,
            WallFaceRecord face,
            List<RenderedSector> renderSectors,
            IRaycastView view,
            RaycastLighting? lighting,
            Vector2 eye,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            int columns,
            float stripW,
            int col,
            float eyeZ,
            float focal,
            float horizon)
        {
            if (face.SectorIndex < 0 || face.SectorIndex >= renderSectors.Count)
                return;

            var sector = renderSectors[face.SectorIndex];
            var map = sector.Map;
            var tileset = sector.Texture;
            int tileSize = sector.TileSize;
            int texColumns = sector.TexColumns;

            if (!TileDisplayResolver.TryResolveBaseTile(map, sector.Ruleset, map.GetGridValue(face.CellX, face.CellY), face.CellX, face.CellY, texColumns, out var baseTile))
                return;

            var cellRect = TileDisplayResolver.SourceRect(baseTile, tileSize, texColumns, tileset.Width, tileset.Height, sector.Metrics);
            if (cellRect.Width <= 0 || cellRect.Height <= 0)
                return;

            int texX = WallTextureColumn(face.WallX, face.Side, face.RayDirX, face.RayDirY, cellRect.Width);

            float perp = MathF.Max(face.PerpCells, 1e-4f);
            float perpPx = perp * tileSize;
            float distPx = perpPx;

            float fullTop = horizon - (face.FaceTopHeight - eyeZ) * focal / perpPx;
            float fullBottom = horizon - (face.FaceBottomHeight - eyeZ) * focal / perpPx;
            float screenTop = face.ScreenTop;
            float screenBottom = face.ScreenBottom;
            float lineHeight = screenBottom - screenTop;
            float fullHeight = fullBottom - fullTop;
            if (lineHeight <= 0f)
                return;

            // Crop the texture vertically when the face is clipped by nearer
            // geometry or is a partial-height step/bulkhead face.
            int srcY = cellRect.Y;
            int srcH = cellRect.Height;
            if (fullHeight > 1e-4f)
            {
                float u0 = Math.Clamp((screenTop - fullTop) / fullHeight, 0f, 1f);
                float u1 = Math.Clamp((screenBottom - fullTop) / fullHeight, 0f, 1f);
                srcY = cellRect.Y + (int)MathF.Floor(u0 * cellRect.Height);
                int srcYEnd = cellRect.Y + (int)MathF.Ceiling(u1 * cellRect.Height);
                srcH = Math.Clamp(srcYEnd - srcY, 1, cellRect.Height);
                srcY = Math.Clamp(srcY, cellRect.Y, cellRect.Y + cellRect.Height - srcH);
            }

            var slice = new Rectangle(cellRect.X + texX, srcY, 1, srcH);
            var stripTint = WallShade(view, distPx, face.Side);
            if (lighting != null)
            {
                float cameraX = (col + 0.5f) / columns * 2f - 1f;
                var hitPx = new Vector2(eye.X + (dirX + planeX * cameraX) * distPx, eye.Y + (dirY + planeY * cameraX) * distPx);
                var lit = stripTint.ToVector3() * lighting.Sample(hitPx);
                stripTint = new Color(new Vector4(lit, 1f));
            }

            spriteBatch.Draw(
                tileset,
                new Vector2(col * stripW, screenTop),
                slice,
                stripTint,
                0f,
                Vector2.Zero,
                new Vector2(stripW, lineHeight / srcH),
                SpriteEffects.None,
                0f);
        }

        /// <summary>Linear distance shading to black at <see cref="RaycastViewComponent.ViewDistance"/>; side-facing (N/S) walls darken further for the classic depth read.</summary>
        private static Color WallShade(IRaycastView view, float distPx, int side)
        {
            float t = view.ViewDistance > 0f ? Math.Clamp(distPx / view.ViewDistance, 0f, 1f) : 0f;
            float shade = (1f - view.DistanceShading * t) * (side == 1 ? 0.75f : 1f);
            return new Color(shade, shade, shade, 1f);
        }

        /// <summary>
        /// Texture column for a wall hit: <paramref name="wallX"/> (the
        /// fractional position along the hit face) picks the texel column, and
        /// the approach direction mirrors one face so both faces of a wall
        /// block read un-mirrored on screen. The conditions are inverted
        /// relative to Lodev's sample because this camera plane is
        /// <c>(−dirY, dirX)·tanHalf</c> — the opposite handedness (screen-right
        /// is +plane), so "approaching along −axis" is the face that flips.
        /// </summary>
        internal static int WallTextureColumn(float wallX, int side, float rayDirX, float rayDirY, int faceTexelWidth)
        {
            int texX = (int)(wallX * faceTexelWidth);
            if ((side == 0 && rayDirX < 0) || (side == 1 && rayDirY > 0))
                texX = faceTexelWidth - 1 - texX;
            return Math.Clamp(texX, 0, faceTexelWidth - 1);
        }

        /// <summary>Sprite tint scaled by the same distance shading (no side darkening — sprites have no wall orientation), then by the raycast lighting sample at the sprite's world position.</summary>
        internal static Color BillboardShade(IRaycastView view, Vector3 tint, float distPx, RaycastLighting? lighting, Vector2 worldPos)
        {
            float t = view.ViewDistance > 0f ? Math.Clamp(distPx / view.ViewDistance, 0f, 1f) : 0f;
            float shade = 1f - view.DistanceShading * t;
            // SpriteComponent.Colour arrives in the 0–255 byte contract. The
            // float Color ctor expects 0–1 and clamps before ×255, so any
            // byte-scale product ≥ 1 saturates to white. Normalize the tint
            // first, then shade and light in normalized space (alpha stays
            // full, as before).
            var rgb = tint / 255f;
            var mult = lighting?.Sample(worldPos) ?? Vector3.One;
            return new Color(new Vector4(rgb * shade * mult, 1f));
        }

        private void EnsureDepthCapacity(int columns)
        {
            if (_depthColumns.Length >= columns)
                return;

            var next = new float[Math.Max(columns, _depthColumns.Length * 2)];
            _depthColumns = next;
            _columnHits = new RayHit[next.Length];
            _columnSpanCounts = new int[next.Length];
            _columnFaceCounts = new int[next.Length];
            _columnSpans = new ColumnSpanRecord[next.Length * MaxSpansPerColumn];
            _columnFaces = new WallFaceRecord[next.Length * MaxWallFacesPerColumn];
        }

        private static int ComputeTextureColumns(Map map, Texture2D tileset, int tileSize)
        {
            var metrics = map.SprSheetMetrics;
            int columns;
            if (metrics.IsSpritesheet)
            {
                (columns, _) = Spritesheet.ComputeGrid(
                    metrics.CellWidth,
                    metrics.CellHeight,
                    metrics.Spacing,
                    metrics.Margin,
                    tileset.Width,
                    tileset.Height);
            }
            else
            {
                columns = tileset.Width / tileSize;
            }

            return columns > 0 ? columns : 1;
        }

        // ------------------------------------------------------------------
        // Billboards: hooked SpriteComponents projected per column with a
        // depth test against the wall buffer (reads SpriteRenderSystem's
        // hooked list the same way LightingSystem does).
        // ------------------------------------------------------------------

        internal sealed class Billboard
        {
            public SpriteComponent Sprite = null!;
            public Texture2D Texture = null!;
            public Rectangle? Source;
            public Vector3 Tint;
            public Vector2 WorldPos;
            public float DepthPx;
            public float ScreenX;
            public float ScreenW;
            public float ScreenH;
            public float TransformZ;
        }

        internal sealed class BillboardDepthOrder : IComparer<Billboard>
        {
            public int Compare(Billboard? x, Billboard? y)
                => (y?.DepthPx ?? 0f).CompareTo(x?.DepthPx ?? 0f);
        }

        private static readonly BillboardDepthOrder DepthOrder = new();

        internal static BillboardDepthOrder DepthOrderForTests => DepthOrder;

        /// <summary>Per-frame render data for one resolved raycast sector.</summary>
        private sealed class RenderedSector
        {
            public Map Map { get; }
            public Texture2D Texture { get; }
            public int TileSize { get; }
            public int TexColumns { get; }
            public TileRuleset? Ruleset { get; }
            public TileSheetMetrics Metrics { get; }

            public RenderedSector(
                Map map,
                Texture2D texture,
                int tileSize,
                int texColumns,
                TileRuleset? ruleset,
                TileSheetMetrics metrics)
            {
                Map = map;
                Texture = texture;
                TileSize = tileSize;
                TexColumns = texColumns;
                Ruleset = ruleset;
                Metrics = metrics;
            }
        }

        // ------------------------------------------------------------------
        // R3 — floors/ceilings at one height + skybox (doc 36 §3/§6)
        // ------------------------------------------------------------------

        /// <summary>
        /// One column's open vertical span outside the wall strip. Upper spans
        /// are the ceiling/sky region above the wall strip; lower spans are
        /// the floor region below it. Single-height v1: both derive from the
        /// nearest hit's sector (stacked-room timeline is R4).
        /// </summary>
        internal readonly record struct ColumnSpan(
            bool Active,
            int YStart,
            int YEnd,
            int SectorIndex,
            float FloorHeight,
            float CeilingHeight,
            bool HasCeiling,
            bool IsUpper);

        /// <summary>R4 per-column timeline span slot (disjoint screen rows; IsUpper = ceiling or sky, else floor).</summary>
        internal readonly record struct ColumnSpanRecord(
            bool Active,
            int YStart,
            int YEnd,
            int SectorIndex,
            float FloorHeight,
            float CeilingHeight,
            bool HasCeiling,
            bool IsUpper);

        /// <summary>R4 per-column clipped wall face (solid wall, step riser, or upper bulkhead).</summary>
        internal readonly record struct WallFaceRecord(
            bool Active,
            int SectorIndex,
            int CellX,
            int CellY,
            int Side,
            float PerpCells,
            float WallX,
            float RayDirX,
            float RayDirY,
            float FaceBottomHeight,
            float FaceTopHeight,
            float ScreenTop,
            float ScreenBottom,
            bool IsStepFace);

        /// <summary>One sector-grid boundary crossing event along a column ray (merged across sectors by distance).</summary>
        internal struct SectorGridEvent : IComparable<SectorGridEvent>
        {
            public float DistPx;
            public int SectorIndex;
            public int CellX;
            public int CellY;
            public int Side;
            public float PerpCells;
            public float WallX;
            public bool Solid;

            public int CompareTo(SectorGridEvent other)
            {
                int c = DistPx.CompareTo(other.DistPx);
                return c != 0 ? c : SectorIndex.CompareTo(other.SectorIndex);
            }
        }

        /// <summary>
        /// R3 eye-height wall placement: projects a sector's floor/ceiling
        /// against <paramref name="eyeZ"/> around the fixed horizon (pitch/shear
        /// stays an R5 stretch). Distance is in world pixels
        /// (<paramref name="perpCells"/> × tile size), matching the previous
        /// focal/perp math when floor=0, ceiling=32, eye=16, tile=32.
        /// </summary>
        internal static void ComputeWallVerticalBounds(
            float eyeZ,
            float floorHeight,
            float ceilingHeight,
            int tileSize,
            float perpCells,
            float focal,
            float horizon,
            out float top,
            out float bottom)
        {
            float perpPx = MathF.Max(perpCells, 1e-4f) * (tileSize > 0 ? tileSize : 32);
            float scale = focal / perpPx;
            top = horizon - (ceilingHeight - eyeZ) * scale;
            bottom = horizon + (eyeZ - floorHeight) * scale;
        }

        /// <summary>
        /// CPU span recorder: computes the open span above (ceiling/sky) and
        /// below (floor) the wall strip of one column. A miss places a
        /// zero-height wall at the horizon so the primary sector still fills
        /// the column above/below the horizon.
        /// </summary>
        internal static void RecordColumnSpans(
            RayHit hit,
            Map sector,
            int sectorIndex,
            int tileSize,
            float eyeZ,
            float focal,
            float horizon,
            int vpH,
            out ColumnSpan upper,
            out ColumnSpan lower)
        {
            float floorHeight = sector.FloorHeight;
            float ceilingHeight = sector.CeilingHeight;
            bool hasCeiling = sector.HasCeiling;

            float top;
            float bottom;
            if (hit.Hit)
            {
                ComputeWallVerticalBounds(
                    eyeZ, floorHeight, ceilingHeight, tileSize,
                    hit.PerpCells, focal, horizon, out top, out bottom);
            }
            else
            {
                top = horizon;
                bottom = horizon;
            }

            int upperEnd = Math.Clamp((int)MathF.Ceiling(top), 0, vpH);
            int lowerStart = Math.Clamp((int)MathF.Floor(bottom), 0, vpH);

            upper = upperEnd > 0
                ? new ColumnSpan(true, 0, upperEnd, sectorIndex, floorHeight, ceilingHeight, hasCeiling, true)
                : new ColumnSpan(false, 0, 0, sectorIndex, floorHeight, ceilingHeight, hasCeiling, true);
            lower = vpH > lowerStart
                ? new ColumnSpan(true, lowerStart, vpH, sectorIndex, floorHeight, ceilingHeight, hasCeiling, false)
                : new ColumnSpan(false, 0, 0, sectorIndex, floorHeight, ceilingHeight, hasCeiling, false);
        }

        /// <summary>Span-texture row encoding: 16-bit yStart (R,G) + yEnd (B,A).</summary>
        internal static Color EncodeSpanRange(int yStart, int yEnd)
        {
            int s = Math.Clamp(yStart, 0, 65535);
            int e = Math.Clamp(yEnd, 0, 65535);
            return new Color((byte)((s >> 8) & 0xFF), (byte)(s & 0xFF), (byte)((e >> 8) & 0xFF), (byte)(e & 0xFF));
        }

        /// <summary>Span-texture height row encoding: two non-negative heights in 1/16 px fixed point (16 bits each, R,G and B,A).</summary>
        internal static Color EncodeHeightPair(float first, float second)
        {
            int a = Math.Clamp((int)MathF.Round(first * 16f), 0, 65535);
            int b = Math.Clamp((int)MathF.Round(second * 16f), 0, 65535);
            return new Color((byte)((a >> 8) & 0xFF), (byte)(a & 0xFF), (byte)((b >> 8) & 0xFF), (byte)(b & 0xFF));
        }

        /// <summary>
        /// R4/R5 span-texture meta row encoding: R = sector index, G = hasCeiling,
        /// B = isUpper (ceiling/sky), A = R5 surface provider slot (0..MaxSurfaceSlots-1,
        /// 255 = no provider -> shader fallback color).
        /// </summary>
        internal static Color EncodeSpanMeta(int sectorIndex, bool hasCeiling, bool isUpper, int providerSlot = 255)
            => new Color(
                (byte)(sectorIndex & 0xFF),
                (byte)(hasCeiling ? 1 : 0),
                (byte)(isUpper ? 1 : 0),
                (byte)(providerSlot >= 0 && providerSlot < MaxSurfaceSlots ? providerSlot : 255));

        /// <summary>True when any resolved sector is flagged IsRaycastGeometry — the R3/R4 path gate; false keeps the legacy path.</summary>
        internal static bool UsesSectorPath(IReadOnlyList<Map> sectors)
        {
            for (int i = 0; i < sectors.Count; i++)
            {
                if (sectors[i].IsRaycastGeometry)
                    return true;
            }

            return false;
        }

        internal static bool MapHasRaycastRole(Map map, RaycastRole role)
        {
            foreach (var kvp in map.TileIndexDataDictionary)
            {
                if (kvp.Value is TileDataComponent tile && tile.RaycastRole == role)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// R5 per-span surface provider resolution: the span's own sector slot
        /// when that sector's map carries <paramref name="role"/>, otherwise
        /// the first resolved sector carrying the role (the R3 split
        /// floor/ceiling maps remain the fallback), or 255 (none).
        /// </summary>
        internal static int ResolveSurfaceSlot(
            IReadOnlyList<Map> sectors,
            IReadOnlyList<int> slotSectorIndices,
            int spanSectorIndex,
            RaycastRole role,
            int fallbackSlot)
        {
            if (spanSectorIndex >= 0 && spanSectorIndex < sectors.Count
                && MapHasRaycastRole(sectors[spanSectorIndex], role))
            {
                for (int slot = 0; slot < slotSectorIndices.Count; slot++)
                {
                    if (slotSectorIndices[slot] == spanSectorIndex)
                        return slot;
                }
            }

            return fallbackSlot >= 0 && fallbackSlot < slotSectorIndices.Count ? fallbackSlot : 255;
        }

        private static float ResolveBillboardFloor(
            IReadOnlyList<RenderedSector> sectors,
            Vector2 worldPos,
            float fallback)
        {
            // Prefer the sector carrying the surface role (floor/ceiling
            // maps share the wall grid's floor height in v1), then any
            // containing sector; fall back to the primary sector's floor.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < sectors.Count; i++)
                {
                    var sector = sectors[i];
                    var map = sector.Map;
                    if (pass == 0 && !MapHasRaycastRole(map, RaycastRole.Floor))
                        continue;
                    int cellX = (int)MathF.Floor((worldPos.X - map.Origin.X) / sector.TileSize);
                    int cellY = (int)MathF.Floor((worldPos.Y - map.Origin.Y) / sector.TileSize);
                    if (cellX >= 0 && cellX < map.Width && cellY >= 0 && cellY < map.Height)
                        return map.FloorHeight;
                }
            }

            return fallback;
        }

        /// <summary>Flat sky fill for the sector path (open sky = HasCeiling false; ceilings/floors overdrawn by the shader pass, walls by strips).</summary>
        private void DrawSkyFill(SpriteBatch spriteBatch, int vpW, int vpH, Vector4 skyColor)
        {
            var device = spriteBatch.GraphicsDevice;
            if (device == null)
                return;

            var white = EnsureWhitePixel(device);
            spriteBatch.Draw(white, new Rectangle(0, 0, vpW, vpH), new Color(skyColor));
        }

        private Texture2D EnsureWhitePixel(GraphicsDevice device)
        {
            if (!ReferenceEquals(_surfaceDevice, device))
                ResetSurfaceResources(device);

            if (_whitePixel == null || _whitePixel.IsDisposed)
            {
                _whitePixel = new Texture2D(device, 1, 1, false, SurfaceFormat.Color);
                _whitePixel.SetData(new[] { Color.White });
            }

            return _whitePixel;
        }

        private void ResetSurfaceResources(GraphicsDevice device)
        {
            _whitePixel?.Dispose();
            _spanTexture?.Dispose();
            for (int i = 0; i < _surfaceGridTextures.Length; i++)
            {
                _surfaceGridTextures[i]?.Dispose();
                _surfaceGridTextures[i] = null;
            }
            _whitePixel = null;
            _spanTexture = null;
            Array.Clear(_gridTextureCache, 0, _gridTextureCache.Length);
            _surfaceDevice = device;
        }

        /// <summary>
        /// Lazy Effect load from project content (Effects/raycast_floor), the
        /// LightingSystem pattern. Headless / null device / missing asset ->
        /// false, never throws; the surface pass is then skipped and walls
        /// still render.
        /// </summary>
        internal bool TryEnsureSurfaceEffect(GraphicsDevice? device)
        {
            if (device == null || _content == null)
                return false;

            if (_surfaceEffect != null && !_surfaceEffect.IsDisposed)
                return true;

            if (_surfaceEffectLoadFailed)
                return false;

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(SurfaceEffectKey, AssetType.Effect);
                _surfaceEffect = _content.Load<Effect>(relativePath);
                return _surfaceEffect != null;
            }
            catch (Exception exception)
            {
                _surfaceEffectLoadFailed = true;
                _surfaceEffect = null;
                Log.Error($"[RaycastRenderSystem] Failed to load surface effect '{SurfaceEffectKey}': {exception.Message}");
                return false;
            }
        }

        internal bool HasSurfaceEffect => _surfaceEffect != null && !_surfaceEffect.IsDisposed;

        /// <summary>False when there is no GL device (headless tests) or the effect is not compiled/loaded.</summary>
        internal bool CanDrawSurfacePass(GraphicsDevice? device)
            => device != null && TryEnsureSurfaceEffect(device);

        private void DrawSurfacePass(
            GameScene scene,
            SpriteBatch batch,
            SpriteBatchState? batchState,
            List<RenderedSector> renderSectors,
            int columns,
            int vpW,
            int vpH,
            float focal,
            float horizon,
            float eyeZ,
            Vector2 eye,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            IRaycastView view,
            RaycastLighting? lighting)
        {
            var device = batch.GraphicsDevice;
            if (device == null)
            {
                if (!_surfaceDiagNoDeviceLogged)
                {
                    _surfaceDiagNoDeviceLogged = true;
                    Log.Info("[RaycastRenderSystem] Surface pass skipped: no graphics device (headless).");
                }
                return;
            }
            if (!TryEnsureSurfaceEffect(device))
            {
                if (!_surfaceDiagNoEffectLogged)
                {
                    _surfaceDiagNoEffectLogged = true;
                    Log.Info($"[RaycastRenderSystem] Surface pass skipped: effect '{SurfaceEffectKey}' not loaded (loadFailed={_surfaceEffectLoadFailed}).");
                }
                return;
            }

            var effect = _surfaceEffect;
            if (effect == null || effect.IsDisposed)
                return;

            var white = EnsureWhitePixel(device);
            if (_spanTexture == null || _spanTexture.IsDisposed ||
                _spanTexture.Width != columns || _spanTexture.Height != SpanTextureHeight)
            {
                _spanTexture?.Dispose();
                _spanTexture = new Texture2D(device, columns, SpanTextureHeight, false, SurfaceFormat.Color);
            }

            int spanTexelCount = columns * SpanTextureHeight;
            if (_spanPixels.Length < spanTexelCount)
                _spanPixels = new Color[Math.Max(spanTexelCount, _spanPixels.Length * 2)];

            // 2. R5 per-span surface provider slots: one slot per resolved
            //    sector carrying Floor or Ceiling roles (capped at
            //    MaxSurfaceSlots = 4). Each slot owns its sector's tileset
            //    texture + tile-index grid + origin/tile metrics.
            int sectorCount = renderSectors.Count;
            if (_sectorHasFloorRole.Length < sectorCount)
            {
                int capacity = Math.Max(sectorCount, Math.Max(8, _sectorHasFloorRole.Length * 2));
                _sectorHasFloorRole = new bool[capacity];
                _sectorHasCeilingRole = new bool[capacity];
                _sectorToSurfaceSlot = new int[capacity];
            }
            Array.Clear(_surfaceSlotSectors, 0, _surfaceSlotSectors.Length);
            _surfaceSlotSectorIndices.Clear();
            _sectorMapsScratch.Clear();
            for (int i = 0; i < sectorCount; i++)
            {
                var map = renderSectors[i].Map;
                _sectorMapsScratch.Add(map);
                _sectorHasFloorRole[i] = MapHasRaycastRole(map, RaycastRole.Floor);
                _sectorHasCeilingRole[i] = MapHasRaycastRole(map, RaycastRole.Ceiling);
                _sectorToSurfaceSlot[i] = -1;
            }
            for (int i = 0; i < sectorCount && _surfaceSlotSectorIndices.Count < MaxSurfaceSlots; i++)
            {
                if (!_sectorHasFloorRole[i] && !_sectorHasCeilingRole[i])
                    continue;
                int slot = _surfaceSlotSectorIndices.Count;
                _surfaceSlotSectorIndices.Add(i);
                _surfaceSlotSectors[slot] = renderSectors[i];
                _sectorToSurfaceSlot[i] = slot;
            }
            for (int slot = 0; slot < MaxSurfaceSlots; slot++)
                UpdateGridTexture(device, slot, _surfaceSlotSectors[slot], ref _surfaceGridTextures[slot]);

            int fallbackFloorSlot = -1;
            int fallbackCeilingSlot = -1;
            for (int slot = 0; slot < _surfaceSlotSectorIndices.Count; slot++)
            {
                int sectorIndex = _surfaceSlotSectorIndices[slot];
                if (fallbackFloorSlot < 0 && _sectorHasFloorRole[sectorIndex])
                    fallbackFloorSlot = slot;
                if (fallbackCeilingSlot < 0 && _sectorHasCeilingRole[sectorIndex])
                    fallbackCeilingSlot = slot;
            }

            // 1. R4/R5 multi-span encoding (fixed MaxSpansPerColumn slots, 3 rows
            //    per slot): row 0..3 ranges, row 4..7 floor/ceiling heights,
            //    row 8..11 meta (sector index, hasCeiling, isUpper, providerSlot).
            //    Unused slots encode an empty range (0,0) and zero meta.
            var emptyRange = EncodeSpanRange(0, 0);
            var emptyMeta = new Color((byte)0, (byte)0, (byte)0, (byte)255);
            for (int col = 0; col < columns; col++)
            {
                int spanBase = col * MaxSpansPerColumn;
                int spanCount = Math.Clamp(_columnSpanCounts[col], 0, MaxSpansPerColumn);
                for (int s = 0; s < MaxSpansPerColumn; s++)
                {
                    if (s < spanCount)
                    {
                        var span = _columnSpans[spanBase + s];
                        int fallback = span.IsUpper ? fallbackCeilingSlot : fallbackFloorSlot;
                        int providerSlot = fallback >= 0 ? fallback : 255;
                        int spanSector = span.SectorIndex;
                        if (spanSector >= 0 && spanSector < sectorCount)
                        {
                            bool hasRole = span.IsUpper ? _sectorHasCeilingRole[spanSector] : _sectorHasFloorRole[spanSector];
                            int slot = _sectorToSurfaceSlot[spanSector];
                            if (hasRole && slot >= 0)
                                providerSlot = slot;
                        }
                        _spanPixels[(0 * MaxSpansPerColumn + s) * columns + col] = EncodeSpanRange(span.YStart, span.YEnd);
                        _spanPixels[(1 * MaxSpansPerColumn + s) * columns + col] = EncodeHeightPair(span.FloorHeight, span.CeilingHeight);
                        _spanPixels[(2 * MaxSpansPerColumn + s) * columns + col] =
                            EncodeSpanMeta(span.SectorIndex, span.HasCeiling, span.IsUpper, providerSlot);
                    }
                    else
                    {
                        _spanPixels[(0 * MaxSpansPerColumn + s) * columns + col] = emptyRange;
                        _spanPixels[(1 * MaxSpansPerColumn + s) * columns + col] = EncodeHeightPair(0f, 0f);
                        _spanPixels[(2 * MaxSpansPerColumn + s) * columns + col] = emptyMeta;
                    }
                }
            }

            _spanTexture.SetData(_spanPixels, 0, spanTexelCount);

            if (!_surfaceDiagDrawLogged)
            {
                _surfaceDiagDrawLogged = true;
                int nonzeroCols = 0;
                int maxSpanCount = 0;
                long totalSpans = 0;
                for (int col = 0; col < columns; col++)
                {
                    int c = _columnSpanCounts[col];
                    if (c > 0) nonzeroCols++;
                    if (c > maxSpanCount) maxSpanCount = c;
                    totalSpans += c;
                }
                var slotsLog = new System.Text.StringBuilder();
                for (int slot = 0; slot < MaxSurfaceSlots; slot++)
                {
                    var provider = _surfaceSlotSectors[slot];
                    if (provider == null)
                    {
                        slotsLog.Append($" [slot{slot}: unused]");
                        continue;
                    }
                    var tex = provider.Texture;
                    slotsLog.Append($" [slot{slot}: map={provider.Map.MapName} tileset={tex.Width}x{tex.Height} texCols={provider.TexColumns}]");
                }
                Log.Info($"[RaycastRenderSystem] Surface pass draw: spansTotal={totalSpans} nonzeroCols={nonzeroCols}/{columns} maxPerCol={maxSpanCount} slots={_surfaceSlotSectorIndices.Count} quad=0,0,{vpW},{vpH} effect=loaded/{effect.CurrentTechnique?.Name} params={effect.Parameters.Count} providers={slotsLog}");
            }

            // 3. Per-frame constants.
            ApplySurfaceParameters(
                effect, vpW, vpH, columns, focal, horizon, eyeZ,
                eye, dirX, dirY, planeX, planeY, view, lighting);

            // 4. Fullscreen quad through a short effect sub-batch, restoring the
            //    host's state (SpriteBatchState pattern used by SpriteRenderSystem).
            var state = batchState ?? new SpriteBatchState();
            batch.End();
            state.Begin(batch, effect);
            batch.Draw(white, new Rectangle(0, 0, vpW, vpH), Color.White);
            batch.End();
            state.Begin(batch);
        }

        private void ApplySurfaceParameters(
            Effect effect,
            int vpW,
            int vpH,
            int columns,
            float focal,
            float horizon,
            float eyeZ,
            Vector2 eye,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            IRaycastView view,
            RaycastLighting? lighting)
        {
            SetEffectVector2(effect, "ViewportSize", new Vector2(vpW, vpH));
            SetEffectFloat(effect, "ColumnCount", columns);
            SetEffectFloat(effect, "EyeHeight", eyeZ);
            SetEffectFloat(effect, "Focal", focal);
            SetEffectFloat(effect, "Horizon", horizon);
            SetEffectVector2(effect, "CameraPos", eye);
            SetEffectVector2(effect, "CameraDir", new Vector2(dirX, dirY));
            SetEffectVector2(effect, "CameraPlane", new Vector2(planeX, planeY));
            SetEffectVector3(effect, "SkyColor", new Vector3(view.SkyColor.X, view.SkyColor.Y, view.SkyColor.Z));
            SetEffectFloat(effect, "DistanceShading", view.DistanceShading);
            SetEffectFloat(effect, "ViewDistance", view.ViewDistance);

            Vector3 ambientFloor = Vector3.One;
            Vector3 ambientMult = Vector3.One;
            if (lighting != null)
            {
                ambientFloor = lighting.AmbientFloor;
                ambientMult = lighting.AmbientMult;
            }

            int lightCount = PackSurfaceLightConstants(
                lighting, _lightPosRadius, _lightColorBlend, _lightElevation, MaxSurfaceLights);

            SetEffectVector3(effect, "AmbientFloor", ambientFloor);
            SetEffectVector3(effect, "AmbientMult", ambientMult);
            SetEffectFloat(effect, "LightCount", lightCount);
            var lightPosParam = effect.Parameters["LightPosRadius"];
            if (lightPosParam != null)
                lightPosParam.SetValue(_lightPosRadius);
            var lightColorParam = effect.Parameters["LightColorBlend"];
            if (lightColorParam != null)
                lightColorParam.SetValue(_lightColorBlend);
            var lightElevationParam = effect.Parameters["LightElevation"];
            if (lightElevationParam != null)
                lightElevationParam.SetValue(_lightElevation);

            SetEffectTexture(effect, "SpanTexture", _spanTexture);
            for (int slot = 0; slot < MaxSurfaceSlots; slot++)
                ApplySurfaceSlotParameters(effect, slot, _surfaceSlotSectors[slot], _surfaceGridTextures[slot]);
        }

        /// <summary>
        /// R5 surface light-constant packing (shared by the effect pass and
        /// headless parity tests): xy = world position, z = radius px,
        /// w = falloff power; color rgb = color·intensity, a = blend flag; and
        /// the per-light elevation Z in pixels (shader adds
        /// <c>(lightZ − surfaceZ)²</c> to the planar distance²).
        /// </summary>
        internal static int PackSurfaceLightConstants(
            RaycastLighting? lighting,
            Vector4[] positionRadius,
            Vector4[] colorBlend,
            float[] elevation,
            int maxLights)
        {
            int lightCount = 0;
            if (lighting != null)
            {
                for (int i = 0; i < lighting.Lights.Count && lightCount < maxLights; i++)
                {
                    var light = lighting.Lights[i];
                    positionRadius[lightCount] = new Vector4(light.Position.X, light.Position.Y, light.Radius, light.FalloffPower);
                    var color = light.Color * light.Intensity;
                    colorBlend[lightCount] = new Vector4(
                        color.X, color.Y, color.Z,
                        light.BlendMode == LightBlendMode.Multiplicative ? 1f : 0f);
                    elevation[lightCount] = light.Elevation;
                    lightCount++;
                }
            }

            for (int i = lightCount; i < maxLights; i++)
            {
                positionRadius[i] = Vector4.Zero;
                colorBlend[i] = Vector4.Zero;
                elevation[i] = 0f;
            }

            return lightCount;
        }

        private static void ApplySurfaceSlotParameters(
            Effect effect,
            int slot,
            RenderedSector? provider,
            Texture2D? gridTexture)
        {
            string prefix = "SurfaceSlot" + slot;
            if (provider == null || gridTexture == null)
            {
                SetEffectVector4(effect, prefix + "OriginTileCols", Vector4.Zero);
                SetEffectVector4(effect, prefix + "TilePixelTexSize", Vector4.Zero);
                SetEffectVector2(effect, prefix + "GridSize", Vector2.Zero);
                return;
            }

            var map = provider.Map;
            int tileSize = provider.TileSize > 0 ? provider.TileSize : 32;
            var metrics = provider.Metrics;
            float tileW = metrics.IsSpritesheet && metrics.CellWidth > 0 ? metrics.CellWidth : tileSize;
            float tileH = metrics.IsSpritesheet && metrics.CellHeight > 0 ? metrics.CellHeight : tileSize;

            SetEffectVector4(effect, prefix + "OriginTileCols",
                new Vector4(map.Origin.X, map.Origin.Y, tileSize, provider.TexColumns));
            SetEffectVector4(effect, prefix + "TilePixelTexSize",
                new Vector4(tileW, tileH, provider.Texture.Width, provider.Texture.Height));
            SetEffectVector2(effect, prefix + "GridSize", new Vector2(Math.Max(1, map.Width), Math.Max(1, map.Height)));
            SetEffectTexture(effect, "SurfaceTexture" + slot, provider.Texture);
            SetEffectTexture(effect, "SurfaceGridTexture" + slot, gridTexture);
        }

        private void UpdateGridTexture(GraphicsDevice device, int slot, RenderedSector? provider, ref Texture2D? texture)
        {
            if (provider == null)
            {
                texture?.Dispose();
                texture = null;
                _gridTextureCache[slot] = default;
                return;
            }

            var map = provider.Map;
            int width = Math.Max(1, map.Width);
            int height = Math.Max(1, map.Height);
            bool sameTexture = texture != null && !texture.IsDisposed
                && ReferenceEquals(texture.GraphicsDevice, device)
                && texture.Width == width && texture.Height == height;
            if (sameTexture && _gridTextureCache[slot].Matches(provider))
                return;

            if (!sameTexture)
            {
                texture?.Dispose();
                texture = new Texture2D(device, width, height, false, SurfaceFormat.Color);
            }

            int count = width * height;
            if (_gridPixels.Length < count)
                _gridPixels = new Color[Math.Max(count, _gridPixels.Length * 2)];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    byte code = 0;
                    int gridVal = map.GetGridValue(x, y);
                    if (gridVal > 0
                        && TileDisplayResolver.TryResolveBaseTile(
                            map, provider.Ruleset, gridVal, x, y, provider.TexColumns, out int baseTile)
                        && baseTile >= 0 && baseTile < 255)
                    {
                        // 0 = empty cell; valid sheet tile indices are stored +1.
                        code = (byte)(baseTile + 1);
                    }

                    _gridPixels[y * width + x] = new Color(code, (byte)0, (byte)0, (byte)255);
                }
            }

            texture.SetData(_gridPixels, 0, count);
            _gridTextureCache[slot].Capture(provider);
        }

        private static void SetEffectFloat(Effect effect, string name, float value)
        {
            var parameter = effect.Parameters[name];
            if (parameter != null)
                parameter.SetValue(value);
        }

        private static void SetEffectVector2(Effect effect, string name, Vector2 value)
        {
            var parameter = effect.Parameters[name];
            if (parameter != null)
                parameter.SetValue(value);
        }

        private static void SetEffectVector3(Effect effect, string name, Vector3 value)
        {
            var parameter = effect.Parameters[name];
            if (parameter != null)
                parameter.SetValue(value);
        }

        private static void SetEffectVector4(Effect effect, string name, Vector4 value)
        {
            var parameter = effect.Parameters[name];
            if (parameter != null)
                parameter.SetValue(value);
        }

        private static void SetEffectTexture(Effect effect, string name, Texture2D? value)
        {
            var parameter = effect.Parameters[name];
            if (parameter != null && value != null)
                parameter.SetValue(value);
        }

        private void DrawBillboards(
            GameScene scene,
            SpriteBatch batch,
            Vector2 eye,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            float focal,
            float vpW,
            float vpH,
            IRaycastView view,
            int columns,
            float stripW,
            float horizon,
            RaycastLighting? lighting,
            bool sectorPath = false,
            float eyeZ = 0f,
            IReadOnlyList<RenderedSector>? renderSectors = null)
        {
            var spriteSystem = scene.Systems?.spriteRenderSystem;
            if (spriteSystem == null)
                return;

            int count = 0;
            foreach (var sprite in spriteSystem.HookedSprites)
            {
                var owner = sprite.gameObject;
                if (owner == null || !owner.isActive || sprite.isUI)
                    continue;

                var texture = sprite.OverrideTexture ?? sprite.Texture;
                if (texture == null || texture.IsDisposed)
                    continue;

                var transform = owner.GetComponent<TransformComponent>();
                if (transform == null)
                    continue;

                float relX = transform.WorldPosition.X - eye.X;
                float relY = transform.WorldPosition.Y - eye.Y;
                var (transformX, transformY) = ProjectBillboard(relX, relY, dirX, dirY, planeX, planeY);
                if (transformY <= 0.0001f)
                    continue; // behind the camera plane

                if (view.ViewDistance > 0f && transformY > view.ViewDistance)
                    continue;

                // The billboard fills the transform's bounding box — the same
                // raw-size math SpriteRenderSystem.DrawSprite applies flat.
                float worldW = transform.SizeX * transform.Scale.X;
                float worldH = transform.SizeY * transform.Scale.Y;
                if (worldW <= 0f || worldH <= 0f)
                    continue;

                // Slot pool: reuse entries by index so a steady-state frame
                // allocates nothing.
                Billboard slot;
                if (count < _billboards.Count)
                    slot = _billboards[count];
                else
                {
                    slot = new Billboard();
                    _billboards.Add(slot);
                }
                count++;

                slot.Sprite = sprite;
                slot.Texture = texture;
                slot.Source = sprite.OverrideSourceRectangle ?? sprite.SourceRectangle;
                slot.Tint = sprite.Colour;
                slot.WorldPos = transform.WorldPosition;
                slot.DepthPx = transformY;
                slot.ScreenX = vpW * 0.5f * (1f + transformX / transformY);
                slot.ScreenW = focal * worldW / transformY;
                slot.ScreenH = focal * worldH / transformY;
                slot.TransformZ = transform.Z;
            }

            if (count == 0)
                return;

            // Painter's order: far first so near sprites overwrite them.
            _billboards.Sort(0, count, DepthOrder);

            for (int i = 0; i < count; i++)
            {
                var billboard = _billboards[i];
                var source = billboard.Source;
                int texW = source?.Width ?? billboard.Texture.Width;
                int texH = source?.Height ?? billboard.Texture.Height;
                int srcX = source?.X ?? 0;
                int srcY = source?.Y ?? 0;
                if (texW <= 0 || texH <= 0)
                    continue;

                float left = billboard.ScreenX - billboard.ScreenW * 0.5f;
                float top;
                if (sectorPath && renderSectors is { Count: > 0 })
                {
                    // R5 full elevation projection: Transform.Z == 0 anchors
                    // to the containing sector's floor (raised sectors work);
                    // non-zero Transform.Z is the absolute feet elevation.
                    float sectorFloor = ResolveBillboardFloor(renderSectors, billboard.WorldPos, renderSectors[0].Map.FloorHeight);
                    float anchorZ = ResolveBillboardAnchorZ(billboard.TransformZ, sectorFloor);
                    float baseY = ComputeBillboardBaseY(horizon, focal, eyeZ, anchorZ, billboard.DepthPx);
                    top = baseY - billboard.ScreenH;
                }
                else
                {
                    top = horizon - billboard.ScreenH * 0.5f;
                }

                int colStart = Math.Max(0, (int)MathF.Floor(left / stripW));
                int colEnd = Math.Min(columns - 1, (int)MathF.Ceiling((left + billboard.ScreenW) / stripW) - 1);
                if (colEnd < colStart)
                    continue;

                var color = BillboardShade(view, billboard.Tint, billboard.DepthPx, lighting, billboard.WorldPos);

                for (int col = colStart; col <= colEnd; col++)
                {
                    // Per-column depth test against the wall buffer; equality
                    // keeps the wall (a sprite flush with the wall face hides
                    // behind it).
                    if (billboard.DepthPx >= _depthColumns[col])
                        continue;

                    float u = ((col + 0.5f) * stripW - left) / billboard.ScreenW;
                    int texCol = Math.Clamp((int)(u * texW), 0, texW - 1);

                    batch.Draw(
                        billboard.Texture,
                        new Vector2(col * stripW, top),
                        new Rectangle(srcX + texCol, srcY, 1, texH),
                        color,
                        0f,
                        Vector2.Zero,
                        new Vector2(stripW, billboard.ScreenH / texH),
                        SpriteEffects.None,
                        0f);
                }
            }
        }

        // ------------------------------------------------------------------
        // Per-column raycast lighting: scene lights evaluated in world space
        // at each wall hit / billboard position. All occlusion comes from the
        // wall grid itself (no LightOccluder2D entities needed); a light's
        // visibility is a 1D radial shadow map — per-bin unoccluded depth
        // marched from the light — looked up O(1) per sample.
        // ------------------------------------------------------------------

        /// <summary>Bins per angular shadow map (≈2.8° resolution).</summary>
        internal const int ShadowBinCount = 128;

        internal sealed class LightSource
        {
            public Vector2 Position;
            public Vector3 Color;
            public float Intensity;
            public float Radius;
            public float FalloffPower;
            /// <summary>R5 light elevation (TransformComponent.Z, world px) for the floor shader's vertical falloff term.</summary>
            public float Elevation;
            public LightBlendMode BlendMode;
            public bool IsSpot;
            public float ConeHalfRadians;
            public float ConeFalloff;
            public Vector2 ConeDir;
            public float[]? Bins;   // per-bin unoccluded depth, cell units
            public float BinStep;
        }

        internal sealed class CachedShadowMap
        {
            public Map Map = null!;
            public int TileSize;
            public Vector2 Position;
            public float Radius;
            public float[] Bins = null!;
        }

        /// <summary>
        /// The frame's lighting state: the ambient floor (additive/multiplicative)
        /// plus the projected lights. <see cref="Sample"/> folds a world-space
        /// point's contributions into one RGB multiplier for the strip/sprite tint.
        /// </summary>
        internal sealed class RaycastLighting
        {
            public Vector3 AmbientFloor;
            public Vector3 AmbientMult = Vector3.One;
            public readonly List<LightSource> Lights = new();
            public int TileSize;

            public Vector3 Sample(Vector2 point)
            {
                // Additive accumulation clamps at white before the
                // multiplicative region tints apply (the flat pipeline's
                // lightmap is 8-bit between passes, so clamp-then-multiply).
                var additive = AmbientFloor;
                var multiplicative = AmbientMult;

                for (int i = 0; i < Lights.Count; i++)
                {
                    var light = Lights[i];
                    float dx = point.X - light.Position.X;
                    float dy = point.Y - light.Position.Y;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d >= light.Radius)
                        continue;

                    float atten = Attenuation(d, light.Radius, light.FalloffPower) * light.Intensity;
                    if (light.IsSpot)
                        atten *= ConeFactor(light.Position, light.ConeDir, light.ConeHalfRadians, light.ConeFalloff, point);
                    if (atten <= 0f)
                        continue;

                    if (light.Bins != null && !IsPointLit(light.Bins, light.BinStep, light.Position, point, TileSize))
                        continue;

                    var contribution = light.Color * atten;
                    if (light.BlendMode == LightBlendMode.Additive)
                        additive += contribution;
                    else
                        multiplicative *= Vector3.Clamp(contribution, Vector3.Zero, Vector3.One);
                }

                return Vector3.Clamp(additive, Vector3.Zero, Vector3.One) * multiplicative;
            }
        }

        internal RaycastLighting BuildLighting(GameScene scene, Map map, int tileSize)
        {
            var lighting = new RaycastLighting { TileSize = tileSize };
            var entities = scene.Entities;
            if (entities == null)
                return lighting;

            // Ambient: scene-wide fill, no occlusion (mirrors the flat pipeline).
            foreach (var entity in entities.GetEntitiesWithComponent(typeof(AmbientLight2D)))
            {
                if (!entity.isActive)
                    continue;

                var light = entity.GetComponent<AmbientLight2D>();
                if (light is null || !light.isEnabled)
                    continue;

                var fill = Vector3.Clamp(light.Color * light.Intensity, Vector3.Zero, Vector3.One);
                if (light.BlendMode == LightBlendMode.Additive)
                    lighting.AmbientFloor += fill;
                else
                    lighting.AmbientMult *= fill;
            }

            var seen = new HashSet<GameComponent>();
            GatherProjectedLights<PointLight2D>(lighting, scene, map, tileSize, seen, static _ => (false, 0f, 0f));
            GatherProjectedLights<SpotLight2D>(lighting, scene, map, tileSize, seen, static l => (true, l.ConeAngle * MathF.PI / 360f, l.ConeFalloff));

            // Drop cached shadow maps for lights that no longer exist.
            if (_shadowCache.Count > 0)
            {
                List<GameComponent>? stale = null;
                foreach (var key in _shadowCache.Keys)
                {
                    if (!seen.Contains(key))
                        (stale ??= new List<GameComponent>()).Add(key);
                }

                if (stale != null)
                {
                    foreach (var key in stale)
                        _shadowCache.Remove(key);
                }
            }

            return lighting;
        }

        private void GatherProjectedLights<T>(
            RaycastLighting lighting,
            GameScene scene,
            Map map,
            int tileSize,
            HashSet<GameComponent> seen,
            Func<T, (bool IsSpot, float ConeHalfRadians, float ConeFalloff)> coneOf)
            where T : GameComponent, ILight2D
        {
            foreach (var entity in scene.Entities!.GetEntitiesWithComponent(typeof(T)))
            {
                if (!entity.isActive)
                    continue;

                var light = entity.GetComponent<T>();
                if (light is null || !light.isEnabled)
                    continue;

                var transform = entity.GetComponent<TransformComponent>();
                if (transform is null)
                    continue;

                var position = transform.WorldPosition;
                float radius = MathF.Max(1f, light.Radius);
                var (isSpot, coneHalf, coneFalloff) = coneOf(light);

                var source = new LightSource
                {
                    Position = position,
                    Color = light.Color,
                    Intensity = light.Intensity,
                    Radius = radius,
                    FalloffPower = MathF.Max(0.05f, light.FalloffPower),
                    Elevation = transform.Z,
                    BlendMode = light.BlendMode,
                    IsSpot = isSpot,
                    ConeHalfRadians = coneHalf,
                    ConeFalloff = MathF.Max(0.05f, coneFalloff),
                    ConeDir = new Vector2(MathF.Cos(transform.Rotation), MathF.Sin(transform.Rotation)),
                };

                if (light.CastShadows)
                    source.Bins = AcquireShadowBins(light, map, position, radius, tileSize);

                if (source.Bins != null)
                    source.BinStep = MathF.PI * 2f / source.Bins.Length;

                lighting.Lights.Add(source);
                seen.Add(light);
            }
        }

        internal float[] AcquireShadowBins(GameComponent light, Map map, Vector2 position, float radius, int tileSize)
        {
            if (_shadowCache.TryGetValue(light, out var cached)
                && cached.Map == map
                && cached.TileSize == tileSize
                && Vector2.DistanceSquared(cached.Position, position) < 0.01f
                && MathF.Abs(cached.Radius - radius) < 0.01f)
                return cached.Bins;

            // Build: 1D radial shadow map — per-bin DDA march from the light
            // through the wall grid, recording the unoccluded depth in cell
            // units. The light's own cell never occludes (a torch may sit
            // flush against a wall face).
            float lightFx = (position.X - map.Origin.X) / tileSize;
            float lightFy = (position.Y - map.Origin.Y) / tileSize;
            int lightCellX = (int)MathF.Floor(lightFx);
            int lightCellY = (int)MathF.Floor(lightFy);
            float radiusCells = radius / tileSize;
            float binStep = MathF.PI * 2f / ShadowBinCount;

            bool IgnoreOwnCell(int x, int y) => x == lightCellX && y == lightCellY ? false : map.IsCellColliderSolid(x, y);

            var bins = new float[ShadowBinCount];
            for (int i = 0; i < ShadowBinCount; i++)
            {
                float angle = (i + 0.5f) * binStep;
                var hit = CastRay(map.Width, map.Height, IgnoreOwnCell, lightFx, lightFy, MathF.Cos(angle), MathF.Sin(angle), radiusCells);
                bins[i] = hit.Hit ? hit.PerpCells : radiusCells;
            }

            _shadowCache[light] = new CachedShadowMap
            {
                Map = map,
                TileSize = tileSize,
                Position = position,
                Radius = radius,
                Bins = bins,
            };
            return bins;
        }

        /// <summary>Radial falloff curve shared with the flat pipeline's gradient shapes (1 = linear, 2 = smooth quadratic).</summary>
        internal static float Attenuation(float distPx, float radiusPx, float falloffPower)
        {
            float t = 1f - Math.Clamp(distPx / radiusPx, 0f, 1f);
            return MathF.Pow(t, falloffPower);
        }

        /// <summary>Spot cone shape: 1 on the axis, 0 past the half-angle edge, ConeFalloff-sharp in between. A ≥360° cone lights everywhere.</summary>
        internal static float ConeFactor(Vector2 lightPos, Vector2 lightDir, float coneHalfRadians, float coneFalloff, Vector2 point)
        {
            if (coneHalfRadians >= MathF.PI)
                return 1f;

            float dx = point.X - lightPos.X;
            float dy = point.Y - lightPos.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6f)
                return 1f; // at the light's origin the axis applies

            float dot = (dx / len) * lightDir.X + (dy / len) * lightDir.Y;
            float angle = MathF.Acos(Math.Clamp(dot, -1f, 1f));
            if (angle >= coneHalfRadians)
                return 0f;

            return MathF.Pow(1f - angle / coneHalfRadians, coneFalloff);
        }

        /// <summary>
        /// Occlusion lookup against a light's angular shadow map: the sample
        /// direction picks a bin, and the point is lit when it is no farther
        /// than that bin's unoccluded depth. The bin ray quantizes depth, so
        /// the test allows a margin proportional to the bin width — this errs
        /// toward lit (light spilling around convex corners) rather than
        /// self-shadowing walls the light legitimately reaches.
        /// </summary>
        internal static bool IsPointLit(float[] bins, float binStep, Vector2 lightPos, Vector2 point, int tileSize)
        {
            float dx = point.X - lightPos.X;
            float dy = point.Y - lightPos.Y;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < 1e-6f)
                return true;

            float angle = MathF.Atan2(dy, dx);
            if (angle < 0f)
                angle += MathF.PI * 2f;
            int bin = (int)(angle / binStep) % bins.Length;

            float binDist = bins[bin] * tileSize;
            float margin = MathF.Max(2f, d * binStep);
            return d <= binDist + margin;
        }

        // ------------------------------------------------------------------
        // Castable math (internal static, exercised headless by Engine.Tests)
        // ------------------------------------------------------------------

        internal readonly record struct RayHit(bool Hit, int CellX, int CellY, int Side, float PerpCells, float WallX, float RayDirX, float RayDirY)
        {
            /// <summary>Sector map the hit landed in (R2 multi-map caster); null for the raw legacy <c>CastRay</c> overload.</summary>
            internal Map? Map { get; init; }

            /// <summary>Index into the resolved sector list passed to the multi-sector <c>CastColumns</c>.</summary>
            internal int SectorIndex { get; init; }
        }

        /// <summary>
        /// True when a cell participates in a raycast sector: in bounds and
        /// either carrying a grid tile value (sparse sector maps use 0 for
        /// absent cells) or per-cell tile data (headless fixtures / legacy
        /// SetTileData maps).
        /// </summary>
        internal static bool IsRaycastCellPresent(Map map, int x, int y)
        {
            if (x < 0 || x >= map.Width || y < 0 || y >= map.Height)
                return false;
            if (map.GetGridValue(x, y) != 0)
                return true;

            if (map.TileSource != null)
                return map.GetTileData(x, y) != null;

            var grid = map.TileDataGrid;
            return grid != null && grid[x, y] != null;
        }

        /// <summary>
        /// R2 ray solidity by role: on a raycast sector a cell is ray-solid iff
        /// its tile role is <see cref="RaycastRole.Wall"/>, or role
        /// <see cref="RaycastRole.None"/> falls back to the legacy
        /// <see cref="Map.IsCellColliderSolid"/>; <see cref="RaycastRole.Floor"/>
        /// and <see cref="RaycastRole.Ceiling"/> are never solid. Out-of-bounds
        /// cells are never solid. Reads the same per-cell data slot
        /// <see cref="Map.IsCellColliderSolid"/> uses.
        /// </summary>
        internal static bool IsRaycastCellSolid(Map map, int x, int y)
        {
            if (x < 0 || x >= map.Width || y < 0 || y >= map.Height)
                return false;

            TileDataComponent? data;
            if (map.TileSource != null)
            {
                data = map.GetTileData(x, y) as TileDataComponent;
            }
            else
            {
                var grid = map.TileDataGrid;
                data = grid != null ? grid[x, y] as TileDataComponent : null;
            }

            if (data != null)
            {
                if (data.RaycastRole == RaycastRole.Wall)
                    return true;
                if (data.RaycastRole == RaycastRole.Floor || data.RaycastRole == RaycastRole.Ceiling)
                    return false;
            }

            return map.IsCellColliderSolid(x, y);
        }

        /// <summary>
        /// Map-aware ray cast (R2): marches <paramref name="map"/>'s grid with
        /// <see cref="IsRaycastCellSolid"/> role solidity and tags the hit with
        /// the sector map.
        /// </summary>
        internal static RayHit CastRay(
            Map map,
            float fx,
            float fy,
            float rayDirX,
            float rayDirY,
            float viewDistCells)
        {
            var hit = CastRay(
                map.Width,
                map.Height,
                (x, y) => IsRaycastCellSolid(map, x, y),
                fx,
                fy,
                rayDirX,
                rayDirY,
                viewDistCells);
            return hit with { Map = map };
        }

        /// <summary>
        /// Classic DDA over a square grid, in cell units (1 cell = tileSize px
        /// at the caller). <paramref name="solid"/> is the engine's solid-cell
        /// source (<see cref="Map.IsCellColliderSolid"/>; out-of-bounds is not
        /// solid). <paramref name="viewDistCells"/> bounds the march — pass
        /// float.MaxValue for an unlimited ray, which then stops at the grid
        /// rectangle's slab exit (a straight ray can never re-enter it), so
        /// the march is always bounded. The starting cell counts as a hit
        /// (perp 0); the caller clamps the projected height.
        /// </summary>
        internal static RayHit CastRay(
            int mapWidth,
            int mapHeight,
            Func<int, int, bool> solid,
            float fx,
            float fy,
            float rayDirX,
            float rayDirY,
            float viewDistCells)
        {
            const float epsilon = 1e-9f;

            int mapX = (int)MathF.Floor(fx);
            int mapY = (int)MathF.Floor(fy);

            // Starting inside a solid cell: a hit at zero distance.
            if (solid(mapX, mapY))
                return new RayHit(true, mapX, mapY, 0, 0f, 0f, rayDirX, rayDirY);

            // Distance cap = the caller's view distance, intersected with the
            // slab-exit parameter of the grid rectangle. A straight ray can
            // cross a convex rectangle at most once, so past the slab exit no
            // cell can ever be hit — clamping to it bounds the march for an
            // unlimited view distance (no ~2³¹-step int wrap) and proves a
            // miss for out-of-bounds eyes facing away (tExit < 0).
            float cap = viewDistCells;
            {
                float tMin = float.NegativeInfinity;
                float tExit = float.PositiveInfinity;
                if (MathF.Abs(rayDirX) < epsilon)
                {
                    if (fx < 0f || fx >= mapWidth)
                        return default;
                }
                else
                {
                    float t0 = (0f - fx) / rayDirX;
                    float t1 = (mapWidth - fx) / rayDirX;
                    if (t0 > t1)
                        (t0, t1) = (t1, t0);
                    tMin = MathF.Max(tMin, t0);
                    tExit = MathF.Min(tExit, t1);
                }

                if (MathF.Abs(rayDirY) < epsilon)
                {
                    if (fy < 0f || fy >= mapHeight)
                        return default;
                }
                else
                {
                    float t0 = (0f - fy) / rayDirY;
                    float t1 = (mapHeight - fy) / rayDirY;
                    if (t0 > t1)
                        (t0, t1) = (t1, t0);
                    tMin = MathF.Max(tMin, t0);
                    tExit = MathF.Min(tExit, t1);
                }

                // The rectangle is entirely behind the ray (or the ray skips
                // past it): no hit is possible.
                if (tExit < MathF.Max(tMin, 0f))
                    return default;

                cap = MathF.Min(cap, tExit);
            }

            float deltaX = MathF.Abs(rayDirX) < epsilon ? float.MaxValue : MathF.Abs(1f / rayDirX);
            float deltaY = MathF.Abs(rayDirY) < epsilon ? float.MaxValue : MathF.Abs(1f / rayDirY);

            int stepX = rayDirX < 0f ? -1 : 1;
            int stepY = rayDirY < 0f ? -1 : 1;

            float sideDistX = rayDirX < 0f ? (fx - mapX) * deltaX : (mapX + 1f - fx) * deltaX;
            float sideDistY = rayDirY < 0f ? (fy - mapY) * deltaY : (mapY + 1f - fy) * deltaY;

            while (true)
            {
                int side;
                if (sideDistX < sideDistY)
                {
                    // The next boundary crossing lies past the distance cap.
                    if (sideDistX > cap)
                        return default;
                    mapX += stepX;
                    sideDistX += deltaX;
                    side = 0;
                }
                else
                {
                    if (sideDistY > cap)
                        return default;
                    mapY += stepY;
                    sideDistY += deltaY;
                    side = 1;
                }

                // Out-of-bounds cells are not solid (IsCellColliderSolid
                // contract); the slab cap ends the march once the ray is past
                // the rectangle, so this cannot loop unbounded.
                if (mapX < 0 || mapX >= mapWidth || mapY < 0 || mapY >= mapHeight)
                    continue;

                if (!solid(mapX, mapY))
                    continue;

                float perp = side == 0 ? sideDistX - deltaX : sideDistY - deltaY;
                float wallX = side == 0 ? fy + perp * rayDirY : fx + perp * rayDirX;
                wallX -= MathF.Floor(wallX);
                return new RayHit(true, mapX, mapY, side, perp, wallX, rayDirX, rayDirY);
            }
        }

        // ------------------------------------------------------------------
        // R4 — multi-span sector caster (doc 36 §3/§4/§6)
        // ------------------------------------------------------------------

        private const float EventGroupEpsilonPx = 0.01f;

        /// <summary>
        /// R4 per-column multi-sector cast: merges every sector grid's cell
        /// crossing events by world perpendicular distance, then walks outward
        /// maintaining the active sector (highest floor ≤ eyeZ among open
        /// sector cells at the point) and the still-uncovered screen row
        /// intervals. Emits clipped wall faces where heights change (step
        /// risers / upper bulkheads) and at solid wall cells, and records
        /// disjoint ceiling/floor spans (fixed <see cref="MaxSpansPerColumn"/>).
        /// </summary>
        internal static void CastSectorColumn(
            IReadOnlyList<Map> sectors,
            Vector2 eye,
            float eyeZ,
            float rayDirX,
            float rayDirY,
            float focal,
            float horizon,
            int vpH,
            float viewDistancePx,
            Span<ColumnSpanRecord> spans,
            out int spanCount,
            Span<WallFaceRecord> faces,
            out int faceCount)
            => CastSectorColumn(
                sectors, eye, eyeZ, rayDirX, rayDirY, focal, horizon, vpH,
                viewDistancePx, 0f, spans, out spanCount, faces, out faceCount);

        internal static void CastSectorColumn(
            IReadOnlyList<Map> sectors,
            Vector2 eye,
            float eyeZ,
            float rayDirX,
            float rayDirY,
            float focal,
            float horizon,
            int vpH,
            float viewDistancePx,
            float marchDistancePx,
            Span<ColumnSpanRecord> spans,
            out int spanCount,
            Span<WallFaceRecord> faces,
            out int faceCount)
        {
            int scratchSize = Math.Max(64, CountMaxSectorEvents(sectors));
            var events = new SectorGridEvent[scratchSize];
            var cellFlags = BuildSectorCellFlags(sectors);
            CastSectorColumnCore(
                sectors, cellFlags, eye, eyeZ, rayDirX, rayDirY, focal, horizon, vpH,
                viewDistancePx, marchDistancePx,
                spans, out spanCount, faces, out faceCount, events);
        }

        private static int CountMaxSectorEvents(IReadOnlyList<Map> sectors)
        {
            int total = 0;
            for (int i = 0; i < sectors.Count; i++)
            {
                var map = sectors[i];
                total += Math.Max(4, map.Width + map.Height + 4);
            }
            return total;
        }

        // Furthest corner of any sector map from the eye, plus a small margin:
        // the timeline march cap once ViewDistance no longer cuts geometry.
        internal static float ComputeSectorMarchDistance(IReadOnlyList<Map> sectors, Vector2 eye)
        {
            float maxSq = 0f;
            float margin = 0f;
            for (int i = 0; i < sectors.Count; i++)
            {
                var map = sectors[i];
                float tile = map.TileSize > 0 ? map.TileSize : 32f;
                if (tile > margin)
                    margin = tile;
                float x0 = map.Origin.X;
                float y0 = map.Origin.Y;
                float x1 = x0 + Math.Max(1, map.Width) * tile;
                float y1 = y0 + Math.Max(1, map.Height) * tile;
                float dx0 = eye.X - x0, dx1 = eye.X - x1;
                float dy0 = eye.Y - y0, dy1 = eye.Y - y1;
                float d = MathF.Max(
                    MathF.Max(dx0 * dx0 + dy0 * dy0, dx0 * dx0 + dy1 * dy1),
                    MathF.Max(dx1 * dx1 + dy0 * dy0, dx1 * dx1 + dy1 * dy1));
                if (d > maxSq)
                    maxSq = d;
            }

            return MathF.Sqrt(maxSq) + margin * 2f;
        }

        // Per-cell raycast classification bits, rebuilt once per cast call
        // (maps are tiny): avoids repeated tile-data/collider lookups in the
        // per-column, per-sector DDA march.
        private const byte CellFlagPresent = 1;
        private const byte CellFlagSolid = 2;

        private static byte[][] BuildSectorCellFlags(IReadOnlyList<Map> sectors)
        {
            var scratch = _sectorCellFlags;
            if (scratch == null || scratch.Length < sectors.Count)
                _sectorCellFlags = scratch = new byte[Math.Max(sectors.Count, 8)][];
            for (int i = 0; i < sectors.Count; i++)
            {
                var map = sectors[i];
                int width = Math.Max(0, map.Width);
                int height = Math.Max(0, map.Height);
                int count = width * height;
                var flags = scratch[i];
                if (flags == null || flags.Length < count)
                    scratch[i] = flags = new byte[Math.Max(count, 1)];
                for (int y = 0; y < height; y++)
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        bool solid = IsRaycastCellSolid(map, x, y);
                        bool present = IsRaycastCellPresent(map, x, y);
                        flags[row + x] = (byte)((present ? CellFlagPresent : 0) | (solid ? CellFlagSolid : 0));
                    }
                }
            }

            return scratch;
        }

        private static byte CellFlagsAt(byte[] flags, int width, int height, int x, int y)
        {
            if (x < 0 || x >= width || y < 0 || y >= height)
                return 0;
            return flags[y * width + x];
        }

        private static void CastSectorColumnCore(
            IReadOnlyList<Map> sectors,
            byte[][] cellFlags,
            Vector2 eye,
            float eyeZ,
            float rayDirX,
            float rayDirY,
            float focal,
            float horizon,
            int vpH,
            float viewDistancePx,
            float marchDistancePx,
            Span<ColumnSpanRecord> spans,
            out int spanCount,
            Span<WallFaceRecord> faces,
            out int faceCount,
            SectorGridEvent[] eventScratch)
        {
            spanCount = 0;
            faceCount = 0;
            int sectorCount = sectors.Count;
            if (sectorCount == 0)
                return;
            float marchCap = marchDistancePx > 0f ? marchDistancePx : viewDistancePx;

            int maxSpans = Math.Min(spans.Length, MaxSpansPerColumn);
            int maxFaces = Math.Min(faces.Length, MaxWallFacesPerColumn);
            const int uncoveredCapacity = 32;
            const float epsilon = 1e-4f;

            Span<int> curX = stackalloc int[sectorCount];
            Span<int> curY = stackalloc int[sectorCount];
            Span<int> eventSide = stackalloc int[sectorCount];
            Span<float> eventWallX = stackalloc float[sectorCount];
            Span<bool> eventHasCross = stackalloc bool[sectorCount];

            for (int i = 0; i < sectorCount; i++)
            {
                var map = sectors[i];
                float tile = map.TileSize > 0 ? map.TileSize : 32f;
                curX[i] = (int)MathF.Floor((eye.X - map.Origin.X) / tile);
                curY[i] = (int)MathF.Floor((eye.Y - map.Origin.Y) / tile);
            }

            int eventCount = 0;
            for (int i = 0; i < sectorCount; i++)
            {
                CollectSectorEvents(
                    sectors[i], cellFlags[i], i, eye, rayDirX, rayDirY, marchCap,
                    eventScratch, ref eventCount, eventScratch.Length);
            }
            if (eventCount > 1)
                Array.Sort(eventScratch, 0, eventCount);

            Span<(float Start, float End)> uncovered = stackalloc (float, float)[uncoveredCapacity];
            int uncoveredCount = 1;
            uncovered[0] = (0f, vpH);
            Span<(float Start, float End)> pieces = stackalloc (float, float)[uncoveredCapacity];

            int active = SelectActiveSector(sectors, cellFlags, curX, curY, eyeZ);
            int lastActive = active;
            float pPrev = 0f;
            int ei = 0;
            bool stopped = false;

            while (ei < eventCount && uncoveredCount > 0)
            {
                float d = eventScratch[ei].DistPx;
                if (marchCap > 0f && d > marchCap + 1e-3f)
                {
                    EmitSectorSurfaces(
                        sectors, active, pPrev, marchCap, eyeZ, focal, horizon, vpH,
                        uncovered, ref uncoveredCount, pieces,
                        spans, ref spanCount, maxSpans);
                    pPrev = marchCap;
                    stopped = true;
                    break;
                }

                if (d < pPrev)
                    d = pPrev;

                for (int i = 0; i < sectorCount; i++)
                    eventHasCross[i] = false;

                int groupEnd = ei;
                bool hasWall = false;
                SectorGridEvent wallEvent = default;
                int wallSector = -1;
                while (groupEnd < eventCount && eventScratch[groupEnd].DistPx <= d + EventGroupEpsilonPx)
                {
                    var ev = eventScratch[groupEnd];
                    int s = ev.SectorIndex;
                    curX[s] = ev.CellX;
                    curY[s] = ev.CellY;
                    eventHasCross[s] = true;
                    eventSide[s] = ev.Side;
                    eventWallX[s] = ev.WallX;

                    if (!hasWall && ev.Solid)
                    {
                        hasWall = true;
                        wallEvent = ev;
                        wallSector = s;
                    }
                    groupEnd++;
                }

                int newActive = SelectActiveSector(sectors, cellFlags, curX, curY, eyeZ);
                bool boundaryChange = newActive != active;
                if (boundaryChange || hasWall)
                {
                    // Surfaces of the current sector span the whole distance
                    // range since the last height change / wall face; cell
                    // crossings that keep the same sector need no split.
                    EmitSectorSurfaces(
                        sectors, active, pPrev, d, eyeZ, focal, horizon, vpH,
                        uncovered, ref uncoveredCount, pieces,
                        spans, ref spanCount, maxSpans);

                    if (boundaryChange)
                    {
                        if (active >= 0 && newActive >= 0)
                        {
                            EmitTransitionFaces(
                                sectors, active, newActive, d, eye, rayDirX, rayDirY,
                                eventHasCross, eventSide, eventWallX,
                                eyeZ, focal, horizon, vpH,
                                uncovered, ref uncoveredCount, pieces,
                                faces, ref faceCount, maxFaces);
                        }
                        active = newActive;
                        if (active >= 0)
                            lastActive = active;
                    }

                    if (hasWall)
                    {
                        int heightSector = active >= 0 ? active : wallSector;
                        float faceBottom = sectors[heightSector].FloorHeight;
                        float faceTop = sectors[heightSector].CeilingHeight;
                        float distPx = MathF.Max(wallEvent.DistPx, epsilon);
                        EmitFaceRecord(
                            wallSector, wallEvent.CellX, wallEvent.CellY, wallEvent.Side,
                            wallEvent.PerpCells, wallEvent.WallX, rayDirX, rayDirY,
                            faceBottom, faceTop, isStep: false, distPx,
                            eyeZ, focal, horizon,
                            uncovered, ref uncoveredCount, pieces,
                            faces, ref faceCount, maxFaces);
                    }

                    pPrev = d;
                }

                ei = groupEnd;
            }

            if (!stopped && active >= 0 && uncoveredCount > 0)
            {
                float end = marchCap > 0f && marchCap < 1e6f ? marchCap : 1e6f;
                if (end > pPrev)
                {
                    EmitSectorSurfaces(
                        sectors, active, pPrev, end, eyeZ, focal, horizon, vpH,
                        uncovered, ref uncoveredCount, pieces,
                        spans, ref spanCount, maxSpans);
                }
            }

            // Remaining uncovered rows: open sky above the horizon, last
            // active sector's floor below it (matches R3 miss fallback).
            for (int i = 0; i < uncoveredCount && spanCount < maxSpans; i++)
            {
                var (s, e) = uncovered[i];
                if (e <= s)
                    continue;

                int spanSector = lastActive >= 0 ? lastActive : 0;
                var spanMap = sectors[spanSector];

                float skyEnd = MathF.Min(e, horizon);
                if (skyEnd > s && s < horizon)
                {
                    AddSpanFromRange(
                        spans, ref spanCount, maxSpans, s, skyEnd,
                        spanSector, spanMap, hasCeiling: false, isUpper: true, vpH);
                }

                float floorStart = MathF.Max(s, horizon);
                if (e > floorStart)
                {
                    bool hasCeil = lastActive >= 0 && spanMap.HasCeiling;
                    AddSpanFromRange(
                        spans, ref spanCount, maxSpans, floorStart, e,
                        spanSector, spanMap, hasCeil, isUpper: false, vpH);
                }
            }
        }

        private static void CollectSectorEvents(
            Map map,
            byte[] cellFlags,
            int sectorIndex,
            Vector2 eye,
            float rayDirX,
            float rayDirY,
            float viewDistancePx,
            SectorGridEvent[] events,
            ref int eventCount,
            int maxEvents)
        {
            const float epsilon = 1e-9f;
            int mapWidth = map.Width;
            int mapHeight = map.Height;
            float tile = map.TileSize > 0 ? map.TileSize : 32f;
            float fx = (eye.X - map.Origin.X) / tile;
            float fy = (eye.Y - map.Origin.Y) / tile;

            int mapX = (int)MathF.Floor(fx);
            int mapY = (int)MathF.Floor(fy);

            byte prevFlags = CellFlagsAt(cellFlags, mapWidth, mapHeight, mapX, mapY);
            if ((prevFlags & CellFlagSolid) != 0 && eventCount < maxEvents)
            {
                events[eventCount++] = new SectorGridEvent
                {
                    DistPx = 0f,
                    SectorIndex = sectorIndex,
                    CellX = mapX,
                    CellY = mapY,
                    Side = 0,
                    PerpCells = 0f,
                    WallX = 0f,
                    Solid = true,
                };
            }

            float cap = viewDistancePx > 0f ? viewDistancePx / tile : float.MaxValue;
            float tMin = float.NegativeInfinity;
            float tExit = float.PositiveInfinity;
            if (MathF.Abs(rayDirX) < epsilon)
            {
                if (fx < 0f || fx >= mapWidth)
                    return;
            }
            else
            {
                float t0 = (0f - fx) / rayDirX;
                float t1 = (mapWidth - fx) / rayDirX;
                if (t0 > t1)
                    (t0, t1) = (t1, t0);
                tMin = MathF.Max(tMin, t0);
                tExit = MathF.Min(tExit, t1);
            }

            if (MathF.Abs(rayDirY) < epsilon)
            {
                if (fy < 0f || fy >= mapHeight)
                    return;
            }
            else
            {
                float t0 = (0f - fy) / rayDirY;
                float t1 = (mapHeight - fy) / rayDirY;
                if (t0 > t1)
                    (t0, t1) = (t1, t0);
                tMin = MathF.Max(tMin, t0);
                tExit = MathF.Min(tExit, t1);
            }

            if (tExit < MathF.Max(tMin, 0f))
                return;

            cap = MathF.Min(cap, tExit);

            float deltaX = MathF.Abs(rayDirX) < epsilon ? float.MaxValue : MathF.Abs(1f / rayDirX);
            float deltaY = MathF.Abs(rayDirY) < epsilon ? float.MaxValue : MathF.Abs(1f / rayDirY);
            int stepX = rayDirX < 0f ? -1 : 1;
            int stepY = rayDirY < 0f ? -1 : 1;
            float sideDistX = rayDirX < 0f ? (fx - mapX) * deltaX : (mapX + 1f - fx) * deltaX;
            float sideDistY = rayDirY < 0f ? (fy - mapY) * deltaY : (mapY + 1f - fy) * deltaY;

            while (eventCount < maxEvents)
            {
                int side;
                float perp;
                if (sideDistX < sideDistY)
                {
                    perp = sideDistX;
                    if (perp > cap)
                        break;
                    mapX += stepX;
                    sideDistX += deltaX;
                    side = 0;
                }
                else
                {
                    perp = sideDistY;
                    if (perp > cap)
                        break;
                    mapY += stepY;
                    sideDistY += deltaY;
                    side = 1;
                }

                // A non-solid cell crossing is only a caster event when the
                // cell's raycast classification (present/solid) changes. That
                // skips empty cells and present->present moves (role maps are
                // uniform per sector), cutting the per-column event list from
                // dozens to a handful. Solid cells always emit (wall faces).
                byte cellFlagsHere = CellFlagsAt(cellFlags, mapWidth, mapHeight, mapX, mapY);
                bool solid = (cellFlagsHere & CellFlagSolid) != 0;
                if (!solid && cellFlagsHere == prevFlags)
                {
                    prevFlags = cellFlagsHere;
                    continue;
                }
                prevFlags = cellFlagsHere;

                float wallX = side == 0 ? fy + perp * rayDirY : fx + perp * rayDirX;
                wallX -= MathF.Floor(wallX);
                events[eventCount++] = new SectorGridEvent
                {
                    DistPx = perp * tile,
                    SectorIndex = sectorIndex,
                    CellX = mapX,
                    CellY = mapY,
                    Side = side,
                    PerpCells = perp,
                    WallX = wallX,
                    Solid = solid,
                };
            }
        }

        private static int SelectActiveSector(
            IReadOnlyList<Map> sectors,
            byte[][] cellFlags,
            ReadOnlySpan<int> cellX,
            ReadOnlySpan<int> cellY,
            float eyeZ)
        {
            int best = -1;
            float bestFloor = float.NegativeInfinity;
            int above = -1;
            float aboveFloor = float.PositiveInfinity;

            for (int i = 0; i < sectors.Count; i++)
            {
                var map = sectors[i];
                int cx = cellX[i];
                int cy = cellY[i];
                byte flags = CellFlagsAt(cellFlags[i], map.Width, map.Height, cx, cy);
                if ((flags & CellFlagSolid) != 0)
                    continue;
                if (flags == 0)
                    continue;

                float floor = map.FloorHeight;
                if (floor <= eyeZ + 1e-3f)
                {
                    if (floor > bestFloor + 1e-4f)
                    {
                        bestFloor = floor;
                        best = i;
                    }
                }
                else if (floor < aboveFloor)
                {
                    aboveFloor = floor;
                    above = i;
                }
            }

            return best >= 0 ? best : above;
        }

        private static int ClipConsume(
            Span<(float Start, float End)> uncovered,
            ref int uncoveredCount,
            float a,
            float b,
            Span<(float Start, float End)> pieces)
        {
            int pieceCount = 0;
            if (b <= a)
                return 0;

            int write = 0;
            int capacity = uncovered.Length;
            for (int i = 0; i < uncoveredCount; i++)
            {
                var (s, e) = uncovered[i];
                if (e <= a || s >= b)
                {
                    if (write < capacity)
                        uncovered[write++] = (s, e);
                    continue;
                }

                float overlapStart = MathF.Max(s, a);
                float overlapEnd = MathF.Min(e, b);
                if (overlapEnd > overlapStart && pieceCount < pieces.Length)
                    pieces[pieceCount++] = (overlapStart, overlapEnd);

                if (s < a && write < capacity)
                    uncovered[write++] = (s, a);
                if (e > b && write < capacity)
                    uncovered[write++] = (b, e);
            }

            uncoveredCount = write;
            return pieceCount;
        }

        private static float ProjectHeight(float height, float perpPx, float eyeZ, float focal, float horizon)
        {
            float d = MathF.Max(perpPx, 1e-4f);
            float y = horizon - (height - eyeZ) * focal / d;
            if (float.IsNaN(y))
                return horizon;
            return Math.Clamp(y, -1e6f, 1e6f);
        }

        private static void AddSpanFromRange(
            Span<ColumnSpanRecord> spans,
            ref int spanCount,
            int maxSpans,
            float rangeStart,
            float rangeEnd,
            int sectorIndex,
            Map sector,
            bool hasCeiling,
            bool isUpper,
            int vpH)
        {
            if (spanCount >= maxSpans || rangeEnd <= rangeStart)
                return;

            const float epsilon = 1e-4f;
            int yStart = (int)MathF.Ceiling(rangeStart - epsilon);
            int yEnd = (int)MathF.Ceiling(rangeEnd - epsilon);
            yStart = Math.Clamp(yStart, 0, vpH);
            yEnd = Math.Clamp(yEnd, 0, vpH);
            if (yEnd <= yStart)
                return;

            spans[spanCount++] = new ColumnSpanRecord(
                true, yStart, yEnd, sectorIndex,
                sector.FloorHeight, sector.CeilingHeight, hasCeiling, isUpper);
        }

        private static void EmitSurfaceSpan(
            Span<(float Start, float End)> uncovered,
            ref int uncoveredCount,
            Span<(float Start, float End)> pieces,
            float rangeA,
            float rangeB,
            int sectorIndex,
            Map sector,
            bool isUpper,
            Span<ColumnSpanRecord> spans,
            ref int spanCount,
            int maxSpans,
            int vpH)
        {
            float a = MathF.Min(rangeA, rangeB);
            float b = MathF.Max(rangeA, rangeB);
            int pieceCount = ClipConsume(uncovered, ref uncoveredCount, a, b, pieces);
            for (int i = 0; i < pieceCount && spanCount < maxSpans; i++)
            {
                var (s, e) = pieces[i];
                AddSpanFromRange(
                    spans, ref spanCount, maxSpans, s, e,
                    sectorIndex, sector, sector.HasCeiling, isUpper, vpH);
            }
        }

        private static void EmitSectorSurfaces(
            IReadOnlyList<Map> sectors,
            int active,
            float p0,
            float p1,
            float eyeZ,
            float focal,
            float horizon,
            int vpH,
            Span<(float Start, float End)> uncovered,
            ref int uncoveredCount,
            Span<(float Start, float End)> pieces,
            Span<ColumnSpanRecord> spans,
            ref int spanCount,
            int maxSpans)
        {
            if (active < 0 || p1 <= p0 || uncoveredCount == 0)
                return;

            var sector = sectors[active];
            float floor0 = ProjectHeight(sector.FloorHeight, p0, eyeZ, focal, horizon);
            float floor1 = ProjectHeight(sector.FloorHeight, p1, eyeZ, focal, horizon);
            EmitSurfaceSpan(
                uncovered, ref uncoveredCount, pieces, floor0, floor1,
                active, sector, isUpper: false, spans, ref spanCount, maxSpans, vpH);

            if (sector.HasCeiling)
            {
                float ceil0 = ProjectHeight(sector.CeilingHeight, p0, eyeZ, focal, horizon);
                float ceil1 = ProjectHeight(sector.CeilingHeight, p1, eyeZ, focal, horizon);
                EmitSurfaceSpan(
                    uncovered, ref uncoveredCount, pieces, ceil0, ceil1,
                    active, sector, isUpper: true, spans, ref spanCount, maxSpans, vpH);
            }
        }

        private static void EmitFaceRecord(
            int sectorIndex,
            int cellX,
            int cellY,
            int side,
            float perpCells,
            float wallX,
            float rayDirX,
            float rayDirY,
            float faceBottom,
            float faceTop,
            bool isStep,
            float distPx,
            float eyeZ,
            float focal,
            float horizon,
            Span<(float Start, float End)> uncovered,
            ref int uncoveredCount,
            Span<(float Start, float End)> pieces,
            Span<WallFaceRecord> faces,
            ref int faceCount,
            int maxFaces)
        {
            if (faceTop <= faceBottom + 1e-5f)
                return;

            float topY = ProjectHeight(faceTop, distPx, eyeZ, focal, horizon);
            float bottomY = ProjectHeight(faceBottom, distPx, eyeZ, focal, horizon);
            float a = MathF.Min(topY, bottomY);
            float b = MathF.Max(topY, bottomY);
            int pieceCount = ClipConsume(uncovered, ref uncoveredCount, a, b, pieces);
            for (int i = 0; i < pieceCount && faceCount < maxFaces; i++)
            {
                var (s, e) = pieces[i];
                if (e <= s)
                    continue;
                faces[faceCount++] = new WallFaceRecord(
                    true, sectorIndex, cellX, cellY, side, perpCells, wallX, rayDirX, rayDirY,
                    faceBottom, faceTop, s, e, isStep);
            }
        }

        private static void EmitTransitionFaces(
            IReadOnlyList<Map> sectors,
            int oldActive,
            int newActive,
            float distPx,
            Vector2 eye,
            float rayDirX,
            float rayDirY,
            ReadOnlySpan<bool> eventHasCross,
            ReadOnlySpan<int> eventSide,
            ReadOnlySpan<float> eventWallX,
            float eyeZ,
            float focal,
            float horizon,
            int vpH,
            Span<(float Start, float End)> uncovered,
            ref int uncoveredCount,
            Span<(float Start, float End)> pieces,
            Span<WallFaceRecord> faces,
            ref int faceCount,
            int maxFaces)
        {
            var oldMap = sectors[oldActive];
            var newMap = sectors[newActive];

            int side = 0;
            float wallX = 0.5f;
            if (eventHasCross[newActive])
            {
                side = eventSide[newActive];
                wallX = eventWallX[newActive];
            }
            else
            {
                for (int i = 0; i < sectors.Count; i++)
                {
                    if (!eventHasCross[i])
                        continue;
                    side = eventSide[i];
                    wallX = eventWallX[i];
                    break;
                }
            }

            int textureSector = newActive;
            float tile = newMap.TileSize > 0 ? newMap.TileSize : 32f;
            // Cell entered by this column ray at distPx (exact even when the
            // caster suppressed same-class cell-crossing events).
            int cellX = (int)MathF.Floor((eye.X - newMap.Origin.X + rayDirX * distPx) / tile);
            int cellY = (int)MathF.Floor((eye.Y - newMap.Origin.Y + rayDirY * distPx) / tile);
            float perpCells = distPx / tile;

            // Step face (riser) when the new floor is higher; upper bulkhead
            // face when the new ceiling is lower. Step-downs and higher
            // ceilings stay open (the near floor/ceiling surfaces already
            // occlude what should not be seen).
            if (newMap.FloorHeight > oldMap.FloorHeight + 1e-4f)
            {
                EmitFaceRecord(
                    textureSector, cellX, cellY, side, perpCells, wallX, rayDirX, rayDirY,
                    oldMap.FloorHeight, newMap.FloorHeight, isStep: true, MathF.Max(distPx, 1e-4f),
                    eyeZ, focal, horizon,
                    uncovered, ref uncoveredCount, pieces,
                    faces, ref faceCount, maxFaces);
            }

            if (newMap.CeilingHeight < oldMap.CeilingHeight - 1e-4f)
            {
                EmitFaceRecord(
                    textureSector, cellX, cellY, side, perpCells, wallX, rayDirX, rayDirY,
                    newMap.CeilingHeight, oldMap.CeilingHeight, isStep: true, MathF.Max(distPx, 1e-4f),
                    eyeZ, focal, horizon,
                    uncovered, ref uncoveredCount, pieces,
                    faces, ref faceCount, maxFaces);
            }
        }

        /// <summary>
        /// R4 multi-column sector path cast (replaces the R2 nearest-hit
        /// caster in the sector render path): fills the per-column span and
        /// wall-face timelines plus the nearest-front-face hit/depth buffers
        /// billboards depth-test against.
        /// </summary>
        internal static void CastSectorColumns(
            IReadOnlyList<Map> sectors,
            Vector2 eye,
            float eyeZ,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            int columns,
            float viewDistancePx,
            float focal,
            float horizon,
            int vpH,
            ColumnSpanRecord[] spans,
            int[] spanCounts,
            WallFaceRecord[] faces,
            int[] faceCounts,
            RayHit[] hits,
            float[] depth,
            float marchDistancePx = 0f)
        {
            int scratchSize = Math.Max(64, CountMaxSectorEvents(sectors));
            var scratch = _sectorEventScratch;
            if (scratch == null || scratch.Length < scratchSize)
                _sectorEventScratch = scratch = new SectorGridEvent[scratchSize];
            var cellFlags = BuildSectorCellFlags(sectors);

            for (int col = 0; col < columns; col++)
            {
                float cameraX = (col + 0.5f) / columns * 2f - 1f;
                float rayDirX = dirX + planeX * cameraX;
                float rayDirY = dirY + planeY * cameraX;

                CastSectorColumnCore(
                    sectors, cellFlags, eye, eyeZ, rayDirX, rayDirY, focal, horizon, vpH,
                    viewDistancePx, marchDistancePx,
                    spans.AsSpan(col * MaxSpansPerColumn, MaxSpansPerColumn),
                    out spanCounts[col],
                    faces.AsSpan(col * MaxWallFacesPerColumn, MaxWallFacesPerColumn),
                    out faceCounts[col],
                    scratch);

                int faceBase = col * MaxWallFacesPerColumn;
                float bestDist = float.PositiveInfinity;
                WallFaceRecord bestFace = default;
                for (int f = 0; f < faceCounts[col]; f++)
                {
                    var face = faces[faceBase + f];
                    if (!face.Active || face.SectorIndex < 0 || face.SectorIndex >= sectors.Count)
                        continue;
                    float tile = sectors[face.SectorIndex].TileSize > 0 ? sectors[face.SectorIndex].TileSize : 32f;
                    float distPx = MathF.Max(face.PerpCells, 1e-4f) * tile;
                    if (distPx < bestDist)
                    {
                        bestDist = distPx;
                        bestFace = face;
                    }
                }

                if (!bestFace.Active || bestFace.SectorIndex < 0 || bestFace.SectorIndex >= sectors.Count)
                {
                    hits[col] = default;
                    depth[col] = viewDistancePx > 0f ? viewDistancePx : float.MaxValue;
                }
                else
                {
                    hits[col] = new RayHit(
                        true, bestFace.CellX, bestFace.CellY, bestFace.Side,
                        bestFace.PerpCells, bestFace.WallX, bestFace.RayDirX, bestFace.RayDirY)
                    {
                        Map = sectors[bestFace.SectorIndex],
                        SectorIndex = bestFace.SectorIndex,
                    };
                    depth[col] = bestDist;
                }
            }
        }

        /// <summary>
        /// Per-column wall cast: fills <paramref name="depth"/> (px — the
        /// perpendicular distance the billboard pass depth-tests against) and
        /// <paramref name="hits"/> for every column band across the camera
        /// plane, mirroring the per-column loop the render pass draws from.
        /// Misses store the view distance (or float.MaxValue when unlimited)
        /// so far sprites never depth-test against a miss.
        /// </summary>
        internal static void CastColumns(
            int mapWidth,
            int mapHeight,
            Func<int, int, bool> solid,
            float fx,
            float fy,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            int columns,
            int tileSize,
            float viewDistancePx,
            float viewDistCells,
            float[] depth,
            RayHit[] hits)
        {
            for (int col = 0; col < columns; col++)
            {
                // Symmetric camera-X across the strip band (also well-defined
                // for a single column).
                float cameraX = (col + 0.5f) / columns * 2f - 1f;
                float rayDirX = dirX + planeX * cameraX;
                float rayDirY = dirY + planeY * cameraX;

                var hit = CastRay(mapWidth, mapHeight, solid, fx, fy, rayDirX, rayDirY, viewDistCells);
                hits[col] = hit;
                depth[col] = hit.Hit
                    ? MathF.Max(hit.PerpCells, 1e-4f) * tileSize
                    : viewDistancePx > 0f ? viewDistancePx : float.MaxValue;
            }
        }

        /// <summary>
        /// R2 per-column multi-sector wall cast: marches every resolved sector
        /// grid in its own cell space (sector Origin + TileSize) along each
        /// column ray with role-based solidity
        /// (<see cref="IsRaycastCellSolid"/>) and keeps the nearest hit across
        /// sectors in world px. Each hit carries its sector index/map so the
        /// strip samples that sector's tileset. Misses store the view distance.
        /// </summary>
        internal static void CastColumns(
            IReadOnlyList<Map> sectors,
            Vector2 eye,
            float dirX,
            float dirY,
            float planeX,
            float planeY,
            int columns,
            float viewDistancePx,
            float[] depth,
            RayHit[] hits)
        {
            // One predicate per sector per frame (no per-column closures).
            var solids = new Func<int, int, bool>[sectors.Count];
            for (int i = 0; i < sectors.Count; i++)
            {
                var sector = sectors[i];
                solids[i] = (x, y) => IsRaycastCellSolid(sector, x, y);
            }

            for (int col = 0; col < columns; col++)
            {
                float cameraX = (col + 0.5f) / columns * 2f - 1f;
                float rayDirX = dirX + planeX * cameraX;
                float rayDirY = dirY + planeY * cameraX;

                var best = default(RayHit);
                float bestDistPx = float.PositiveInfinity;
                int bestSector = -1;

                for (int i = 0; i < sectors.Count; i++)
                {
                    var map = sectors[i];
                    int tileSize = map.TileSize > 0 ? map.TileSize : 32;
                    float fx = (eye.X - map.Origin.X) / tileSize;
                    float fy = (eye.Y - map.Origin.Y) / tileSize;
                    float viewDistCells = viewDistancePx > 0f ? viewDistancePx / tileSize : float.MaxValue;

                    var hit = CastRay(map.Width, map.Height, solids[i], fx, fy, rayDirX, rayDirY, viewDistCells);
                    if (!hit.Hit)
                        continue;

                    float distPx = MathF.Max(hit.PerpCells, 1e-4f) * tileSize;
                    if (distPx < bestDistPx)
                    {
                        bestDistPx = distPx;
                        bestSector = i;
                        best = hit;
                    }
                }

                if (bestSector >= 0)
                {
                    hits[col] = best with { Map = sectors[bestSector], SectorIndex = bestSector };
                    depth[col] = bestDistPx;
                }
                else
                {
                    hits[col] = default;
                    depth[col] = viewDistancePx > 0f ? viewDistancePx : float.MaxValue;
                }
            }
        }

        /// <summary>
        /// Inverse camera-plane projection of a billboard's relative position
        /// (world px): TransformY is the forward (perpendicular) distance in
        /// px — the depth the wall buffer tests against — and TransformX maps
        /// to the screen column via <c>viewportWidth/2 * (1 + X/Y)</c>.
        /// </summary>
        internal static (float TransformX, float TransformY) ProjectBillboard(
            float relX,
            float relY,
            float dirX,
            float dirY,
            float planeX,
            float planeY)
        {
            float det = planeX * dirY - dirX * planeY;
            if (MathF.Abs(det) < 1e-9f)
                return (0f, float.MaxValue); // degenerate FOV: nothing projects

            float invDet = 1f / det;
            float transformX = invDet * (dirY * relX - dirX * relY);
            float transformY = invDet * (-planeY * relX + planeX * relY);
            return (transformX, transformY);
        }

        // ------------------------------------------------------------------
        // Asset plumbing (the TileMapRenderSystem load conventions, trimmed to
        // the raycast pass's needs: one tileset texture + optional ruleset)
        // ------------------------------------------------------------------

        private Texture2D? GetOrLoadWallTexture(ContentManager cm, Map map)
        {
            var assetPath = map.TileSetPath;
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;

            // Direct project-relative key first, matching the tile pass's
            // resolution of nested texture folders.
            var directPath = AssetManager.GetContentRelativePath(assetPath, AssetType.Texture);
            if (_textureCache.TryGetValue(directPath, out var cached) && !cached.IsDisposed)
                return cached;

            try
            {
                var texture = cm.Load<Texture2D>(directPath);
                _textureCache[directPath] = texture;
                return texture;
            }
            catch (Exception)
            {
                // Falls through to the legacy stripped key; the error is
                // reported only once BOTH keys have failed.
            }

            var legacyPath = AssetManager.GetContentRelativePath(Path.GetFileNameWithoutExtension(assetPath), AssetType.Texture);
            if (string.Equals(legacyPath, directPath, StringComparison.OrdinalIgnoreCase))
            {
                Log.Error($"[RaycastRenderSystem] Failed to load tileset '{directPath}'; scene keeps the flat 2D view next frame.");
                return null;
            }

            if (_textureCache.TryGetValue(legacyPath, out cached) && !cached.IsDisposed)
                return cached;

            try
            {
                var texture = cm.Load<Texture2D>(legacyPath);
                _textureCache[legacyPath] = texture;
                return texture;
            }
            catch (Exception ex)
            {
                Log.Error($"[RaycastRenderSystem] Failed to load tileset '{directPath}' (legacy key '{legacyPath}' also missing): {ex.Message}");
                return null;
            }
        }

        private TileRuleset? GetRuleset(Map map)
        {
            var rawPath = map.TileRulesetPath;
            if (string.IsNullOrWhiteSpace(rawPath))
                return null;

            string absolutePath;
            if (Path.IsPathRooted(rawPath))
            {
                absolutePath = rawPath;
            }
            else
            {
                var projectRoot = map.ContextScene?.Context?.CurrentProjectRoot;
                absolutePath = !string.IsNullOrEmpty(projectRoot)
                    ? Path.Combine(projectRoot, rawPath)
                    : Path.Combine(_content?.RootDirectory ?? ".", rawPath);
            }

            DateTime stamp;
            try
            {
                stamp = File.GetLastWriteTimeUtc(absolutePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }

            if (_rulesetCache.TryGetValue(absolutePath, out var cached) && cached.Stamp == stamp)
                return cached.Ruleset;

            TileRuleset? ruleset = null;
            if (File.Exists(absolutePath))
            {
                try
                {
                    ruleset = TileRulesetSerializer.Load(absolutePath);
                }
                catch (Exception ex)
                {
                    Log.Error($"[RaycastRenderSystem] Failed to load ruleset '{absolutePath}': {ex.Message}");
                    ruleset = null;
                }
            }

            _rulesetCache[absolutePath] = (stamp, ruleset);
            return ruleset;
        }
    }
}
