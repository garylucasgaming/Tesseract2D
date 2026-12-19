using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using Color = Microsoft.Xna.Framework.Color;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// M3 render pass for the CPU particle system (doc 36 §3.3): draws the
    /// live pool state the <see cref="ParticleUpdateSystem"/> simulated this
    /// frame through the shared host <see cref="SpriteBatch"/>, mirroring the
    /// SpriteRenderSystem discipline:
    ///
    /// - Emitters hook into an ordered list sorted by <c>SortingLayer</c>
    ///   (same enum and order semantics as sprites).
    /// - Emitters group by <see cref="ParticleBlendMode"/>; each group re-opens
    ///   the host batch with that blend state (Alpha → AlphaBlend, Additive →
    ///   Additive) via the same state snapshot the sprite effect groups use.
    /// - Emitters with a <see cref="ShaderComponent"/> on the same GameObject
    ///   (composition, like SpriteRenderSystem) join an additional
    ///   (blend mode, effect asset key, parameter signature) group drawn after
    ///   the plain buckets: the batch re-opens with that effect via the same
    ///   <see cref="SpriteBatchState"/> discipline, the driving (first) emitter's
    ///   shader parameters route through <see cref="ShaderParameterBinder"/>,
    ///   and declared <c>MatrixTransform</c> vertex-shader effects get the
    ///   orthographic-projection treatment so JuiceFX vertex shaders work on
    ///   particle batches. Per-instance GPU data is out of scope (doc 36 §3.3).
    /// - The camera/transform matrix rides the host's <see cref="SpriteBatchState"/>
    ///   exactly as for sprites — this system draws world-space positions and
    ///   never transforms them itself.
    /// - Unset <c>TexturePath</c> draws the shared 1×1 white fallback, so the
    ///   particle renders as a solid square of its draw size.
    ///
    /// All particles of one emitter share that emitter's SortingLayer and
    /// LayerDepth: the layer orders emitters relative to sprites/other
    /// emitters, and LayerDepth is the per-draw SpriteBatch depth argument
    /// within the batch. Within a single emitter, particle draw order follows
    /// the pool order the update system produced.
    ///
    /// Known ordering limitations (same shape as the sprite effect-group
    /// ones): plain groups draw per blend mode, so at equal SortingLayer an
    /// Alpha emitter always draws before an Additive one regardless of hook
    /// order; effect groups draw after every plain emitter of this system,
    /// in first-appearance order (which respects SortingLayer among effect
    /// emitters).
    /// </summary>
    public class ParticleRenderSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }

        // Dependency wired by SystemsManager (same pattern as
        // spriteRenderSystem.SetEngineLightMap): the update system owns the
        // pooled simulation and hands this system the per-frame draw data.
        // Null (not yet wired) keeps Render a no-op so the scene still boots.
        private ParticleUpdateSystem? _particleUpdateSystem;

        /// <summary>Wired by SystemsManager after both systems are registered.</summary>
        public void SetParticleUpdateSystem(ParticleUpdateSystem source) => _particleUpdateSystem = source;

        // Shader built-ins (sprite precedent, SpriteRenderSystem): seconds of
        // accumulated frame time fed to EngineTime parameters, and the most
        // recent lightmap for EngineLightMap (locked lighting decision 16).
        private float _engineTime;
        private Texture2D? _engineLightMap;

        // Ordered draw list (sprite BF26 pattern, trimmed to what this pass
        // needs): the sorted-by-SortingLayer emitter list plus an O(1)
        // membership set. Pruning follows the sprite reachability rule so
        // destroyed entities and removed components cannot leak hooks.
        private readonly List<ParticleEmitterComponent> _hookedEmitters = new();
        private readonly HashSet<ParticleEmitterComponent> _hookedSet = new();
        private readonly List<ParticleEmitterComponent> _unhookBuffer = new();
        private bool _needsSorting = true;

        // Per-frame blend-mode buckets. The update system's arrays are
        // frame-reused, so the batch data must be consumed in the same frame
        // it is handed out — these hold only (emitter, batch) references for
        // the duration of one Render call, never across frames.
        private readonly List<(ParticleEmitterComponent Emitter, ParticleBatchData Batch)> _alphaGroup = new();
        private readonly List<(ParticleEmitterComponent Emitter, ParticleBatchData Batch)> _additiveGroup = new();

        // Shader effect groups (sprite EffectGroup pattern): emitters whose
        // GameObject carries an enabled ShaderComponent with a non-empty
        // EffectPath join one of these instead of the plain buckets. Rebuilt
        // each Render call — same as SpriteRenderSystem.DrawSprites — because
        // group identity depends on the emitters' parameter signatures, which
        // can change every frame.
        private readonly List<ParticleDrawGroup> _effectGroups = new();

        public ParticleRenderSystem()
        {
            RequiredComponents = Query.Has<ParticleEmitterComponent>().And<TransformComponent>().Not<UIElementComponent>();
            // Editor viewport preview: particles simulate and draw live in the
            // editor (precedent: SpriteRenderSystem.UsedInEditor). This also
            // gives the Plan B authoring tool its preview for free.
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            // EngineTime built-in for effect groups: same accumulation as the
            // sprite pass (SpriteRenderSystem.Update), so a shared JuiceFX
            // graph authored once drives sprites and particles identically.
            _engineTime += deltaTime;

            // Unhook first, so entities destroyed or stripped since the last
            // frame cannot keep their registration alive (sprite pattern).
            PruneUnhooked(gameObjects);

            foreach(var go in gameObjects)
            {
                var emitter = go.GetComponent<ParticleEmitterComponent>();
                if(emitter == null || !_hookedSet.Add(emitter))
                    continue;

                // No change-event subscription: the emitter's TexturePath
                // setter itself marks the scene content-load dirty (the
                // SpriteComponent rule), which re-arms the load pass below.
                _hookedEmitters.Add(emitter);
                _needsSorting = true;
            }

            if(_needsSorting)
            {
                ReSortEmitters();
            }
        }

        /// <summary>
        /// Same reachability rule as SpriteRenderSystem.PruneUnhooked: an
        /// owner still registered in the scene and still matching the query
        /// keeps its hook through transient cache gaps; anything genuinely
        /// gone unhooks here.
        /// </summary>
        private void PruneUnhooked(HashSet<GameObject> currentEntities)
        {
            _unhookBuffer.Clear();

            foreach(var emitter in _hookedSet)
            {
                var owner = emitter.gameObject;
                if(owner != null && currentEntities.Contains(owner))
                    continue;

                bool stillReachable = owner != null
                    && owner.ContextScene?.Entities != null
                    && owner.ContextScene.Entities.HasEntity(owner.Id)
                    && RequiredComponents != null
                    && RequiredComponents.IsMatched(owner);

                if(!stillReachable)
                    _unhookBuffer.Add(emitter);
            }

            foreach(var emitter in _unhookBuffer)
                UnhookComponent(emitter);
        }

        private void UnhookComponent(ParticleEmitterComponent emitter)
        {
            if(!_hookedSet.Remove(emitter))
                return;

            _hookedEmitters.Remove(emitter);
            _warnedLoadFailures.Remove(emitter);
            _needsSorting = true;
        }

        /// <summary>Draw-order rule mirrored from SpriteRenderSystem.ReSortSprites: SortingLayer ascending.</summary>
        public void ReSortEmitters()
        {
            _hookedEmitters.Sort((a, b) => a.SortingLayer.CompareTo(b.SortingLayer));
            _needsSorting = false;
        }

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            // Not yet wired by SystemsManager (no update system source): the
            // render pass is a no-op — there is no simulated pool state to draw.
            if(_particleUpdateSystem == null)
                return;

            if(_needsSorting)
                ReSortEmitters();

            // The camera/transform matrix rides the host's state snapshot
            // exactly as the sprite pass: world-space positions draw through
            // whatever projection the host opened the batch with.
            var state = batchState ?? new SpriteBatchState();

            // Lightmap for the EngineLightMap built-in (sprite contract,
            // locked lighting decision 16): the most recent light
            // accumulation, one frame of latency. SystemsManager wires this
            // onto the sprite pass per frame; this system resolves it the
            // same way through the public GetSystem accessor so no
            // SystemsManager hook is needed. Null (no lights / not
            // accumulated) keeps the binder's white fallback.
            var lightingSystem = ContextScene?.Systems?.GetSystem<LightingSystem>();
            _engineLightMap = lightingSystem?.LightMapTexture;

            // Bucket the frame's live batches by blend mode, keeping the
            // SortingLayer order inside each bucket. Emitters with no live
            // particles contribute nothing. An emitter whose GameObject
            // carries an enabled ShaderComponent with a non-empty EffectPath
            // joins the (blend mode, effect, parameter signature) effect
            // group for that key instead of the plain buckets (sprite
            // EffectGroup semantics: the first emitter's ShaderComponent
            // drives the batch; an unloaded effect still forms the group and
            // the group is skipped, so the emitter draws nothing until the
            // load pass resolves it — exactly like sprites).
            _alphaGroup.Clear();
            _additiveGroup.Clear();
            foreach(var effectGroup in _effectGroups)
                effectGroup.Reset();
            _effectGroups.Clear();

            foreach(var emitter in _hookedEmitters)
            {
                if(emitter.gameObject == null || !emitter.gameObject.isActive)
                    continue;

                if(!_particleUpdateSystem.TryGetParticleBatch(emitter, out var batch) || batch.Count == 0)
                    continue;

                // A ShaderComponent on the same GameObject opts this emitter
                // into an effect group (sprite composition semantics);
                // otherwise it lands in the plain blend-mode bucket.
                if(JoinEffectGroup(emitter, batch, _effectGroups))
                    continue;

                if(emitter.BlendMode == ParticleBlendMode.Additive)
                    _additiveGroup.Add((emitter, batch));
                else
                    _alphaGroup.Add((emitter, batch));
            }

            if(_alphaGroup.Count == 0 && _additiveGroup.Count == 0 && _effectGroups.Count == 0)
                return;

            DrawGroup(spriteBatch, state, _alphaGroup, BlendState.AlphaBlend, null, null);
            DrawGroup(spriteBatch, state, _additiveGroup, BlendState.Additive, null, null);

            foreach(var effectGroup in _effectGroups)
            {
                // Sprite group guard: an effect that failed to load (or was
                // not yet swept) leaves the group unresolved — skip it rather
                // than falling back to the default shader, so shader-driven
                // emitters draw nothing until the load pass resolves the
                // asset (and the retry re-arms the sweep).
                if(effectGroup.Effect == null || effectGroup.Shader == null)
                    continue;

                DrawGroup(
                    spriteBatch,
                    state,
                    effectGroup.Entries,
                    effectGroup.BlendMode == ParticleBlendMode.Additive ? BlendState.Additive : BlendState.AlphaBlend,
                    effectGroup.Effect,
                    effectGroup.Shader);
            }
        }

        /// <summary>
        /// Draws one group as a short system-owned sub-batch: End the host
        /// batch, re-open it with the group's blend state (state defaults
        /// otherwise identical to what the host opened), draw, End, and
        /// re-open the host's plain state in <c>finally</c> so the next group
        /// — and the host's own finally-End — finds the batch open. A failing
        /// group must not kill the rest of the frame.
        ///
        /// Plain groups pass <paramref name="effect"/> = null and re-open with
        /// SpriteBatch's default shader, exactly as M3 did. Effect groups pass
        /// the group's resolved Effect and driving ShaderComponent, which adds
        /// the MatrixTransform treatment and the parameter bind before the
        /// draws — identical to the sprite effect-group discipline.
        /// </summary>
        private void DrawGroup(
            SpriteBatch sb,
            SpriteBatchState state,
            List<(ParticleEmitterComponent Emitter, ParticleBatchData Batch)> group,
            BlendState blendState,
            Effect? effect,
            ShaderComponent? shader)
        {
            if(group.Count == 0)
                return;

            sb.End();
            var groupBatchOpen = false;
            try
            {
                // Same Begin parameter set as SpriteBatchState.Begin (sort
                // mode, sampler, depth/stencil, rasterizer, transform matrix
                // all ride the host snapshot); the blend state is substituted
                // per group and the effect per group (null = SpriteBatch's
                // default shader). SpriteBatchState.BlendState is init-only,
                // so the substitution goes through this helper instead of
                // mutating the snapshot.
                BeginGroup(sb, state, blendState, effect);
                groupBatchOpen = true;

                if(effect != null && shader != null)
                {
                    // Hand-written effects may declare MatrixTransform (MonoGame
                    // never sets it for custom effects); pixel-only generated
                    // effects do not, so this is a no-op for them. Must run
                    // before the binder, after Begin (per-batch state).
                    ApplyMatrixTransform(sb, effect, state);

                    // Per-batch parameters: one uniform set per group per
                    // frame, taken from the first emitter's ShaderComponent in
                    // the group (sprite group semantics, doc 36 §3.3 —
                    // per-instance GPU data is out of scope). Emitters with
                    // differing parameter values land in different groups via
                    // the group key, so this bind is uniform for the batch.
                    var vp = sb.GraphicsDevice.Viewport;
                    ShaderParameterBinder.Apply(
                        effect,
                        shader.Parameters,
                        shader.GetLoadedTextures(),
                        new ShaderBuiltIns
                        {
                            Time = _engineTime,
                            ScreenSize = new Vector2(vp.Width, vp.Height),
                            // Bottom-up window origin matching SV_POSITION on
                            // DesktopGL, so screen-space nodes divide out the
                            // play-mode letterbox / editor viewport offset.
                            ViewportOrigin = new Vector2(
                                vp.X,
                                sb.GraphicsDevice.PresentationParameters.BackBufferHeight - vp.Y - vp.Height),
                            LightMap = _engineLightMap
                        },
                        legacyColor: shader.Color,
                        legacyStrength: shader.Strength,
                        fallbackTexture: GetWhiteFallbackTexture(sb.GraphicsDevice));
                }

                foreach(var (emitter, batch) in group)
                    DrawEmitter(sb, emitter, batch);
            }
            catch(Exception exception)
            {
                Log.Error($"[ParticleRenderSystem] {blendState.Name} particle batch failed: {exception.Message}");
            }
            finally
            {
                if(groupBatchOpen)
                    sb.End();

                // Re-open the host's batch without the group state, mirroring
                // the sprite pass discipline (the host batch must be open at
                // the start of every iteration).
                state.Begin(sb);
            }
        }

        private static void BeginGroup(SpriteBatch sb, SpriteBatchState state, BlendState blendState, Effect? effect)
        {
            sb.Begin(state.SortMode, blendState, state.SamplerState, state.DepthStencilState, state.RasterizerState, effect, state.TransformMatrix);
        }

        /// <summary>
        /// Sets the effect's MatrixTransform parameter (when declared) to the
        /// batch transform multiplied by an orthographic projection over the
        /// current viewport, matching what SpriteBatch's default vertex shader
        /// does internally. MonoGame never sets MatrixTransform on custom
        /// effects, so hand-written effects with a vertex shader would collapse
        /// to a degenerate projection without this. Copied from the sprite
        /// pass (SpriteRenderSystem.ApplyMatrixTransform) so JuiceFX vertex
        /// shaders behave identically on particle batches.
        /// </summary>
        private static void ApplyMatrixTransform(SpriteBatch sb, Effect effect, SpriteBatchState state)
        {
            var transform = effect.Parameters["MatrixTransform"];
            if(transform == null)
                return;

            var vp = sb.GraphicsDevice.Viewport;
            Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, -1, out var projection);
            transform.SetValue((state.TransformMatrix ?? Matrix.Identity) * projection);
        }

        /// <summary>
        /// Canonical effect-group key (sprite EffectGroup semantics): blend
        /// mode + "|" + effect asset key + "|" + the ShaderComponent's lazily
        /// computed parameter signature. Identical blend mode, effect and
        /// parameter values share one batch; differing values split batches.
        /// </summary>
        internal static string BuildEffectGroupKey(ParticleBlendMode blendMode, ShaderComponent shader) =>
            blendMode + "|" + shader.EffectPath + "|" + shader.GetParameterSignature();

        /// <summary>
        /// Joins one (emitter, batch) pair into the (blend mode, effect,
        /// parameter signature) effect group for its ShaderComponent, creating
        /// the group on first appearance. Returns false when the emitter has
        /// no enabled ShaderComponent with a non-empty EffectPath (the caller
        /// then buckets it into the plain blend-mode groups). The first
        /// joining emitter's ShaderComponent (SortingLayer-sorted order)
        /// drives the group batch — sprite group semantics, doc 36 §3.3.
        /// Internal so tests can exercise grouping without a GPU effect.
        /// </summary>
        internal static bool JoinEffectGroup(
            ParticleEmitterComponent emitter,
            ParticleBatchData batch,
            List<ParticleDrawGroup> effectGroups)
        {
            var shader = emitter.gameObject?.GetComponent<ShaderComponent>();
            if(shader == null || !shader.isEnabled || string.IsNullOrWhiteSpace(shader.EffectPath))
                return false;

            var groupKey = BuildEffectGroupKey(emitter.BlendMode, shader);
            var group = effectGroups.FirstOrDefault(g => g.GroupKey == groupKey);
            if(group == null)
            {
                group = new ParticleDrawGroup(emitter.BlendMode, groupKey);
                effectGroups.Add(group);
            }

            group.Effect ??= shader.Effect;
            group.Shader ??= shader;
            group.Entries.Add((emitter, batch));
            return true;
        }

        /// <summary>
        /// One (blend mode, effect, parameter signature) draw group for
        /// shader-driven emitters (sprite EffectGroup pattern, doc 36 §3.3).
        /// Instances are rebuilt every Render call, so no pooling is needed.
        /// </summary>
        internal sealed class ParticleDrawGroup
        {
            public ParticleDrawGroup(ParticleBlendMode blendMode, string groupKey)
            {
                BlendMode = blendMode;
                GroupKey = groupKey;
            }

            public ParticleBlendMode BlendMode { get; }

            /// <summary>Canonical group key from <see cref="BuildEffectGroupKey"/>.</summary>
            public string GroupKey { get; }

            /// <summary>The first joining emitter's resolved effect; null until the load pass loads it (the group is skipped while null, like sprites).</summary>
            public Effect? Effect { get; set; }

            /// <summary>
            /// The first ShaderComponent (SortingLayer-sorted order) that joined
            /// the group; its parameter values drive the whole batch.
            /// </summary>
            public ShaderComponent? Shader { get; set; }

            public List<(ParticleEmitterComponent Emitter, ParticleBatchData Batch)> Entries { get; } = new();

            public void Reset()
            {
                Effect = null;
                Shader = null;
                Entries.Clear();
            }
        }

        private static void DrawEmitter(SpriteBatch sb, ParticleEmitterComponent emitter, ParticleBatchData batch)
        {
            var texture = emitter.Texture ?? GetWhiteFallbackTexture(sb.GraphicsDevice);

            // Draw contract: batch.Sizes[i] is the particle's world-space
            // drawn extent in pixels (a Size × Size square), which also makes
            // the 1×1 white fallback a solid square of exactly Size. Per-axis
            // scale maps the texture onto that square (non-square source
            // textures stretch; particles are authored square in practice).
            float invW = 1f / texture.Width;
            float invH = 1f / texture.Height;
            Vector2 origin = new(texture.Width / 2f, texture.Height / 2f);

            var positions = batch.Positions;
            var sizes = batch.Sizes;
            var rotations = batch.Rotations;
            var colors = batch.Colors;

            for(int i = 0; i < batch.Count; i++)
            {
                float size = sizes[i];
                if(size <= 0f)
                    continue;

                sb.Draw(
                    texture,
                    positions[i],
                    null,
                    colors[i],
                    rotations[i],
                    origin,
                    new Vector2(size * invW, size * invH),
                    SpriteEffects.None,
                    emitter.LayerDepth);
            }
        }

        // Shared 1x1 white fallback for emitters with no authored TexturePath
        // (same cached-per-device pattern as SpriteRenderSystem): draws a
        // solid white square of the particle's size.
        private static Texture2D? _whiteFallback;
        private static GraphicsDevice? _whiteFallbackDevice;

        private static Texture2D GetWhiteFallbackTexture(GraphicsDevice device)
        {
            if(_whiteFallback == null || _whiteFallbackDevice != device || _whiteFallback.IsDisposed)
            {
                _whiteFallback = new Texture2D(device, 1, 1);
                _whiteFallback.SetData(new[] { Color.White });
                _whiteFallbackDevice = device;
            }

            return _whiteFallback;
        }

        // Load-pass gating, mirrored from SpriteRenderSystem.LoadSprites: the
        // version this system last swept at (starts below the counter's
        // initial 0 so the very first pass always runs), the hooked count so
        // sprites hooking after a committed sweep re-arm it, and a retry flag
        // for transient failures.
        private int _lastSweptLoadVersion = -1;
        private int _lastSweptHookedCount = -1;
        private bool _needsLoadRetry;

        // Warned-set keeps transient texture-load failures from logging the
        // same emitter every retry frame.
        private readonly HashSet<ParticleEmitterComponent> _warnedLoadFailures = new();

        /// <summary>
        /// Resolves each hooked emitter's TexturePath into the component's
        /// runtime Texture via AssetManager.GetContentRelativePath →
        /// cm.Load&lt;Texture2D&gt; (the SpriteComponent.LoadSprite pattern),
        /// and loads each emitter GameObject's ShaderComponent effect via
        /// ShaderComponent.LoadEffect (the SpriteRenderSystem.LoadSprites
        /// shader pass), so the M4 effect groups only consume resolved
        /// effects. Gated on SystemsManager.ContentLoadVersion + hook count +
        /// retry flag, so a frame with no content changes sweeps nothing. Call
        /// from SystemsManager.Render where SpriteRenderSystem.LoadSprites runs.
        /// </summary>
        public void LoadParticles(ContentManager cm)
        {
            var systems = ContextScene?.Systems;
            if(systems == null)
                return;

            int versionAtStart = _lastSweptLoadVersion;
            int hookedCount = _hookedEmitters.Count;
            bool hooksChanged = hookedCount != _lastSweptHookedCount;
            if(systems.ContentLoadVersion == versionAtStart && !hooksChanged && !_needsLoadRetry)
                return;
            _lastSweptLoadVersion = systems.ContentLoadVersion;
            _lastSweptHookedCount = hookedCount;
            _needsLoadRetry = false;

            try
            {
                foreach(var emitter in _hookedEmitters)
                {
                    // Texture sweep (unchanged M3 behavior; skipped entirely
                    // when already loaded).
                    if(!emitter.isTextureLoaded)
                    {
                        var path = emitter.TexturePath;
                        if(string.IsNullOrWhiteSpace(path))
                        {
                            // Nothing authored: the white fallback draws. Clear
                            // any stale texture (a cleared key must stop
                            // rendering the old image) and stop warning.
                            emitter.Texture = null;
                            _warnedLoadFailures.Remove(emitter);
                        }
                        else
                        {
                            try
                            {
                                // Same clean-relative-path resolution as
                                // SpriteComponent.LoadSprite; MonoGame appends .xnb.
                                string relativePath = AssetManager.GetContentRelativePath(path, AssetType.Texture);
                                emitter.Texture = cm.Load<Texture2D>(relativePath);
                                emitter.isTextureLoaded = true;
                                _warnedLoadFailures.Remove(emitter);
                            }
                            catch(Exception exception)
                            {
                                // Missing/unbuilt content degrades to the white
                                // fallback for this frame and re-arms the sweep: a
                                // transient failure (content root not ready during a
                                // host swap, asset appearing later) self-heals
                                // instead of leaving particles invisible forever.
                                emitter.Texture = null;
                                emitter.isTextureLoaded = false;
                                _needsLoadRetry = true;

                                if(_warnedLoadFailures.Add(emitter))
                                    Log.Error($"[ParticleRenderSystem] Texture '{path}' on '{emitter.gameObject?.Name ?? "?"}' failed to load: {exception.Message}; retrying next frame.");
                            }
                        }
                    }

                    // Same shader load pass as SpriteRenderSystem.LoadSprites:
                    // a ShaderComponent on the emitter's GameObject loads its
                    // compiled effect here (LoadEffect owns the loaded flag,
                    // degrades missing/broken assets to "no effect", and
                    // loads Texture-kind parameter assets), so the Render
                    // pass only ever consumes resolved effects. Runs for every
                    // hooked emitter — including ones whose texture is
                    // already loaded or has nothing authored.
                    var shader = emitter.gameObject?.GetComponent<ShaderComponent>();
                    if(shader != null && !shader.isEffectLoaded)
                    {
                        shader.LoadEffect(cm);
                    }
                }
            }
            catch
            {
                // A failed sweep must not pin the pass (retry next frame);
                // per-emitter successes stay (isTextureLoaded guards them).
                _needsLoadRetry = true;
                throw;
            }
        }
    }
}
