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
        private readonly List<Billboard> _billboards = new();
        private readonly Dictionary<string, Texture2D> _textureCache = new();
        private readonly Dictionary<string, (DateTime Stamp, TileRuleset? Ruleset)> _rulesetCache = new();

        // Cached per-light 1D angular shadow maps (per-bin unoccluded depth
        // over the wall grid). Reused whenever a light's grid-relevant
        // snapshot (map, position, radius, tile size) is unchanged — static
        // and dynamic lights alike; a moving light simply misses the cache
        // and rebuilds, so the ILight2D.Static flag stays inert here.
        private readonly Dictionary<GameComponent, CachedShadowMap> _shadowCache = new();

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
        public void SetContentManager(ContentManager cm) => _content = cm;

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

                return ResolveRaycastMap(scene) != null;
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
        /// The map the raycast runs over: the scene's active map when it is a
        /// square grid with a tileset path, else the first square textured map.
        /// Maps without a tileset fall back to the normal 2D passes (the
        /// override needs wall textures to drive the frame).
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

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            var scene = ContextScene;
            if (scene?.Context.PlayState != true)
                return;

            var viewComponent = FindActiveView(scene);
            if (viewComponent == null)
                return;

            IRaycastView view = viewComponent;

            var map = ResolveRaycastMap(scene);
            if (map == null)
                return;

            var content = _content;
            var tileset = content == null ? null : GetOrLoadWallTexture(content, map);
            if (tileset == null)
                return;

            var viewport = spriteBatch.GraphicsDevice.Viewport;
            int vpW = Math.Max(1, viewport.Width);
            int vpH = Math.Max(1, viewport.Height);

            var eye = ResolveEye(scene, (GameComponent)viewComponent);
            int tileSize = map.TileSize > 0 ? map.TileSize : 32;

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
            float viewDistCells = view.ViewDistance > 0f ? view.ViewDistance / tileSize : float.MaxValue;

            // Cell space: the grid runs at map.Origin, 1 cell = tileSize px.
            float fx = (eye.X - map.Origin.X) / tileSize;
            float fy = (eye.Y - map.Origin.Y) / tileSize;

            int texColumns = ComputeTextureColumns(map, tileset, tileSize);
            var metrics = map.SprSheetMetrics;
            var ruleset = GetRuleset(map);
            float centerY = vpH * 0.5f;

            // The host's batch is already open (Deferred sort, PointClamp):
            // strips draw straight into it, walls first so billboards layer on
            // top in call order.
            CastColumns(map.Width, map.Height, map.IsCellColliderSolid, fx, fy, dirX, dirY, planeX, planeY, columns, tileSize, view.ViewDistance, viewDistCells, _depthColumns, _columnHits);

            // Per-column raycast lighting: scene lights shade the wall strips
            // in world space (occluded by the wall grid itself). Null when the
            // view opts out or the scene has no lights — the strips then keep
            // the plain distance-shading look, bit-identical to the pre-
            // lighting pass.
            var lighting = view.EnableLighting ? BuildLighting(scene, map, tileSize) : null;

            for (int col = 0; col < columns; col++)
            {
                var hit = _columnHits[col];
                if (!hit.Hit)
                    continue;

                // A ray starting inside a solid cell reports perp 0 — clamp so
                // the projected wall height stays finite.
                float perp = MathF.Max(hit.PerpCells, 1e-4f);
                float distPx = perp * tileSize;

                if (!TileDisplayResolver.TryResolveBaseTile(map, ruleset, map.GetGridValue(hit.CellX, hit.CellY), hit.CellX, hit.CellY, texColumns, out var baseTile))
                    continue; // unmapped grid value: hole, matching the tile pass

                var cellRect = TileDisplayResolver.SourceRect(baseTile, tileSize, texColumns, tileset.Width, tileset.Height, metrics);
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

            DrawBillboards(scene, spriteBatch, eye, dirX, dirY, planeX, planeY, focal, vpW, vpH, view, columns, stripW, centerY, lighting);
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
        }

        internal sealed class BillboardDepthOrder : IComparer<Billboard>
        {
            public int Compare(Billboard? x, Billboard? y)
                => (y?.DepthPx ?? 0f).CompareTo(x?.DepthPx ?? 0f);
        }

        private static readonly BillboardDepthOrder DepthOrder = new();

        internal static BillboardDepthOrder DepthOrderForTests => DepthOrder;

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
            float centerY,
            RaycastLighting? lighting)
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
                float top = centerY - billboard.ScreenH * 0.5f;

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

        internal readonly record struct RayHit(bool Hit, int CellX, int CellY, int Side, float PerpCells, float WallX, float RayDirX, float RayDirY);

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
