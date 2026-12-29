using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Color = Microsoft.Xna.Framework.Color;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Owns the runtime lightmap render target, accumulates Tier 1 light
    /// contributions into it and composites it over the scene with a multiply
    /// blend (LIGHTING_PLAN.md, "LightingSystem").
    ///
    /// Phase 1: ambient/directional fills raise the floor, point/spot lights
    /// draw runtime-generated falloff gradients (additive or multiplicative
    /// per <see cref="ILight2D.BlendMode"/>), and lights flagged
    /// <see cref="ILight2D.Static"/> skip re-accumulation while their snapshot
    /// stays unchanged. Phase 2: the serialized modulation curve drives
    /// Intensity/Radius/Both via <see cref="LightModulationState"/>; lights
    /// with an active curve re-accumulate every frame.
    /// Phase 3 (Tier 2): a screen-space normals render target (half-res with
    /// the lightmap by default) is
    /// drawn from every sprite carrying a <see cref="SpriteComponent.NormalMap"/>
    /// (flip-corrected by the lighting .fx's NormalMapping technique), and the
    /// same .fx's LightAccumulation technique replaces the additive point/
    /// spot/directional gradient draws with true N·L + falloff sampling that
    /// normals target. The .fx is a project asset created from the engine
    /// template (Editor/Templates/.fx/lighting.fx) as Effects/lighting; when it
    /// is absent the system degrades to the Tier 1 gradient path unchanged.
    /// Phase 4 (cast shadows): entities with a <see cref="LightOccluder2D"/>
    /// join the query and their world-space silhouette is rasterized into a
    /// per-light 1D radial shadow map (point/spot lights with
    /// <see cref="ILight2D.CastShadows"/> only — directional/ambient ignore
    /// occluders); the shadow multiplies the light's own contribution before
    /// it accumulates, via a CPU-generated footprint texture drawn like the
    /// gradient textures (see EnsureShadowFootprint).
    /// </summary>
    public class LightingSystem : GameSystem, IDisposable
    {
        // The query unions every light component type (multiple light
        // components per entity are supported — one per type per entity,
        // which the accumulation loop iterates individually) plus the Phase 4
        // occluder component, so occluder-only entities reach the shadow pass.
        // The Or-group is additive: light-entity matching is unchanged, and
        // this query was already outside the bucket fast path (And-of-Has with
        // an Or child scans), so the wider match costs no planner work.
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        } = Query.Has<TransformComponent>().And(Query.Or(
            Query.Has<PointLight2D>(),
            Query.Has<SpotLight2D>(),
            Query.Has<TextureLight2D>(),
            Query.Has<DirectionalLight2D>(),
            Query.Has<AmbientLight2D>(),
            Query.Has<LightOccluder2D>()));

        // Lightmap (locked decision 8: half-res by default — cheaper, softens
        // falloff edges; the project manifest's Rendering.LightmapFullResolution
        // switches to full viewport resolution). Recreated on viewport size or
        // setting change; the composite covers exactly the region both hosts
        // draw the sprite pass into. _lightmapScale is lightmap pixels per
        // screen pixel (0.5 at half-res, 1 at full-res): every pass converts
        // screen-space geometry with it instead of a hardcoded 0.5.
        private RenderTarget2D? _lightmap;
        private GraphicsDevice? _lightmapDevice;
        private int _lightmapWidth;
        private int _lightmapHeight;
        private float _lightmapScale = 0.5f;

        // Tier 2: screen-space normals target, same size/lifecycle as the
        // lightmap (half-res default, full-res via the same manifest setting). Texel (0,0) is the top-left of the device viewport
        // (SpriteBatch Y-down space — the alignment convention the multiply
        // composite and the JuiceFX Light Map node both build on); unlit
        // texels hold the flat normal (0.5, 0.5, 1) so surfaces without a
        // normal map light as if facing the viewer.
        private RenderTarget2D? _normals;
        private static readonly Color FlatNormalColor = new(128, 128, 255);

        // Dirty tracking for Static lights: the accumulation is skipped while
        // every enabled light's snapshot (position, rotation, all authored
        // fields) matches the previous frame. LIMITS (documented per plan):
        // (1) a mixed static+dynamic scene re-accumulates ALL lights whenever
        // anything changes — preserving static contributions while
        // re-accumulating dynamics needs a second RT and is deliberately out
        // of Tier 1 scope; (2) the snapshot poll detects changes on the next
        // frame, not at edit time, so one frame of latency is possible; (3)
        // any light with an active modulation curve re-accumulates every
        // frame (HasActiveModulation in Accumulate), which includes a Static
        // light with a curve — animation and skip-reuse can't both hold.
        // Tier 2 adds: when the lighting .fx is loaded, normal-mapped sprites
        // get the same snapshot poll (position/rotation/scale/size/origin/
        // flip/normal texture) and a stale sprite also marks the accumulation
        // dirty, because the lightmap baked its N·L term from the old normals.
        private bool _needsAccumulation = true;

        // The camera view the last accumulation was baked with. The lightmap
        // is a screen-space target: panning or zooming the camera moves every
        // world object across it without touching any world-space snapshot
        // (the light anchors below are world-space), so the view matrix
        // itself must dirty the accumulation — a fully static scene would
        // otherwise keep its lights frozen in screen space while the world
        // scrolls underneath them.
        private Matrix _accumulatedView = Matrix.Identity;
        private bool _hasAccumulatedView;

        private sealed class LightSnapshot
        {
            // The light's visual anchor (LightAnchor), not the raw pivot: the
            // anchor also moves when Origin/Size/Scale change, so a Static
            // light re-accumulates on those edits too.
            public Vector2 Anchor;
            public float Rotation;
            public Vector3 Color;
            public float Intensity;
            public float Radius;
            public float FalloffPower;
            public float ConeAngle;
            public float ConeFalloff;
            public bool Static;
            public bool Enabled;
            public LightBlendMode BlendMode;
            public bool CastShadows;
            public string ModulationCurve = string.Empty;
            public LightModulationMode ModulationMode;
            // Texture lights only: an edited mask path must dirty a Static
            // light even though every shared light field is unchanged.
            public string TexturePath = string.Empty;
        }

        // Keyed by the component instance; a ConditionalWeakTable lets removed
        // components (and their snapshots) be collected instead of leaking.
        private readonly ConditionalWeakTable<GameComponent, LightSnapshot> _snapshots = new();
        private readonly List<(ILight2D light, TransformComponent transform)> _lights = new();
        // Gradient-path lights for the current accumulation (rebuilt each
        // pass; reused so the accumulation loop allocates no per-frame lists).
        private readonly List<(ILight2D light, TransformComponent transform)> _gradientLights = new();

        // Phase 2 curve modulation per light: resolved curve cached per
        // component instance plus the looping playback clock (advanced in
        // Update, read in the accumulation path below). Same lifetime policy
        // as the snapshots: dropped components collect with their state.
        private readonly ConditionalWeakTable<GameComponent, LightModulationState> _modulation = new();

        // ---------------- Phase 4: cast shadows ----------------

        // Directional/ambient lights ignore occluders (locked decision 5); only
        // point/spot lights with CastShadows build shadow maps, and only their
        // own contribution is darkened — the ambient/directional floor added
        // earlier in the accumulation re-lights fully dark regions.
        //
        // Shadow maps and footprints are rebuilt on every accumulation pass
        // (marked by _accumulationVersion). The existing dirty mechanism gates
        // how OFTEN that happens: static lights + static occluders with
        // unchanged snapshots reuse the last lightmap, so a fully static scene
        // pays the shadow cost zero times per frame. Same documented limits as
        // the lightmap: a mixed static/dynamic scene re-accumulates everything,
        // and a curve-modulated shadow light rebuilds its footprint each frame.
        //
        // FOOTPRINT-BLOCKING FALLBACK (considered per plan, not landed): a
        // cheaper mode where an occluder darkens a plain footprint region
        // (light's reach rect) instead of casting directional rays. It cannot
        // darken ONLY the owning light's contribution in accumulation space —
        // any mask multiplied into the lightmap would darken other lights and
        // the ambient floor too — so it would need the same per-light texture
        // this path already generates, with far worse light leakage (light
        // shining through walls the rays miss). The 1D radial map is therefore
        // the only mode; the per-light CPU footprint texture is the practical
        // cost cap (size clamped to MaxFootprintSize below).
        private const int MaxFootprintSize = 512;

        // Per shadow-casting light: the 1D visibility map (light-local angles)
        // and the CPU-rasterized footprint texture with falloff × shadow ×
        // tint baked in. Keyed by component instance like the other state
        // tables; removed components collect with their textures.
        private sealed class LightShadowState
        {
            public float[]? Map;
            public Texture2D? Footprint;
            public int FootprintSize;
            public long Version = -1;
            // Phase 5 hook: the 1D map uploaded as a resolution×1 texture for
            // in-shader sampling, gated by its own version (footprint and map
            // rebuild independently). Same lifetime policy: the component's
            // collection drops the texture with the state.
            public Texture2D? MapTexture;
            public long MapVersion = -1;
            // Reused footprint rasterization buffer (avoids a new up-to-
            // MaxFootprintSize² Color[] per light per accumulation).
            public Color[]? FootprintPixels;
        }

        private sealed class OccluderSnapshot
        {
            public Vector2 Position;
            public float Rotation;
            public Vector2 Scale;
            public OccluderShapeMode Shape;
            public Vector2 BoxSize;
            public List<Vector2> Vertices = new();
            public float ShadowStrength;
            public bool Enabled;
        }

        private readonly ConditionalWeakTable<GameComponent, LightShadowState> _shadows = new();
        private readonly ConditionalWeakTable<GameComponent, OccluderSnapshot> _occluderSnapshots = new();
        private readonly List<(LightOccluder2D occluder, TransformComponent transform)> _occluders = new();
        private readonly List<LightShadowMath.Edge> _occluderEdges = new();
        private long _accumulationVersion;
        private int _lastLightCount = -1;
        private int _lastOccluderCount = -1;
        // Shared 1D shadow-map upload buffer (sized to the map resolution).
        private Color[]? _shadowMapTexels;

        // ---------------- Tier 2 (normal-mapped lighting) ----------------

        /// <summary>
        /// The lighting .fx asset key relative to the project's Effects folder.
        /// The engine template (Editor/Templates/.fx/lighting.fx) is created as
        /// Effects/lighting through the existing New File → Effect path; it
        /// compiles in-process via EffectProcessor and hot-reloads through
        /// shader.reloadEffects like every other effect asset (decision 15:
        /// the light-buffer pass is a built-in-authored .fx, not a JuiceFX
        /// graph). Absent asset → Tier 1 gradient lighting unchanged.
        /// </summary>
        private const string LightingEffectKey = "lighting";

        private const string LightAccumulationTechnique = "LightAccumulation";
        private const string NormalMappingTechnique = "NormalMapping";

        // Loaded from the project's built content (SetContentManager wiring in
        // SystemsManager.Render, same pattern as AnimationSystem). Hot reload:
        // the built .xnb timestamp is polled each frame; a change triggers the
        // ShaderComponent fresh-load pattern (one-shot sibling ContentManager)
        // so the game's long-lived ContentManager cache is bypassed.
        private Effect? _lightingEffect;
        private ContentManager? _lightingContent;
        private DateTime _lightingEffectStamp;
        private bool _lightingEffectStampValid;
        private bool _lightingEffectFailed;
        private long _lastEffectStampPoll = long.MinValue;
        private const long EffectStampPollIntervalMs = 200;
        private bool _warnedMissingLightTechnique;
        private bool _warnedMissingNormalTechnique;
        // Whether the loaded lighting.fx declares the Phase 5 in-shader shadow
        // uniforms (ShadowMapEnabled + ShadowMapTexture). Recomputed per light
        // pass; older/hand-edited template copies keep the CPU footprint path.
        private bool _effectSupportsShaderShadows;

        // Normal-mapped sprite polling: the normals RT is redrawn every frame,
        // but a stale snapshot marks the lightmap accumulation dirty (its N·L
        // term sampled the previous normals). Keyed per component like the
        // light snapshots so removed sprites collect with their state.
        private sealed class NormalSnapshot
        {
            public Vector2 Position;
            public float Rotation;
            public Vector2 Scale;
            public Vector2 Size;
            public Vector2 Origin;
            public SpriteEffects Effects;
            public Texture2D? NormalMap;
        }

        private readonly ConditionalWeakTable<GameComponent, NormalSnapshot> _normalSnapshots = new();
        private int _normalSpriteCount;
        // Reused per frame: the collected normal-mapped sprite set and the
        // per-flip-state groups the normals pass batches by.
        private readonly List<(SpriteComponent sprite, TransformComponent transform)> _normalSprites = new();
        private readonly Dictionary<SpriteEffects, List<(SpriteComponent sprite, TransformComponent transform)>> _flipGroups = new();

        // Runtime gradient textures. Keyed by quantized falloff parameters so
        // a light's per-frame draw reuses a cached texture instead of
        // allocating one per light per frame; regeneration happens only when
        // the size/falloff key changes. Capped and wholesale-evicted when a
        // scene animates many distinct falloff values.
        private const int GradientSize = 256;
        private const int MaxCachedGradients = 48;
        private readonly Dictionary<string, Texture2D> _gradientCache = new();
        private Texture2D? _whitePixel;
        private GraphicsDevice? _whitePixelDevice;

        // Multiply blend for the composite: result = dest * src. White lightmap
        // leaves every pixel unchanged. Alpha is passed through untouched
        // (dest * 0 + dest * 1).
        private static readonly BlendState MultiplyBlend = new BlendState
        {
            ColorSourceBlend = Blend.Zero,
            ColorDestinationBlend = Blend.SourceColor,
            ColorBlendFunction = BlendFunction.Add,
            AlphaSourceBlend = Blend.Zero,
            AlphaDestinationBlend = Blend.One,
            AlphaBlendFunction = BlendFunction.Add
        };

        // Pure additive on color (One/One): light contributions sum into the
        // lightmap and saturate at white (the clamped additive floor). Alpha
        // is preserved untouched.
        private static readonly BlendState AdditiveBlend = new BlendState
        {
            ColorSourceBlend = Blend.One,
            ColorDestinationBlend = Blend.One,
            ColorBlendFunction = BlendFunction.Add,
            AlphaSourceBlend = Blend.Zero,
            AlphaDestinationBlend = Blend.One,
            AlphaBlendFunction = BlendFunction.Add
        };

        private bool _disposed;

        public LightingSystem()
        {
            // Lit editor live viewport shares the play-mode path (locked
            // decision 9), so this system runs in both.
            IsEnabled = true;
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        // Phase 2: advances per-light time and evaluates curve modulation;
        // static lights only re-evaluate when dirty. The collected light set
        // is the same one the render pass walks, so the clocks are advanced
        // for exactly the lights that will draw; resolution happens here (once
        // per key change, cached per component) rather than per frame per draw.
        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            CollectLights(gameObjects);

            foreach(var (light, _) in _lights)
                GetModulationState(light).Update(light.ModulationCurve ?? string.Empty, deltaTime);
        }

        /// <summary>
        /// Wired by SystemsManager.Render (like AnimationSystem's
        /// ContentManager): the project content root the lighting .fx loads
        /// from. A new content root invalidates the loaded effect.
        /// </summary>
        public void SetContentManager(ContentManager contentManager)
        {
            if(ReferenceEquals(_lightingContent, contentManager))
                return;

            _lightingContent = contentManager;
            _lightingEffect = null;
            _lightingEffectStampValid = false;
            _lightingEffectFailed = false;
        }

        /// <summary>
        /// The most recent accumulated lightmap, for the EngineLightMap binder
        /// contract (decision 16). Null before the first accumulation AND
        /// whenever the scene currently has no lights (the pass releases the
        /// targets on that transition); the binder treats a null bind as its
        /// white fully-lit fallback, so both states composite fully lit.
        /// </summary>
        public Texture2D? LightMapTexture => _lightmap;

        // Texture-light masks load from the same project-content pass as the
        // sprite textures (SystemsManager.Render calls this next to
        // SpriteRenderSystem.LoadSprites). Per-component idempotence rides on
        // TextureLight2D.IsTextureLoaded; a missing/broken path logs its error
        // there and leaves the texture null (the light is skipped at draw
        // time, never throws).
        public void LoadTextureLights(ContentManager contentManager, HashSet<GameObject> gameObjects)
        {
            foreach(var entity in gameObjects)
            {
                if(entity.GetComponent<TextureLight2D>() is { } light && !light.IsTextureLoaded)
                    light.LoadTexture(contentManager);
            }
        }

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            var device = spriteBatch.GraphicsDevice;

            // No lighting components in the scene → the entire pass is a no-op:
            // the lightmap would clear white and the composite would multiply
            // white (no visual change). Skip the batch break entirely instead
            // of paying the render-target round-trip. The targets are also
            // released here so LightMapTexture observes null: the
            // EngineLightMap binder treats a null bind as its white fully-lit
            // fallback (locked lighting decision 16), so effect sprites go
            // fully lit the frame after the last light disappears instead of
            // sampling the stale accumulated lightmap of the lit scene.
            // (One-frame stale window on the transition frame itself:
            // SystemsManager wires EngineLightMap before this pass runs.)
            // Collected here (not in Update) so a scene flip 0→N lights
            // resumes the pass next frame and stale state from a previous
            // scene can't leak through.
            CollectLights(gameObjects);
            if(_lights.Count == 0)
            {
                if(_lightmap != null)
                {
                    _lightmap.Dispose();
                    _lightmap = null;
                    _normals?.Dispose();
                    _normals = null;
                    _lightmapDevice = null;
                }
                return;
            }

            // Both hosts set the device viewport to the game region (the sprite
            // pass region) before scene.Systems.Render — the editor in
            // FrontendViewportRenderer, play mode in MonoGameFrameRenderer —
            // so the lightmap tracks exactly the composited world area.
            // Letterbox/alignment fine-tuning is Phase 3.
            int viewportWidth = device.Viewport.Width;
            int viewportHeight = device.Viewport.Height;
            if(viewportWidth <= 0 || viewportHeight <= 0)
                return;

            // MonoGame DesktopGL clears the BACK BUFFER every time
            // SetRenderTarget(null) re-binds it: GraphicsDevice.ApplyRenderTargets
            // clears whenever PresentationParameters.RenderTargetUsage ==
            // DiscardContents (the default). This pass must unbind its lightmap
            // mid-frame, AFTER the host batch already drew the scene into that
            // back buffer — the discard would erase the whole frame and the
            // composite below would then multiply the lightmap over black,
            // rendering the viewport black whenever any light component exists.
            // PreserveContents opts the host back buffer out of the discard
            // clear; ApplyRenderTargets reads the parameter object live on
            // every rebind, so an idempotent assignment here (no device
            // recreation, no restore — later RT passes benefit too) is enough.
            if(device.PresentationParameters.RenderTargetUsage != RenderTargetUsage.PreserveContents)
                device.PresentationParameters.RenderTargetUsage = RenderTargetUsage.PreserveContents;

            // Project-level lightmap resolution setting (B5 polish): the live
            // manifest is shared with the host context (ApplyProjectManifest),
            // so a settings change is picked up next frame and recreates the
            // targets through EnsureTargets. Both render paths (editor live
            // viewport and letterboxed play) run this same system.
            bool fullResolution = ContextScene?.Context?.CurrentProjectManifest?.Rendering?.LightmapFullResolution ?? false;

            // State defaults mirror SpriteBatch.Begin() defaults, which is what
            // hosts open their batches with when they pass no explicit state.
            batchState ??= new SpriteBatchState();

            // SetRenderTarget rewires the viewport to the target's bounds and
            // SetRenderTarget(null) resets it to the full back buffer — it does
            // NOT restore the host's letterboxed game viewport (same trap the
            // tilemap bake saves/restores around, TileMapRenderSystem bake).
            // Save both and restore before re-opening the host batch, or the
            // composite and every later draw land misaligned/stretched.
            var savedViewport = device.Viewport;
            var savedScissor = device.ScissorRectangle;

            // Batch break precedent: SpriteRenderSystem ends the host batch for
            // its effect groups and re-opens it statelessly afterwards; the
            // lighting pass mirrors that sb.End() → own pass → re-open pattern.
            spriteBatch.End();
            var rtBound = false;
            try
            {
                bool recreated = EnsureTargets(device, viewportWidth, viewportHeight, fullResolution);
                if(recreated)
                    _needsAccumulation = true;

                // Tier 2 normals pass: sprites with a normal map are drawn
                // into the screen-space normals target. It runs
                // BEFORE the accumulation (the lighting .fx samples it) and
                // is redrawn every frame the effect exists — sprites move and
                // edit independently of lights; only the lightmap
                // accumulation itself is dirty-gated (normals staleness marks
                // it dirty below). No lighting .fx asset → no normals pass
                // and Tier 1 gradient lighting unchanged.
                var lightingEffect = EnsureLightingEffect(device);
                if(lightingEffect != null)
                {
                    device.SetRenderTarget(_normals);
                    rtBound = true;
                    try
                    {
                        RenderNormals(device, spriteBatch, batchState, lightingEffect);
                    }
                    finally
                    {
                        device.SetRenderTarget(null);
                        rtBound = false;
                    }
                }

                // 1. Accumulate into the lightmap (skipped while every enabled
                //    light is static and unchanged; the last accumulation is
                //    reused). A scene with no enabled lights stays white —
                //    fully lit — so the multiply composite below is a no-op
                //    and sprites render unchanged.
                device.SetRenderTarget(_lightmap);
                rtBound = true;
                try
                {
                    Accumulate(device, spriteBatch, batchState, gameObjects, lightingEffect);
                }
                finally
                {
                    device.SetRenderTarget(null);
                    rtBound = false;
                }

                // 2. Composite: full-screen multiply of the lightmap. The draw
                //    is screen-space (identity transform) because the lightmap
                //    covers the device viewport exactly — the same region the
                //    sprite pass filled; the host's camera transform stays
                //    out of the composite. Host sampler parity is kept so
                //    sub-batch state stays consistent for later systems.
                //
                //    ALIGNMENT CONVENTION (Tier 2, both render paths): texel
                //    (0,0) of the lightmap is the top-left of the device
                //    viewport, Y grows downward — the same space every engine
                //    RT draw uses. Both hosts set the device viewport to the
                //    game region (letterbox included) before scene.Systems
                //    Render, so (a) world-space draws into the lightmap use
                //    the host camera view * 0.5 scale (same transform as the
                //    sprite pass, aligned by construction in the editor and
                //    letterboxed play mode) and (b) screen-space consumers
                //    sample uv = viewport pixel / viewport size. On DesktopGL
                //    SV_POSITION is gl_FragCoord: bottom-up and window
                //    relative, so the JuiceFX Light Map / screenUv nodes
                //    normalize with EngineViewportOrigin + a Y flip (see
                //    JuiceFxNodeRegistry).
                //
                //    The accumulation's finally above already unbound the RT,
                //    which reset the device viewport to the FULL back buffer.
                //    The composite must multiply exactly the region the sprite
                //    pass drew into, so restore the host's letterboxed game
                //    viewport HERE, not only in the outer finally: with a
                //    project RES letterboxed into a larger host, backbuffer-
                //    space drawing put the lightmap at the window's top-left —
                //    lights offset left/up from their objects and an unlit
                //    strip left uncovered at the right/bottom.
                device.Viewport = savedViewport;
                device.ScissorRectangle = savedScissor;
                var compositeState = new SpriteBatchState
                {
                    BlendState = MultiplyBlend,
                    SamplerState = batchState.SamplerState,
                    TransformMatrix = null
                };
                compositeState.Begin(spriteBatch);
                spriteBatch.Draw(
                    _lightmap,
                    new Rectangle(0, 0, viewportWidth, viewportHeight),
                    Color.White);
                spriteBatch.End();
            }
            catch(Exception exception)
            {
                // A lighting failure must not kill the rest of the frame
                // (same policy as SpriteRenderSystem's effect batches).
                Log.Error($"[LightingSystem] Lightmap composite failed: {exception.Message}");
            }
            finally
            {
                // Never leave an RT bound: SetRenderTarget(null) also resets the
                // viewport to the full back buffer, so restore the host's saved
                // letterboxed game viewport/scissor explicitly (see the save
                // above). Re-open the host's batch without any lighting state so
                // remaining systems, the host's overlays and the host's
                // finally-End() keep working (SpriteRenderSystem re-open pattern).
                if(rtBound && !device.IsDisposed)
                {
                    device.SetRenderTarget(null);
                }

                if(!device.IsDisposed)
                {
                    device.Viewport = savedViewport;
                    device.ScissorRectangle = savedScissor;
                }

                batchState.Begin(spriteBatch);
            }
        }

        private void Accumulate(GraphicsDevice device, SpriteBatch spriteBatch, SpriteBatchState batchState, HashSet<GameObject> gameObjects, Effect? lightingEffect)
        {
            CollectLights(gameObjects);

            // Static/dirty check: with no enabled lights at all the lightmap
            // is (re)filled white below, so only lights force the dirty path.
            bool accumulate = _needsAccumulation;
            foreach(var (light, transform) in _lights)
            {
                // Dynamic lights always re-accumulate; static lights only when
                // their snapshot drifted (moved/edited/enabled-toggled); a
                // curve active on the light re-accumulates every frame (the
                // comment on _needsAccumulation, limit 3).
                if(!light.Static || IsSnapshotStale(light, transform) || HasActiveModulation(light))
                    accumulate = true;
            }

            // Phase 4: occluders dirty the accumulation the same way lights do
            // (a moved or edited occluder changes every shadow it casts), and
            // so does a light or occluder appearing/disappearing — the per-
            // component snapshots can only detect changes on components still
            // in the scene.
            foreach(var (occluder, transform) in _occluders)
            {
                if(IsOccluderSnapshotStale(occluder, transform))
                    accumulate = true;
            }
            if(_lights.Count != _lastLightCount || _occluders.Count != _lastOccluderCount)
                accumulate = true;

            // Camera-change check: the lightmap is baked in screen space, so
            // a scrolled/zoomed camera invalidates it even when every light
            // and occluder snapshot is unchanged (see _accumulatedView).
            // Exact matrix compare is safe here: the same camera state
            // rebuilds bit-identical matrices, so an idle camera keeps the
            // reuse fast path and only actual pan/zoom re-accumulates.
            var view = batchState.TransformMatrix ?? Matrix.Identity;
            if(!_hasAccumulatedView || view != _accumulatedView)
                accumulate = true;

            if(_lights.Count > 0 && !accumulate)
                return; // Reuse the previously accumulated lightmap.
            _needsAccumulation = false;
            _accumulationVersion++;
            _accumulatedView = view;
            _hasAccumulatedView = true;
            _lastLightCount = _lights.Count;
            _lastOccluderCount = _occluders.Count;

            // World-space occluder silhouette, rasterized by the shadow maps
            // below. Built once per accumulation, shared by every shadow light.
            BuildOccluderEdges();

            // Unlit base is black; the ambient/directional fills then raise a
            // clamped additive floor (the 8-bit surface saturates at white, so
            // overlapping fills clamp instead of blowing out).
            spriteBatch.GraphicsDevice.Clear(_lights.Count > 0 ? Color.Black : Color.White);
            if(_lights.Count == 0)
                return;

            // Ambient + directional base: Tier 1 directional ≈ ambient fill
            // (uniform tinted fill). With the lighting .fx loaded, ADDITIVE
            // directional lights take the true N·L path below instead; the
            // uniform fill remains for ambient and for multiplicative
            // directional lights (Tier 1 fallback, no N·L there).
            var fillState = new SpriteBatchState
            {
                BlendState = AdditiveBlend,
                SamplerState = batchState.SamplerState,
                TransformMatrix = null
            };
            fillState.Begin(spriteBatch);
            var fillTexture = GetWhitePixel(device);
            foreach(var (light, _) in _lights)
            {
                bool tier2Directional = light is DirectionalLight2D
                    && lightingEffect != null
                    && light.BlendMode == LightBlendMode.Additive;
                if(light is AmbientLight2D || (light is DirectionalLight2D && !tier2Directional))
                {
                    // Fills have no radius to modulate, so only the intensity
                    // factor applies (Radius mode yields 1 for intensity).
                    var (intensityFactor, _) = ModulationFactors(light);
                    spriteBatch.Draw(
                        fillTexture,
                        new Rectangle(0, 0, _lightmapWidth, _lightmapHeight),
                        ToLightColor(light.Color, light.Intensity * intensityFactor));
                }
            }
            spriteBatch.End();

            // Tier 2 (lighting .fx): additive point/spot lights get true N·L
            // + falloff, additive directional lights get N·L from their light
            // direction. Drawn BEFORE the multiplicative gradient lights so a
            // multiplicative region also darkens the Tier 2 contributions
            // (same "additives first, then multiplicative" order as Phase 1).
            // One pass over _lights decides the Tier 2 gate AND fills the
            // gradient-light list below (no per-frame FindAll allocations).
            bool needsTier2 = false;
            foreach(var (light, _) in _lights)
            {
                if(light is PointLight2D or SpotLight2D or DirectionalLight2D
                    && light.BlendMode == LightBlendMode.Additive)
                {
                    needsTier2 = true;
                    break;
                }
            }
            if(lightingEffect != null && needsTier2)
            {
                DrawLightFx(device, spriteBatch, batchState, lightingEffect);
            }

            // Point/spot gradients are drawn in world space with the host's
            // camera view scaled to the lightmap target: world → screen
            // (batchState.TransformMatrix) → lightmap resolution
            // (_lightmapScale, row-vector order), which aligns them with the
            // sprite pass exactly like the Phase 0 screen-space composite
            // aligns with the viewport.
            // With the lighting .fx loaded, ADDITIVE point/spot lights were
            // handled by the N·L pass above; only multiplicative lights (and
            // everything, when the .fx is absent) keep the gradient path.
            // Shadow casters draw the CPU footprint here, except additive
            // casters when the .fx supports in-shader shadow sampling — they
            // stay in the N·L pass (DrawLightFx). DrawGradientLights iterates
            // THIS list, not _lights, so an .fx-handled additive light is
            // never also drawn as a plain gradient.
            bool shaderShadows = lightingEffect != null && EffectHasShadowUniforms(lightingEffect);
            _gradientLights.Clear();
            foreach(var (light, transform) in _lights)
            {
                // Texture lights always stay on the gradient path — the N·L
                // pass has no texture-mask branch, so they are never handed
                // to the .fx even when it is loaded.
                bool textureLight = light is TextureLight2D;
                if(!textureLight && light is not (PointLight2D or SpotLight2D))
                    continue;
                if(light.Radius <= 0f)
                    continue;
                // Without the .fx every point/spot light keeps the gradient
                // path; with it, only multiplicative lights and (when the
                // effect lacks the shadow uniforms) additive shadow casters.
                if(!textureLight && lightingEffect != null
                    && light.BlendMode != LightBlendMode.Multiplicative
                    && !(light.CastShadows && !shaderShadows))
                {
                    continue;
                }
                _gradientLights.Add((light, transform));
            }
            if(_gradientLights.Count > 0)
            {
                var lightmapScaleMatrix = Matrix.CreateScale(_lightmapScale, _lightmapScale, 1f);
                var lightTransform = (batchState.TransformMatrix ?? Matrix.Identity) * lightmapScaleMatrix;

                // Additive contributions first, then multiplicative regions —
                // a multiplicative light multiplies whatever the lightmap
                // holds so far (base + additive lights).
                DrawGradientLights(device, spriteBatch, batchState, lightTransform, LightBlendMode.Additive);
                DrawGradientLights(device, spriteBatch, batchState, lightTransform, LightBlendMode.Multiplicative);
            }
        }

        // The light's visual anchor: the CENTER of the transform's rendered box
        // (RenderTopLeft + half size·scale) — the same point the sprite pass
        // (SpriteRenderSystem.DrawSprite draws with origin = OriginVector) and
        // the editor gizmo treat as the entity's middle. The gradient / N·L /
        // shadow passes used to center on raw WorldPosition, which for
        // TopLeft-origin entities put the light's center at the box's
        // top-left corner: the visible light started offset from the object by
        // half its sprite and its reach no longer lined up with the gizmo.
        // Center-origin entities are unaffected (anchor == WorldPosition).
        private static Vector2 LightAnchor(TransformComponent transform)
            => transform.WorldPosition - transform.OriginVector
               + new Vector2(transform.SizeX, transform.SizeY) * transform.Scale * 0.5f;

        // Whether the loaded lighting.fx declares the in-shader shadow uniforms
        // (Phase 5 hook). Hand-edited/older template copies without them keep
        // the CPU footprint path for shadow casters.
        private static bool EffectHasShadowUniforms(Effect effect)
            => effect.Parameters["ShadowMapEnabled"] != null
                && effect.Parameters["ShadowMapTexture"] != null;

        private void DrawGradientLights(GraphicsDevice device, SpriteBatch spriteBatch, SpriteBatchState batchState, Matrix transform, LightBlendMode mode)
        {
            var state = new SpriteBatchState
            {
                // Additive lights sum (One/One); multiplicative lights use the
                // same Zero/SourceColor multiply as the composite.
                BlendState = mode == LightBlendMode.Additive ? AdditiveBlend : MultiplyBlend,
                SamplerState = batchState.SamplerState,
                TransformMatrix = transform
            };
            state.Begin(spriteBatch);

            foreach(var (light, lightTransform) in _gradientLights)
            {
                if(light.BlendMode != mode)
                    continue;

                var (intensityFactor, radiusFactor) = ModulationFactors(light);
                var tint = ToLightColor(light.Color, light.Intensity * intensityFactor);
                switch(light)
                {
                    case PointLight2D point:
                    {
                        float radius = MathF.Max(point.Radius * radiusFactor, 0f);
                        if(radius <= 0f)
                            continue;

                        // Phase 4: shadow casters draw the CPU-generated
                        // footprint (falloff × shadow × tint baked in, drawn
                        // white) instead of the plain gradient.
                        Texture2D? shadowTexture = null;
                        if(point.CastShadows)
                            shadowTexture = EnsureShadowFootprint(device, point, lightTransform, batchState, tint, radius);

                        var texture = shadowTexture ?? GetRadialGradient(device, point.FalloffPower);
                        // Gradient reaches zero exactly at the texture edge, so
                        // drawing it across twice the radius makes the edge of
                        // the lit disc sit at Radius (curve-modulated: the
                        // sample scales the falloff extent, never below zero).
                        float scale = radius * 2f / texture.Width;
                        spriteBatch.Draw(
                            texture,
                            LightAnchor(lightTransform),
                            null,
                            shadowTexture != null ? Color.White : tint,
                            0f,
                            new Vector2(texture.Width * 0.5f, texture.Height * 0.5f),
                            scale,
                            SpriteEffects.None,
                            0f);
                        break;
                    }
                    case SpotLight2D spot:
                    {
                        float radius = MathF.Max(spot.Radius * radiusFactor, 0f);
                        if(radius <= 0f)
                            continue;

                        Texture2D? shadowTexture = null;
                        if(spot.CastShadows)
                            shadowTexture = EnsureShadowFootprint(device, spot, lightTransform, batchState, tint, radius);

                        var texture = shadowTexture ?? GetConeGradient(device, spot.ConeAngle, spot.ConeFalloff, spot.FalloffPower);
                        float scale = radius * 2f / texture.Width;
                        // The cone texture's axis points +X (angle 0) and is
                        // generated in the same Y-down space SpriteBatch and
                        // TransformComponent.Rotation use, so the plain
                        // rotation value keeps the cone aligned with the
                        // entity's other rotated draws. The footprint texture
                        // holds the same cone shape (plus the shadow), so the
                        // same rotation aims both.
                        spriteBatch.Draw(
                            texture,
                            LightAnchor(lightTransform),
                            null,
                            shadowTexture != null ? Color.White : tint,
                            lightTransform.Rotation,
                            new Vector2(texture.Width * 0.5f, texture.Height * 0.5f),
                            scale,
                            SpriteEffects.None,
                            0f);
                        break;
                    }
                    case TextureLight2D textureLight:
                    {
                        float radius = MathF.Max(textureLight.Radius * radiusFactor, 0f);
                        if(radius <= 0f)
                            continue;

                        // Missing/broken mask path: the light is skipped
                        // silently until the asset loads (LoadTexture logs
                        // the failure once per attempt).
                        var texture = textureLight.Texture;
                        if(texture == null || texture.IsDisposed)
                            continue;

                        // The mask reaches its edge at the same twice-radius
                        // extent as the generated gradients; the asset texture
                        // is drawn directly and is never added to
                        // _gradientCache (it is owned by the content pipeline,
                        // not generated here).
                        float scale = radius * 2f / texture.Width;
                        spriteBatch.Draw(
                            texture,
                            LightAnchor(lightTransform),
                            null,
                            tint,
                            lightTransform.Rotation,
                            new Vector2(texture.Width * 0.5f, texture.Height * 0.5f),
                            scale,
                            SpriteEffects.None,
                            0f);
                        break;
                    }
                }
            }

            spriteBatch.End();
        }

        // ---------------- Tier 2: normals pass + N·L light pass ----------------

        /// <summary>
        /// Draws every sprite carrying a normal map into the screen-space
        /// normals target with the lighting .fx's NormalMapping technique,
        /// using the same camera transform as the sprite pass (view * 0.5
        /// scale, like the gradient lights). Sprites WITHOUT a normal map do
        /// not draw here — their texels keep the flat normal cleared below.
        /// KNOWN ORDERING: effect sprites (ShaderComponent) render after
        /// non-effect sprites inside SpriteRenderSystem, and this whole
        /// lighting pass runs after BOTH groups, so the normals target and
        /// the composite cover effect sprites too (see the ordering comment
        /// at SpriteRenderSystem.DrawSprites). The normals RT is redrawn every
        /// frame while the lighting .fx is loaded; only the lightmap
        /// accumulation is dirty-gated, and a stale normal-sprite snapshot
        /// marks it dirty (the baked N·L term sampled the previous normals).
        /// </summary>
        private void RenderNormals(GraphicsDevice device, SpriteBatch spriteBatch, SpriteBatchState batchState, Effect effect)
        {
            var technique = effect.Techniques[NormalMappingTechnique];
            if(technique == null)
            {
                // A hand-edited lighting.fx without the normals technique
                // degrades the whole Tier 2 path (the accumulation samples the
                // cleared flat normals).
                if(!_warnedMissingNormalTechnique)
                {
                    _warnedMissingNormalTechnique = true;
                    Log.Error($"[LightingSystem] lighting.fx is missing the '{NormalMappingTechnique}' technique; normal maps are ignored.");
                }
                device.Clear(FlatNormalColor);
                return;
            }
            _warnedMissingNormalTechnique = false;

            device.Clear(FlatNormalColor);

            var sprites = CollectNormalMappedSprites(out bool normalSetChanged);
            if(normalSetChanged)
                _needsAccumulation = true;

            if(sprites.Count == 0)
                return;

            if(IsNormalContentStale(sprites))
                _needsAccumulation = true;

            // Same transform as the sprite pass scaled to the lightmap target
            // (world → screen → lightmap resolution, row-vector order) so the
            // normals align with the sprite pass exactly like the gradient
            // lights.
            var lightmapScaleMatrix = Matrix.CreateScale(_lightmapScale, _lightmapScale, 1f);
            var transform = (batchState.TransformMatrix ?? Matrix.Identity) * lightmapScaleMatrix;

            // Per-effect sub-batching pattern (SpriteRenderSystem effect
            // groups): sprites are grouped by flip state — the flip flag rides
            // in the vertex tint and the technique sign-corrects the unpacked
            // normal per texel, so each group needs its own batch. Groups are
            // reused across frames (keyed by the ≤4 flip-state combinations;
            // emptied first, and empty groups are skipped at draw time).
            foreach(var group in _flipGroups.Values)
                group.Clear();
            foreach(var (sprite, spriteTransform) in sprites)
            {
                var key = sprite.Effects & SpriteEffects.FlipHorizontally | sprite.Effects & SpriteEffects.FlipVertically;
                if(!_flipGroups.TryGetValue(key, out var group))
                {
                    group = new List<(SpriteComponent, TransformComponent)>();
                    _flipGroups[key] = group;
                }
                group.Add((sprite, spriteTransform));
            }

            var state = new SpriteBatchState
            {
                // Non-premultiplied source: normal maps import WITHOUT alpha
                // premultiplication (decision 13), so transparent texels lerp
                // back toward the cleared flat normal instead of darkening.
                BlendState = BlendState.NonPremultiplied,
                SamplerState = batchState.SamplerState,
                TransformMatrix = transform
            };

            effect.CurrentTechnique = technique;
            try
            {
                foreach(var group in _flipGroups.Values)
                {
                    if(group.Count == 0)
                        continue;
                    state.Begin(spriteBatch, effect);
                    try
                    {
                        foreach(var (sprite, spriteTransform) in group)
                        {
                            var normalMap = sprite.NormalMap;
                            if(normalMap == null || normalMap.IsDisposed)
                                continue;

                            // Flip flags in the tint: R=0 flips X, G=0 flips Y
                            // (255 keeps the sign). The technique never
                            // multiplies the tint into the sampled normal.
                            bool flipX = (sprite.Effects & SpriteEffects.FlipHorizontally) != 0;
                            bool flipY = (sprite.Effects & SpriteEffects.FlipVertically) != 0;
                            var flagTint = new Color(flipX ? (byte)0 : (byte)255, flipY ? (byte)0 : (byte)255, (byte)255, (byte)255);

                            spriteBatch.Draw(
                                normalMap,
                                spriteTransform.WorldPosition,
                                null, // sheet-sliced sprites draw the full normal map (v1 limitation)
                                flagTint,
                                // Same sprite-rotation offset rule as
                                // SpriteRenderSystem.DrawSprite: the normal map
                                // must follow the rotated sprite or the N·L
                                // lighting no longer aligns with the pixels.
                                spriteTransform.Rotation + sprite.Rotation,
                                spriteTransform.GetOriginInSourcePixels(new Vector2(normalMap.Width, normalMap.Height)),
                                NormalMapScale(sprite, spriteTransform, normalMap),
                                sprite.Effects,
                                0f);
                        }
                    }
                    finally
                    {
                        spriteBatch.End();
                    }
                }
            }
            finally
            {
                // Restore the accumulation technique for the light pass.
                effect.CurrentTechnique = effect.Techniques[LightAccumulationTechnique] ?? effect.CurrentTechnique;
            }
        }

        /// <summary>
        /// Same destination math as SpriteRenderSystem.DrawSprite, but against
        /// the normal map's own dimensions so the normal map covers the exact
        /// box the sprite draws into (equal-sized maps map 1:1).
        /// </summary>
        private static Vector2 NormalMapScale(SpriteComponent sprite, TransformComponent transform, Texture2D normalMap)
        {
            float rawWidth = Math.Max(1, normalMap.Width);
            float rawHeight = Math.Max(1, normalMap.Height);
            return new Vector2(transform.SizeX / rawWidth, transform.SizeY / rawHeight) * transform.Scale;
        }

        private List<(SpriteComponent sprite, TransformComponent transform)> CollectNormalMappedSprites(out bool setChanged)
        {
            setChanged = false;
            var result = _normalSprites;
            result.Clear();

            var spriteSystem = ContextScene?.Systems?.spriteRenderSystem;
            if(spriteSystem == null)
            {
                if(_normalSpriteCount != 0)
                {
                    _normalSpriteCount = 0;
                    setChanged = true;
                }
                return result;
            }

            foreach(var sprite in spriteSystem.HookedSprites)
            {
                // World-only (locked decision 10): UI sprites never light.
                // Both the sprite texture and the normal map must be loaded;
                // the animation system's OverrideTexture is not normal-mapped.
                if(sprite.NormalMap == null || sprite.Texture == null || sprite.isUI || sprite.gameObject == null)
                    continue;

                var transform = sprite.gameObject.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                result.Add((sprite, transform));
            }

            if(result.Count != _normalSpriteCount)
            {
                // A sprite joined or left the normal-mapped set: the normals
                // content changes even if every surviving snapshot is fresh.
                _normalSpriteCount = result.Count;
                setChanged = true;
            }

            return result;
        }

        private bool IsNormalContentStale(List<(SpriteComponent sprite, TransformComponent transform)> sprites)
        {
            bool stale = false;
            foreach(var (sprite, transform) in sprites)
            {
                var key = (GameComponent)sprite;
                if(!_normalSnapshots.TryGetValue(key, out var snapshot))
                {
                    stale = true; // First sight: one accumulation with it.
                    StoreNormalSnapshot(key, sprite, transform);
                    continue;
                }

                var drifted =
                    snapshot.Position != transform.WorldPosition ||
                    snapshot.Rotation != transform.Rotation ||
                    snapshot.Scale != transform.Scale ||
                    snapshot.Size != new Vector2(transform.SizeX, transform.SizeY) ||
                    snapshot.Origin != transform.OriginVector ||
                    snapshot.Effects != sprite.Effects ||
                    snapshot.NormalMap != sprite.NormalMap;

                if(drifted)
                {
                    stale = true;
                    StoreNormalSnapshot(key, sprite, transform);
                }
            }

            return stale;
        }

        private void StoreNormalSnapshot(GameComponent key, SpriteComponent sprite, TransformComponent transform)
        {
            _normalSnapshots.Remove(key);
            _normalSnapshots.Add(key, new NormalSnapshot
            {
                Position = transform.WorldPosition,
                Rotation = transform.Rotation,
                Scale = transform.Scale,
                Size = new Vector2(transform.SizeX, transform.SizeY),
                Origin = transform.OriginVector,
                Effects = sprite.Effects,
                NormalMap = sprite.NormalMap
            });
        }

        /// <summary>
        /// Tier 2 light pass: one lighting.fx LightAccumulation batch per
        /// additive point/spot/directional light, drawn over the light's
        /// bounding box in lightmap space. Per-light sub-batches are required:
        /// SpriteBatch defers draws, so uniforms changed between draws in ONE
        /// batch would apply to the whole flush (same reason effect groups
        /// split batches in SpriteRenderSystem).
        /// </summary>
        private void DrawLightFx(GraphicsDevice device, SpriteBatch spriteBatch, SpriteBatchState batchState, Effect effect)
        {
            var technique = effect.Techniques[LightAccumulationTechnique];
            if(technique == null)
            {
                if(!_warnedMissingLightTechnique)
                {
                    _warnedMissingLightTechnique = true;
                    Log.Error($"[LightingSystem] lighting.fx is missing the '{LightAccumulationTechnique}' technique; falling back to Tier 1 gradients.");
                }
                return;
            }
            _warnedMissingLightTechnique = false;

            // In-shader shadow support is a property of the loaded effect
            // (declared uniforms), checked once per pass.
            _effectSupportsShaderShadows = EffectHasShadowUniforms(effect);

            var view = batchState.TransformMatrix ?? Matrix.Identity;
            // Camera zoom: screen px per world unit (row-vector basis length).
            float viewScale = MathF.Sqrt(view.M11 * view.M11 + view.M21 * view.M21);
            if(viewScale <= 0f)
                viewScale = 1f;
            // All pass geometry lives in lightmap pixels: the RT is viewport/2
            // by default (full-res via the manifest setting), so screen px →
            // lightmap px is one _lightmapScale factor.
            float lmScale = viewScale * _lightmapScale;
            var lightMapSize = new Vector2(_lightmapWidth, _lightmapHeight);

            // Normal unpack convention (locked decision 13, RGB-direct): +1
            // matches the JuiceFX sampleNormalMap "RGB-DirectX" default (green
            // down-positive); authors of OpenGL-style maps set -1.
            SetUniform(effect, "NormalYDirection", 1f);
            SetUniform(effect, "LightMapSize", lightMapSize);

            var state = new SpriteBatchState
            {
                BlendState = AdditiveBlend,
                SamplerState = batchState.SamplerState,
                TransformMatrix = null // lightmap space (the target's own px space)
            };

            effect.CurrentTechnique = technique;
            foreach(var (light, lightTransform) in _lights)
            {
                if(light.BlendMode != LightBlendMode.Additive)
                    continue; // Multiplicative lights stay on the Tier 1 gradient/fill path.

                // Phase 4: shadow casters used to skip the N·L pass entirely —
                // their contribution was CPU-rasterized with the shadow baked
                // in and drawn by DrawGradientLights instead. Phase 5: when
                // the loaded .fx declares the shadow uniforms, the 1D map is
                // bound and the light keeps per-pixel N·L shading; effects
                // without the uniforms (hand-edited or pre-Phase-5 template
                // copies) keep the CPU footprint bypass.
                bool inShaderShadows = light.CastShadows
                    && light is PointLight2D or SpotLight2D
                    && _effectSupportsShaderShadows;
                if(light.CastShadows && light is PointLight2D or SpotLight2D && !inShaderShadows)
                    continue;

                var (intensityFactor, radiusFactor) = ModulationFactors(light);
                float radius = 0f;
                if(light is PointLight2D or SpotLight2D)
                    radius = MathF.Max(light.Radius * radiusFactor, 0f) * lmScale;
                if(light is not DirectionalLight2D && radius <= 0f)
                    continue;

                float rotation = lightTransform.Rotation;
                // Light direction into SCREEN space: the world-space axis is
                // rotated by the camera view (row-vector normal transform) so
                // cones and directional lights stay aligned when the camera
                // rotates — the same correction the view matrix applies to the
                // gradient draws.
                var worldDirection = new Vector2(MathF.Cos(rotation), MathF.Sin(rotation));
                var direction = new Vector2(
                    worldDirection.X * view.M11 + worldDirection.Y * view.M21,
                    worldDirection.X * view.M12 + worldDirection.Y * view.M22);
                float directionLength = direction.Length();
                direction = directionLength > 1e-6f ? direction / directionLength : new Vector2(1f, 0f);
                var screenCenter = Vector2.Transform(LightAnchor(lightTransform), view) * _lightmapScale;

                SetUniform(effect, "LightColor", ToLightColor(light.Color, light.Intensity * intensityFactor));
                SetUniform(effect, "LightCenter", screenCenter);
                SetUniform(effect, "LightDirection", direction);
                SetUniform(effect, "FalloffPower", light.FalloffPower);
                SetUniform(effect, "LightRadius", radius);
                SetUniform(effect, "LightHeight", light is DirectionalLight2D ? 1f : radius);
                SetUniform(effect, "LightType", light switch
                {
                    PointLight2D => 0f,
                    SpotLight2D => 1f,
                    _ => 2f
                });
                if(light is SpotLight2D spot)
                {
                    // Half-angle in radians, clamped like the CPU cone gradient.
                    SetUniform(effect, "ConeAngleRadians", MathHelper.Clamp(spot.ConeAngle * 0.5f, 0.5f, 180f) * MathF.PI / 180f);
                    SetUniform(effect, "ConeFalloff", spot.ConeFalloff);
                }

                // Phase 5 in-shader shadow hook: the 1D radial map is indexed
                // by light-LOCAL angle (cone axis at 0 for spots, world angle
                // for points — the CPU footprint uses the same convention).
                // Screen-space local = frag angle minus the offset the engine
                // passes here: the light's own screen axis for spots (the map
                // was built light-local) and the camera rotation for points
                // (the map holds world angles; view.M12/M11 is the camera's
                // Y-down screen rotation, the same convention BuildShadowMap
                // and the footprint draws use). Non-casters bind the white
                // pixel so the sampler unit is never left unbound.
                if(_effectSupportsShaderShadows)
                {
                    var shadowState = inShaderShadows
                        ? PrepareShadowMap(device, light, lightTransform, MathF.Max(light.Radius * radiusFactor, 0f))
                        : null;
                    if(shadowState != null)
                    {
                        float angleOffset = light is SpotLight2D
                            ? MathF.Atan2(direction.Y, direction.X)
                            : MathF.Atan2(view.M12, view.M11);
                        SetUniform(effect, "ShadowMapEnabled", 1f);
                        SetUniform(effect, "ShadowMapTexture", shadowState.MapTexture);
                        SetUniform(effect, "ShadowAngleOffset", angleOffset);
                    }
                    else
                    {
                        SetUniform(effect, "ShadowMapEnabled", 0f);
                        SetUniform(effect, "ShadowMapTexture", GetWhitePixel(device));
                    }
                }

                // Bounding box of the light's reach (the falloff is exactly
                // zero at the radius, so clipping the quad there is lossless);
                // directional lights cover the whole lightmap.
                Rectangle quad;
                if(light is DirectionalLight2D)
                {
                    quad = new Rectangle(0, 0, _lightmapWidth, _lightmapHeight);
                    SetUniform(effect, "QuadOrigin", Vector2.Zero);
                    SetUniform(effect, "QuadScale", Vector2.One);
                }
                else
                {
                    int x0 = (int)MathHelper.Clamp(MathF.Floor(screenCenter.X - radius), 0f, _lightmapWidth);
                    int y0 = (int)MathHelper.Clamp(MathF.Floor(screenCenter.Y - radius), 0f, _lightmapHeight);
                    int x1 = (int)MathHelper.Clamp(MathF.Ceiling(screenCenter.X + radius), 0f, _lightmapWidth);
                    int y1 = (int)MathHelper.Clamp(MathF.Ceiling(screenCenter.Y + radius), 0f, _lightmapHeight);
                    if(x1 <= x0 || y1 <= y0)
                        continue; // Light's reach is fully outside the viewport.

                    quad = new Rectangle(x0, y0, x1 - x0, y1 - y0);
                    SetUniform(effect, "QuadOrigin", new Vector2(x0, y0) / lightMapSize);
                    SetUniform(effect, "QuadScale", new Vector2(quad.Width, quad.Height) / lightMapSize);
                }

                state.Begin(spriteBatch, effect);
                try
                {
                    // Geometry source only: the white pixel spans the quad so
                    // TEXCOORD0 covers it 0..1; the technique ignores the tint.
                    spriteBatch.Draw(GetWhitePixel(device), quad, Color.White);
                }
                finally
                {
                    spriteBatch.End();
                }
            }
        }

        private static void SetUniform(Effect effect, string name, object value)
        {
            var parameter = effect.Parameters[name];
            if(parameter == null)
                return; // Hand-edited lighting.fx without this uniform: the technique's default applies.

            try
            {
                switch(value)
                {
                    case float scalar:
                        parameter.SetValue(scalar);
                        break;
                    case Vector2 vector:
                        parameter.SetValue(vector);
                        break;
                    case Color color:
                        parameter.SetValue(color.ToVector3());
                        break;
                    case Texture2D texture:
                        parameter.SetValue(texture);
                        break;
                }
            }
            catch(Exception exception)
            {
                Log.Error($"[LightingSystem] Uniform '{name}' could not be set: {exception.Message}");
            }
        }

        /// <summary>
        /// Loads the lighting .fx from the project's built content, mirroring
        /// ShaderComponent.LoadEffect: ContentManager load by asset key, a
        /// one-shot sibling ContentManager on hot reload (the game's
        /// long-lived manager caches per key and would re-serve the stale
        /// compiled asset after a rebuild). Missing/broken asset → null →
        /// Tier 1 gradient lighting, no exception propagation. The built .xnb
        /// timestamp is polled so shader.reloadEffects' content rebuild (which
        /// only requeues ShaderComponents) is picked up here too.
        /// </summary>
        private Effect? EnsureLightingEffect(GraphicsDevice device)
        {
            var content = _lightingContent;
            if(content == null)
                return null;

            // Stamp polling does filesystem I/O (File.Exists + stat) every
            // call; the per-frame render path throttles it to a short interval
            // and repeats the previous verdict without I/O (hot reload still
            // lands within ~200ms, without two syscalls per frame). This also
            // covers the common Tier 1 project where the lighting.fx asset is
            // absent. A content-root change resets the cached state so the
            // first frame after wiring always polls.
            long now = Environment.TickCount64;
            if(now - _lastEffectStampPoll < EffectStampPollIntervalMs)
                return _lightingEffect;
            _lastEffectStampPoll = now;

            string xnbPath = AssetManager.GetAbsolutePhysicalPath(LightingEffectKey, AssetType.Effect, ContextScene?.Context);
            if(string.IsNullOrEmpty(xnbPath) || !File.Exists(xnbPath))
            {
                // Asset absent (never created, or content not built yet).
                if(_lightingEffect != null)
                {
                    _lightingEffect.Dispose();
                    _lightingEffect = null;
                }
                _lightingEffectStampValid = false;
                return null;
            }

            DateTime stamp;
            try
            {
                stamp = File.GetLastWriteTimeUtc(xnbPath);
            }
            catch(Exception exception)
            {
                Log.Error($"[LightingSystem] Could not stat '{xnbPath}': {exception.Message}");
                return _lightingEffect;
            }

            // Fresh compiled asset → hot reload; a failed load retries only
            // when the asset changes again (no per-frame exception spam).
            if(_lightingEffectStampValid && stamp == _lightingEffectStamp && _lightingEffect != null)
                return _lightingEffect;
            if(_lightingEffectStampValid && stamp == _lightingEffectStamp && _lightingEffectFailed)
                return null;

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(LightingEffectKey, AssetType.Effect);
                var fresh = new ContentManager(content.ServiceProvider, content.RootDirectory);
                var effect = fresh.Load<Effect>(relativePath);
                effect.CurrentTechnique = effect.Techniques[LightAccumulationTechnique] ?? effect.CurrentTechnique;

                _lightingEffect?.Dispose();
                _lightingEffect = effect;
                _lightingEffectStamp = stamp;
                _lightingEffectStampValid = true;
                _lightingEffectFailed = false;
            }
            catch(Exception exception)
            {
                Log.Error($"[LightingSystem] Failed to load lighting effect '{LightingEffectKey}': {exception.Message}");
                _lightingEffect = null;
                _lightingEffectStamp = stamp;
                _lightingEffectStampValid = true;
                _lightingEffectFailed = true;
            }

            return _lightingEffect;
        }

        private void CollectLights(HashSet<GameObject> gameObjects)
        {
            _lights.Clear();
            foreach(var entity in gameObjects)
            {
                var transform = entity.GetComponent<TransformComponent>();
                if(transform == null)
                    continue; // The query guarantees one; stay defensive.

                AddLight<PointLight2D>(entity, transform);
                AddLight<SpotLight2D>(entity, transform);
                AddLight<TextureLight2D>(entity, transform);
                AddLight<DirectionalLight2D>(entity, transform);
                AddLight<AmbientLight2D>(entity, transform);
                AddOccluder(entity, transform);
            }
        }

        private void AddLight<T>(GameObject entity, TransformComponent transform) where T : GameComponent, ILight2D
        {
            // One component per type per entity (Components is type-keyed), but
            // an entity can carry several light types at once; each matched
            // component contributes individually.
            if(entity.GetComponent<T>() is { } light && light.isEnabled && light.gameObject != null)
                _lights.Add((light, transform));
        }

        // Occluders collect separately from lights: an occluder entity needs
        // no light component (and an entity may carry both), so the shadow
        // pass never mixes the two lists.
        private void AddOccluder(GameObject entity, TransformComponent transform)
        {
            if(entity.GetComponent<LightOccluder2D>() is { } occluder && occluder.isEnabled && occluder.gameObject != null)
                _occluders.Add((occluder, transform));
        }

        // ---------------- Phase 4: occluder snapshots + edge building ----------------

        private bool IsOccluderSnapshotStale(LightOccluder2D occluder, TransformComponent transform)
        {
            if(!_occluderSnapshots.TryGetValue(occluder, out var snapshot))
            {
                UpdateOccluderSnapshot(occluder, transform);
                return true; // First sight of this occluder: accumulate once.
            }

            var stale =
                snapshot.Position != transform.WorldPosition ||
                snapshot.Rotation != transform.Rotation ||
                snapshot.Scale != transform.Scale ||
                snapshot.Shape != occluder.Shape ||
                snapshot.BoxSize != occluder.BoxSize ||
                snapshot.ShadowStrength != occluder.ShadowStrength ||
                snapshot.Enabled != occluder.isEnabled ||
                !VerticesEqual(snapshot.Vertices, occluder.Vertices);

            if(stale)
                UpdateOccluderSnapshot(occluder, transform);
            return stale;
        }

        private static bool VerticesEqual(List<Vector2> left, List<Vector2>? right)
        {
            right ??= new List<Vector2>();
            if(left.Count != right.Count)
                return false;
            for(int i = 0; i < left.Count; i++)
            {
                if(left[i] != right[i])
                    return false;
            }
            return true;
        }

        private void UpdateOccluderSnapshot(LightOccluder2D occluder, TransformComponent transform)
        {
            _occluderSnapshots.Remove(occluder);
            _occluderSnapshots.Add(occluder, new OccluderSnapshot
            {
                Position = transform.WorldPosition,
                Rotation = transform.Rotation,
                Scale = transform.Scale,
                Shape = occluder.Shape,
                BoxSize = occluder.BoxSize,
                Vertices = new List<Vector2>(occluder.Vertices ?? new List<Vector2>()),
                ShadowStrength = occluder.ShadowStrength,
                Enabled = occluder.isEnabled
            });
        }

        /// <summary>
        /// World-space occluder silhouette as segments: local vertices scaled
        /// by the transform, rotated by it and offset by its position — the
        /// same Y-down rotation convention the cone gradients and the
        /// SpriteBatch draws use. Disabled/zero-strength occluders contribute
        /// nothing (0 strength means "invisible to lights"). Polygon loops
        /// close back to the first vertex; a 2-vertex polygon is one segment.
        /// </summary>
        private void BuildOccluderEdges()
        {
            _occluderEdges.Clear();
            foreach(var (occluder, transform) in _occluders)
            {
                float strength = MathHelper.Clamp(occluder.ShadowStrength, 0f, 1f);
                if(strength <= 0f)
                    continue;

                List<Vector2>? localVertices = occluder.Shape switch
                {
                    OccluderShapeMode.Box => BoxVertices(occluder.BoxSize),
                    OccluderShapeMode.Polygon => occluder.Vertices,
                    _ => null
                };
                if(localVertices == null || localVertices.Count < 2)
                    continue;

                float rotation = transform.Rotation;
                float cos = MathF.Cos(rotation);
                float sin = MathF.Sin(rotation);
                var scale = transform.Scale;
                var position = transform.WorldPosition;

                Vector2 WorldVertex(Vector2 local)
                {
                    float x = local.X * scale.X;
                    float y = local.Y * scale.Y;
                    return new Vector2(
                        position.X + x * cos - y * sin,
                        position.Y + x * sin + y * cos);
                }

                var previous = WorldVertex(localVertices[localVertices.Count - 1]);
                for(int i = 0; i < localVertices.Count; i++)
                {
                    var current = WorldVertex(localVertices[i]);
                    _occluderEdges.Add(new LightShadowMath.Edge(previous, current, strength));
                    previous = current;
                }
            }
        }

        private static readonly List<Vector2> BoxVertexScratch = new();

        private static List<Vector2> BoxVertices(Vector2 boxSize)
        {
            // Reused scratch (iterated immediately by BuildOccluderEdges; never
            // stored): avoids a new List per box occluder per accumulation.
            var list = BoxVertexScratch;
            list.Clear();
            var half = new Vector2(MathF.Max(boxSize.X, 0f) * 0.5f, MathF.Max(boxSize.Y, 0f) * 0.5f);
            list.Add(new Vector2(-half.X, -half.Y));
            list.Add(new Vector2(half.X, -half.Y));
            list.Add(new Vector2(half.X, half.Y));
            list.Add(new Vector2(-half.X, half.Y));
            return list;
        }

        // ---------------- Phase 4: shadow maps + footprint textures ----------------

        private LightShadowState GetShadowState(ILight2D light)
        {
            var key = (GameComponent)light;
            if(!_shadows.TryGetValue(key, out var state))
            {
                state = new LightShadowState();
                _shadows.Add(key, state);
            }

            return state;
        }

        /// <summary>
        /// Builds (or reuses) the per-light 1D shadow map for the current
        /// accumulation pass and uploads it as a <c>resolution×1</c> texture
        /// for in-shader sampling (the Phase 5 hook). Returns null when the
        /// scene has no occluder edges — a caster without occluders lights
        /// exactly like its unshadowed draw, so the whole shadow path is
        /// skipped and the caller treats the light as unshadowed.
        /// Version-gated like the footprint texture.
        /// </summary>
        private LightShadowState? PrepareShadowMap(GraphicsDevice device, ILight2D light, TransformComponent transform, float radius)
        {
            if(_occluderEdges.Count == 0)
                return null;

            var state = GetShadowState(light);
            if(state.MapTexture == null || state.MapTexture.IsDisposed
                || state.MapTexture.GraphicsDevice != device
                || state.MapVersion != _accumulationVersion)
            {
                float mapRotation = light is SpotLight2D ? transform.Rotation : 0f;
                state.Map = LightShadowMath.BuildShadowMap(
                    LightAnchor(transform),
                    mapRotation,
                    radius,
                    CollectionsMarshal.AsSpan(_occluderEdges),
                    LightShadowMath.DefaultMapResolution);

                int resolution = state.Map.Length;
                if(state.MapTexture == null || state.MapTexture.IsDisposed
                    || state.MapTexture.GraphicsDevice != device
                    || state.MapTexture.Width != resolution)
                {
                    state.MapTexture?.Dispose();
                    state.MapTexture = new Texture2D(device, resolution, 1, false, SurfaceFormat.Color);
                }

                // Visibility factor in R (1 = lit); additive blend multiplies
                // the shader's sampled value into the light contribution.
                if(_shadowMapTexels == null || _shadowMapTexels.Length != resolution)
                    _shadowMapTexels = new Color[resolution];
                for(int i = 0; i < resolution; i++)
                {
                    byte value = (byte)MathHelper.Clamp(state.Map[i] * 255f + 0.5f, 0f, 255f);
                    _shadowMapTexels[i] = new Color(value, value, value, (byte)255);
                }
                state.MapTexture.SetData(_shadowMapTexels);
                state.MapVersion = _accumulationVersion;
            }

            return state;
        }

        /// <summary>
        /// The per-light footprint texture for a shadow-casting point/spot
        /// light: the Tier 1 falloff (radial, plus the cone factor for spots)
        /// multiplied by the 1D shadow map sampled per texel, with the tint
        /// baked in. Drawn like a gradient light, so occlusion multiplies the
        /// light's contribution BEFORE it accumulates — occluded regions are
        /// never added to the lightmap and cannot darken other lights or the
        /// ambient floor (which re-lights them).
        ///
        /// Rebuilt once per accumulation pass (version-gated); within one pass
        /// the cached texture is reused across the additive/multiplicative
        /// group calls. The 1D map is built in the frame the texture is drawn
        /// in — texture-local angles, i.e. light-local for spots (cone axis at
        /// local 0, drawn rotated by the entity rotation) and unrotated for
        /// point lights (drawn at rotation 0). Texture resolution tracks the
        /// lightmap's resolution (radius · camera scale · _lightmapScale),
        /// clamped to <see cref="MaxFootprintSize"/>: larger reach upscales
        /// the same texture, trading fidelity for bounded CPU cost.
        /// </summary>
        private Texture2D? EnsureShadowFootprint(GraphicsDevice device, ILight2D light, TransformComponent transform, SpriteBatchState batchState, Color tint, float radius)
        {
            var state = GetShadowState(light);
            if(PrepareShadowMap(device, light, transform, radius) == null)
                return null; // No occluders anywhere: draw the plain gradient.

            if(state.Footprint != null && !state.Footprint.IsDisposed && state.Version == _accumulationVersion)
                return state.Footprint;

            // Camera scale: screen px per world unit (row-vector basis length,
            // same measure DrawLightFx uses); the lightmap is _lightmapScale.
            var view = batchState.TransformMatrix ?? Matrix.Identity;
            float viewScale = MathF.Sqrt(view.M11 * view.M11 + view.M21 * view.M21);
            if(viewScale <= 0f)
                viewScale = 1f;

            int size = (int)MathHelper.Clamp(
                MathF.Ceiling(radius * 2f * viewScale * _lightmapScale),
                8f,
                MaxFootprintSize);
            if(size % 2 != 0)
                size++;

            // Rasterization buffer is reused across accumulation passes (and
            // only reallocated when the footprint size changes).
            var pixels = state.FootprintPixels;
            if(pixels == null || pixels.Length != size * size)
                pixels = state.FootprintPixels = new Color[size * size];

            float step = radius * 2f / size;
            float halfAngleRadians = 0f, coneFalloff = 0f;
            bool isSpot = light is SpotLight2D;
            if(light is SpotLight2D spot)
            {
                halfAngleRadians = MathHelper.Clamp(spot.ConeAngle * 0.5f, 0.5f, 180f) * MathF.PI / 180f;
                coneFalloff = spot.ConeFalloff;
            }

            for(int y = 0; y < size; y++)
            {
                for(int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - size * 0.5f) * step;
                    float dy = (y + 0.5f - size * 0.5f) * step;
                    float value = LightShadowMath.FootprintFactor(
                        dx, dy, radius, isSpot, halfAngleRadians, coneFalloff, light.FalloffPower, state.Map);
                    pixels[y * size + x] = new Color(
                        (byte)MathHelper.Clamp(tint.R * value + 0.5f, 0f, 255f),
                        (byte)MathHelper.Clamp(tint.G * value + 0.5f, 0f, 255f),
                        (byte)MathHelper.Clamp(tint.B * value + 0.5f, 0f, 255f),
                        (byte)255);
                }
            }

            if(state.Footprint == null || state.Footprint.IsDisposed || state.FootprintSize != size || state.Footprint.GraphicsDevice != device)
            {
                state.Footprint?.Dispose();
                state.Footprint = new Texture2D(device, size, size, false, SurfaceFormat.Color);
                state.FootprintSize = size;
            }
            state.Footprint.SetData(pixels);
            state.Version = _accumulationVersion;
            return state.Footprint;
        }

        private bool IsSnapshotStale(ILight2D light, TransformComponent transform)
        {
            var key = (GameComponent)light;
            if(!_snapshots.TryGetValue(key, out var snapshot))
            {
                UpdateSnapshot(light, transform);
                return true; // First sight of this light: accumulate once.
            }

            float coneAngle = 0f, coneFalloff = 0f;
            if(light is SpotLight2D spot)
            {
                coneAngle = spot.ConeAngle;
                coneFalloff = spot.ConeFalloff;
            }
            string texturePath = light is TextureLight2D textureLight
                ? textureLight.TexturePath ?? string.Empty
                : string.Empty;

            var stale =
                snapshot.Anchor != LightAnchor(transform) ||
                snapshot.Rotation != transform.Rotation ||
                snapshot.Color != light.Color ||
                snapshot.Intensity != light.Intensity ||
                snapshot.Radius != light.Radius ||
                snapshot.FalloffPower != light.FalloffPower ||
                snapshot.ConeAngle != coneAngle ||
                snapshot.ConeFalloff != coneFalloff ||
                snapshot.TexturePath != texturePath ||
                snapshot.Static != light.Static ||
                snapshot.Enabled != ((GameComponent)light).isEnabled ||
                snapshot.BlendMode != light.BlendMode ||
                snapshot.CastShadows != light.CastShadows ||
                snapshot.ModulationCurve != (light.ModulationCurve ?? string.Empty) ||
                snapshot.ModulationMode != light.ModulationMode;

            if(stale)
                UpdateSnapshot(light, transform);
            return stale;
        }

        private void UpdateSnapshot(ILight2D light, TransformComponent transform)
        {
            float coneAngle = 0f, coneFalloff = 0f;
            if(light is SpotLight2D spot)
            {
                coneAngle = spot.ConeAngle;
                coneFalloff = spot.ConeFalloff;
            }
            string texturePath = light is TextureLight2D textureLight
                ? textureLight.TexturePath ?? string.Empty
                : string.Empty;

            _snapshots.Remove((GameComponent)light);
            _snapshots.Add((GameComponent)light, new LightSnapshot
            {
                Anchor = LightAnchor(transform),
                Rotation = transform.Rotation,
                Color = light.Color,
                Intensity = light.Intensity,
                Radius = light.Radius,
                FalloffPower = light.FalloffPower,
                ConeAngle = coneAngle,
                ConeFalloff = coneFalloff,
                Static = light.Static,
                Enabled = ((GameComponent)light).isEnabled,
                BlendMode = light.BlendMode,
                CastShadows = light.CastShadows,
                ModulationCurve = light.ModulationCurve ?? string.Empty,
                ModulationMode = light.ModulationMode,
                TexturePath = texturePath
            });
        }

        // Phase 2 curve-modulation helpers -------------------------------

        private LightModulationState GetModulationState(ILight2D light)
        {
            var key = (GameComponent)light;
            if(!_modulation.TryGetValue(key, out var state))
            {
                state = new LightModulationState();
                _modulation.Add(key, state);
            }

            return state;
        }

        private bool HasActiveModulation(ILight2D light)
        {
            // Resolves on first sight too, so a scene rendered before any
            // Update tick still marks curve-driven lights as dynamic.
            return GetModulationState(light).IsActive;
        }

        private (float IntensityFactor, float RadiusFactor) ModulationFactors(ILight2D light)
        {
            var state = GetModulationState(light);
            return LightModulationState.Factors(light.ModulationMode, state.Sample, state.IsActive);
        }

        private static Color ToLightColor(Vector3 color, float intensity)
        {
            // Channel-clamped: the 8-bit lightmap cannot hold >1 anyway, and
            // Color(byte) from unchecked floats would wrap instead of clamp.
            return new Color(
                MathHelper.Clamp(color.X * intensity, 0f, 1f),
                MathHelper.Clamp(color.Y * intensity, 0f, 1f),
                MathHelper.Clamp(color.Z * intensity, 0f, 1f));
        }

        private Texture2D GetWhitePixel(GraphicsDevice device)
        {
            if(_whitePixel != null && !_whitePixel.IsDisposed && _whitePixelDevice == device)
                return _whitePixel;

            _whitePixel?.Dispose();
            _whitePixel = new Texture2D(device, 1, 1);
            _whitePixel.SetData(new[] { Color.White });
            _whitePixelDevice = device;
            return _whitePixel;
        }

        private Texture2D GetRadialGradient(GraphicsDevice device, float falloffPower)
        {
            // Quantize the falloff key so inspector nudges don't regenerate
            // the texture for imperceptible changes.
            string key = $"radial|{MathF.Round(falloffPower, 2)}";
            if(_gradientCache.TryGetValue(key, out var cached) && !cached.IsDisposed)
                return cached;

            var texture = CreateRadialGradient(device, GradientSize, MathF.Round(falloffPower, 2));
            CacheTexture(key, texture);
            return texture;
        }

        private Texture2D GetConeGradient(GraphicsDevice device, float coneAngle, float coneFalloff, float falloffPower)
        {
            string key = $"cone|{MathF.Round(coneAngle, 1)}|{MathF.Round(coneFalloff, 2)}|{MathF.Round(falloffPower, 2)}";
            if(_gradientCache.TryGetValue(key, out var cached) && !cached.IsDisposed)
                return cached;

            var texture = CreateConeGradient(
                device,
                GradientSize,
                MathF.Round(coneAngle, 1),
                MathF.Round(coneFalloff, 2),
                MathF.Round(falloffPower, 2));
            CacheTexture(key, texture);
            return texture;
        }

        private void CacheTexture(string key, Texture2D texture)
        {
            if(_gradientCache.Count >= MaxCachedGradients)
            {
                // Wholesale eviction keeps the cap cheap; scenes animating
                // falloff values re-warm the cache over a few frames.
                foreach(var cached in _gradientCache.Values)
                    cached.Dispose();
                _gradientCache.Clear();
            }

            _gradientCache[key] = texture;
        }

        /// <summary>
        /// White radial gradient with the falloff baked into RGB
        /// (pow(saturate(1 - t), falloffPower), t = 0 center → 1 edge); the
        /// tint is applied at draw time. Alpha stays opaque — the accumulation
        /// blends ignore it.
        /// </summary>
        private static Texture2D CreateRadialGradient(GraphicsDevice device, int size, float falloffPower)
        {
            var pixels = new Color[size * size];
            float half = size * 0.5f;
            for(int y = 0; y < size; y++)
            {
                for(int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - half) / half;
                    float dy = (y + 0.5f - half) / half;
                    float t = MathF.Sqrt(dx * dx + dy * dy);
                    float falloff = MathF.Pow(Math.Max(0f, 1f - t), falloffPower);
                    byte value = (byte)(MathHelper.Clamp(falloff, 0f, 1f) * 255f);
                    pixels[y * size + x] = new Color(value, value, value, (byte)255);
                }
            }

            var texture = new Texture2D(device, size, size, false, SurfaceFormat.Color);
            texture.SetData(pixels);
            return texture;
        }

        /// <summary>
        /// Spot gradient: cone opening around the +X axis shaped by
        /// ConeAngle/ConeFalloff, times the shared radial falloff. Generated
        /// in Y-down texture space so a plain SpriteBatch rotation (the
        /// entity's transform rotation) aims the cone.
        /// </summary>
        private static Texture2D CreateConeGradient(GraphicsDevice device, int size, float coneAngleDegrees, float coneFalloff, float falloffPower)
        {
            var pixels = new Color[size * size];
            float half = size * 0.5f;
            float halfAngleRadians = MathHelper.Clamp(coneAngleDegrees * 0.5f, 0.5f, 180f) * MathF.PI / 180f;
            // Full-circle spot (ConeAngle = 360): every texel's angle except
            // the exact ±180° seam falls inside the cone, but the seam itself
            // wraps past the half-angle edge and would fade to zero — a hard
            // line through the back of the disc. The angular term is skipped
            // entirely so the shape is just the radial falloff (a uniform
            // disc); partial angles keep the cone shaping below.
            bool fullCircle = coneAngleDegrees >= 359.5f;
            for(int y = 0; y < size; y++)
            {
                for(int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;

                    float angular = 1f;
                    if(!fullCircle)
                    {
                        float angle = MathF.Atan2(dy, dx); // 0 = +X axis, Y-down space
                        float angularT = MathF.Abs(angle) / halfAngleRadians;
                        angular = angularT >= 1f ? 0f : MathF.Pow(1f - angularT, coneFalloff);
                    }

                    float radialT = MathF.Sqrt(dx * dx + dy * dy) / half;
                    float radial = MathF.Pow(Math.Max(0f, 1f - radialT), falloffPower);

                    byte value = (byte)(MathHelper.Clamp(angular * radial, 0f, 1f) * 255f);
                    pixels[y * size + x] = new Color(value, value, value, (byte)255);
                }
            }

            var texture = new Texture2D(device, size, size, false, SurfaceFormat.Color);
            texture.SetData(pixels);
            return texture;
        }

        private bool EnsureTargets(GraphicsDevice device, int viewportWidth, int viewportHeight, bool fullResolution)
        {
            // Half-res by default (locked decision 8): integer floor, clamped
            // so the target never degenerates. The manifest's
            // Rendering.LightmapFullResolution upgrades both targets to the
            // full viewport size.
            int width = fullResolution ? viewportWidth : Math.Max(1, viewportWidth / 2);
            int height = fullResolution ? viewportHeight : Math.Max(1, viewportHeight / 2);

            if(_lightmap != null && !_lightmap.IsDisposed
                && _lightmapDevice == device
                && _lightmapWidth == width && _lightmapHeight == height)
            {
                // Keep the scale fresh even when the RT is reused: a resolution
                // toggle between viewports whose half/full sizes coincide (the
                // 1×1 degenerate) must not leave a stale factor.
                _lightmapScale = (float)width / MathF.Max(1, viewportWidth);
                return false;
            }

            _lightmap?.Dispose();
            _normals?.Dispose();
            // RT creation follows the tilemap chunk-baking precedent
            // (TileMapChunkCache): no mipmaps, Color surface, no depth, no
            // multisampling. Unlike the bake, PreserveContents is REQUIRED
            // here: with DiscardContents MonoGame clears the target every time
            // it is BOUND (GraphicsDevice.ApplyRenderTargets), which on the
            // static-light reuse path (no re-accumulation) would blank the
            // lightmap and composite the scene to black. Every accumulation
            // clears explicitly before drawing, so nothing depends on the
            // bind-time clear.
            _lightmap = new RenderTarget2D(
                device,
                width,
                height,
                mipMap: false,
                SurfaceFormat.Color,
                DepthFormat.None,
                preferredMultiSampleCount: 0,
                RenderTargetUsage.PreserveContents);
            // Same lifecycle for the Tier 2 screen-space normals target: the
            // normals pass clears it to the flat normal every frame it runs.
            _normals = new RenderTarget2D(
                device,
                width,
                height,
                mipMap: false,
                SurfaceFormat.Color,
                DepthFormat.None,
                preferredMultiSampleCount: 0,
                RenderTargetUsage.PreserveContents);
            _lightmapDevice = device;
            _lightmapWidth = width;
            _lightmapHeight = height;
            // Lightmap px per screen px (row-vector draw space): 0.5 at half-res,
            // 1 at full-res. Every pass scales screen geometry with this instead
            // of a hardcoded half factor.
            _lightmapScale = (float)width / MathF.Max(1, viewportWidth);
            return true;
        }

        public void Dispose()
        {
            if(_disposed)
                return;

            _disposed = true;
            _lightmap?.Dispose();
            _lightmap = null;
            _normals?.Dispose();
            _normals = null;
            _lightmapDevice = null;

            _lightingEffect?.Dispose();
            _lightingEffect = null;
            _lightingContent = null;
            _normalSnapshots.Clear();
            _normalSpriteCount = 0;

            foreach(var texture in _gradientCache.Values)
                texture.Dispose();
            _gradientCache.Clear();

            _whitePixel?.Dispose();
            _whitePixel = null;
            _whitePixelDevice = null;

            _lights.Clear();
            _snapshots.Clear();
            _occluders.Clear();
            _occluderEdges.Clear();
            _occluderSnapshots.Clear();
            _shadows.Clear();
        }
    }
}
