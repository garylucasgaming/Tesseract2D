using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Color = Microsoft.Xna.Framework.Color;

namespace Engine.Core.ECS.Systems
{
    public class SpriteRenderSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }

        private bool _needsSorting = true;

        // EngineTime built-in: seconds of accumulated frame time fed to every
        // effect batch (preview uses its own stopwatch instead).
        private float _engineTime;

        // EngineLightMap contract (locked lighting decision 16): the most
        // recent light accumulation, wired per frame by SystemsManager.Render.
        // The lighting system renders AFTER this system, so effect groups
        // sample the previous frame's accumulation — a one-frame latency that
        // matches how the lighting composite itself trails the sprite pass.
        // Null (nothing accumulated yet) keeps the white fallback.
        private Texture2D? _engineLightMap;

        /// <summary>Wired by SystemsManager.Render, like SpriteRenderSystem's ContentManager.</summary>
        public void SetEngineLightMap(Texture2D? lightMap) => _engineLightMap = lightMap;

        
        // BF26: _hookedComponents stays the ordered, sorted draw list (the
        // LightingSystem reads it through HookedSprites). Membership answers
        // come from _hookedSet in O(1) — the old per-frame List.Contains sweep
        // was O(n²) over every sprite and the profiling hotspot (1.98ms/frame
        // at 1,500 sprites). _transformCache holds the resolved
        // SpriteComponent → TransformComponent draw pair so the draw pass
        // stops calling GetComponent for every sprite every frame; a detached
        // component has its gameObject nulled (GameObject.DetachComponent),
        // which is the cache-invalidation signal.
        private readonly List<SpriteComponent> _hookedComponents = new();
        private readonly HashSet<SpriteComponent> _hookedSet = new();
        private readonly Dictionary<SpriteComponent, TransformComponent?> _transformCache = new();
        private readonly List<SpriteComponent> _unhookBuffer = new();

        // Iso depth merge scratch (doc 27 §4): reused per frame, no allocation.
        private readonly List<(bool IsTile, int Index)> _isoMergeOrder = new();

      

        public SpriteRenderSystem()
        {

            RequiredComponents = Query.Has<SpriteComponent>().And<TransformComponent>().Not<UIElementComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;

        }


        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            _engineTime += deltaTime;

            // BF26: unhook first, so entities destroyed or stripped since the
            // last frame cannot keep their registration alive.
            PruneUnhooked(gameObjects);

            // hook new components — O(1) membership via _hookedSet (BF26)
            foreach(var go in gameObjects)
            {
                var sprite = go.GetComponent<SpriteComponent>();
                if(sprite == null || !_hookedSet.Add(sprite))
                    continue;

                sprite.onSpriteChanged += HandleSpriteModified;
                _hookedComponents.Add(sprite);
                _transformCache[sprite] = go.GetComponent<TransformComponent>();
                _needsSorting = true;
            }

            if(_needsSorting)
            {
                ReSortSprites();
            }
        }

        /// <summary>
        /// BF26: unhooks sprites whose owner can no longer be reached, so
        /// destroyed entities and removed components cannot leak their
        /// registration (the change-event subscription kept the sprite alive
        /// and the draw list grew forever). An owner that merely left this
        /// system's warm entity cache keeps its hook while it is still
        /// registered in the scene and still satisfies the query — that covers
        /// transient cache gaps and deactivated entities; anything genuinely
        /// gone (destroy cascade, editor bare delete) unhooks here.
        /// </summary>
        private void PruneUnhooked(HashSet<GameObject> currentEntities)
        {
            _unhookBuffer.Clear();

            foreach(var sprite in _hookedSet)
            {
                var owner = sprite.gameObject;
                if(owner != null && currentEntities.Contains(owner))
                    continue;

                bool stillReachable = owner != null
                    && owner.ContextScene?.Entities != null
                    && owner.ContextScene.Entities.HasEntity(owner.Id)
                    && RequiredComponents != null
                    && RequiredComponents.IsMatched(owner);

                if(!stillReachable)
                    _unhookBuffer.Add(sprite);
            }

            foreach(var sprite in _unhookBuffer)
                UnhookComponent(sprite);
        }

        /// <summary>BF26: removes one sprite's registration and change-event subscription.</summary>
        private void UnhookComponent(SpriteComponent sprite)
        {
            if(!_hookedSet.Remove(sprite))
                return;

            _transformCache.Remove(sprite);
            _hookedComponents.Remove(sprite);
            _warnedLoadFailures.Remove(sprite);
            sprite.onSpriteChanged -= HandleSpriteModified;
            _needsSorting = true;
        }

        /// <summary>
        /// BF26 draw-pair cache: the transform is resolved once at hook time
        /// and re-resolved only after the cached one detaches (gameObject
        /// nulled) or the sprite regains an owner. Returns null when the sprite
        /// has no live owner or no transform.
        /// </summary>
        private TransformComponent? GetCachedTransform(SpriteComponent sc)
        {
            if(_transformCache.TryGetValue(sc, out var cached)
                && cached != null
                && cached.gameObject != null)
                return cached;

            var resolved = sc.gameObject?.GetComponent<TransformComponent>();
            if(resolved != null)
                _transformCache[sc] = resolved;

            return resolved;
        }

        /// <summary>BF26 diagnostic accessor: is this sprite currently hooked?</summary>
        public bool IsHooked(SpriteComponent sprite) => _hookedSet.Contains(sprite);


        

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            DrawSprites(spriteBatch, batchState);
        }

        public void ReSortSprites()
        {
            _hookedComponents.Sort((a, b) => a.SortingLayer.CompareTo(b.SortingLayer));
            _needsSorting = false;
        }

        public void DrawSprites(SpriteBatch sb, SpriteBatchState? batchState = null)
        {
            if(_needsSorting)
            {
                ReSortSprites();
            }

            // Iso entity-vs-tile depth merge (doc 27 §4): when this frame's tile
            // pass queued isometric cells (see TileMapRenderSystem), they are
            // drawn interleaved with the world sprites by the shared painter key
            // (center world Y; tiles first on ties, IsoDrawMerge.BuildOrder).
            // An empty/absent queue — every scene without iso maps, and any
            // scene whose tile pass never ran — keeps the legacy immediate path
            // byte-identical.
            var isoTiles = ContextScene?.DrainIsoTileMerge();
            bool isoMerge = isoTiles is { Count: > 0 };
            var mergeSprites = isoMerge ? new List<IsoMergeSprite>() : null;

            // Sprites WITHOUT an assigned effect keep drawing exactly as before,
            // straight into the host's already-open batch. Sprites WITH an active
            // ShaderComponent are grouped by effect asset key + parameter
            // signature and drawn afterwards
            // in short system-owned sub-batches (Begin(effect) → draws → End),
            // each re-opening the host's state (see SpriteBatchState) so the
            // sampler/blend parity matches whatever the host opened.
            // Known limitation: effect groups always render after every
            // non-effect sprite of this system, regardless of SortingLayer
            // interleaving; ordering between groups follows the first
            // appearance of each effect (which respects SortingLayer among
            // effect sprites). The iso depth merge inherits that limitation:
            // effect sprites draw over all merged iso tiles.
            var effectGroups = new List<EffectGroup>();

            // BF26: detached sprites (component removed from its entity) unhook
            // on the next draw pass; the removal runs after the loop.
            _unhookBuffer.Clear();

            foreach(var sc in _hookedComponents)
            {
                if(sc.gameObject == null)
                {
                    _unhookBuffer.Add(sc);
                    continue;
                }

                // Deactivated entities keep their hook (PruneUnhooked treats
                // them as still reachable) but draw nothing; the hook survives
                // so re-activating the entity restores the sprite with no
                // re-hook churn.
                if(!sc.gameObject.isActive)
                    continue;

                var transform = GetCachedTransform(sc);
                if(transform != null)
                {
                    // The animation system pushes runtime-only overrides; authored
                    // texture/slice state is never mutated during play.
                    var texture = sc.OverrideTexture ?? sc.Texture;
                    var sourceRectangle = sc.OverrideSourceRectangle ?? sc.SourceRectangle;
                    if(texture == null)
                    {
                        continue;
                    }
                    if(sc.isUI)
                        continue;

                    // Byte-backed 0–255 contract: the float Color ctor expects
                    // 0–1 and would saturate authored tints (e.g. 255,118,105
                    // → white). Centralized conversion keeps the authored tint.
                    Color c = sc.ToRenderColor();

                    // 1. Determine the raw dimensions of the texture we are sampling.
                    // If the sprite component has a specific source rectangle (e.g. for spritesheets),
                    // we use that size. Otherwise, we use the entire texture's width and height.
                    Vector2 rawDimension = sourceRectangle.HasValue
                        ? new Vector2(sourceRectangle.Value.Width, sourceRectangle.Value.Height)
                        : new Vector2(texture.Width, texture.Height);

                    // 2. Prevent a nasty division-by-zero crash if an asset fails to load
                    if(rawDimension.X == 0 || rawDimension.Y == 0)
                        continue;

                    // Sprites with an enabled, resolved ShaderComponent join the
                    // per-effect group for that asset key + parameter
                    // signature instead of drawing here. The signature is
                    // computed lazily on the component and invalidated on any
                    // tracked Parameters mutation; gameplay scripts that
                    // mutate parameters every frame re-bucket the sprite every
                    // frame (correct, but a documented batching caveat).
                    var shader = sc.gameObject?.GetComponent<ShaderComponent>();
                    if(shader != null && shader.isEnabled && !string.IsNullOrWhiteSpace(shader.EffectPath))
                    {
                        var groupKey = shader.EffectPath + "|" + shader.GetParameterSignature();
                        var group = effectGroups.FirstOrDefault(g => g.GroupKey == groupKey);
                        if(group == null)
                        {
                            group = new EffectGroup(shader.EffectPath, groupKey);
                            effectGroups.Add(group);
                        }

                        group.Effect ??= shader.Effect;
                        group.Shader ??= shader;
                        group.Sprites.Add((sc, transform));
                        continue;
                    }

                    // 3-5. Scale + draw (unchanged default path). In iso-merge
                    // mode the draw defers: entries join the shared painter
                    // stream keyed by world Y, ordered after their SortingLayer
                    // sort (Seq = list position, so equal keys keep the
                    // SortingLayer tie-break).
                    if(mergeSprites != null)
                    {
                        mergeSprites.Add(new IsoMergeSprite(
                            transform.WorldPosition.Y,
                            mergeSprites.Count,
                            sc,
                            transform,
                            texture,
                            sourceRectangle));
                    }
                    else
                    {
                        DrawSprite(sb, sc, transform, texture, sourceRectangle);
                    }
                }
            }

            foreach(var sc in _unhookBuffer)
                UnhookComponent(sc);

            if(mergeSprites != null)
                DrawIsoMerged(sb, isoTiles!, mergeSprites);

            if(effectGroups.Count == 0)
                return;

            // State defaults mirror SpriteBatch.Begin() defaults, which is what
            // hosts open their batches with when they pass no explicit state.
            batchState ??= new SpriteBatchState();

            foreach(var group in effectGroups)
            {
                if(group.Effect == null || group.Shader == null)
                    continue;

                sb.End();
                var effectBatchOpen = false;
                try
                {
                    batchState.Begin(sb, group.Effect);
                    effectBatchOpen = true;

                    // Hand-written effects may declare MatrixTransform (MonoGame
                    // never sets it for custom effects); pixel-only generated
                    // effects do not, so this is a no-op for them. Must run
                    // before the binder, after Begin (per-batch state).
                    ApplyMatrixTransform(sb, group.Effect, batchState);

                    // Per-batch parameters: one uniform set per (effect,
                    // parameter-signature) group per frame, taken from the
                    // first sprite's ShaderComponent in the group. Identical
                    // parameter values share one batch; differing values (or
                    // normal maps) split batches - SpriteComponent.Colour
                    // remains the cheap per-sprite tint.
                    var vp = sb.GraphicsDevice.Viewport;
                    ShaderParameterBinder.Apply(
                        group.Effect,
                        group.Shader.Parameters,
                        group.Shader.GetLoadedTextures(),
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
                        legacyColor: group.Shader.Color,
                        legacyStrength: group.Shader.Strength,
                        fallbackTexture: GetWhiteFallbackTexture(sb.GraphicsDevice));

                    foreach(var (sc, transform) in group.Sprites)
                    {
                        var texture = sc.OverrideTexture ?? sc.Texture;
                        if(texture == null)
                            continue;

                        DrawSprite(sb, sc, transform, texture, sc.OverrideSourceRectangle ?? sc.SourceRectangle);
                    }
                }
                catch(Exception exception)
                {
                    // A failing effect must not kill the rest of the frame.
                    Log.Error($"[SpriteRenderSystem] Effect batch '{group.EffectKey}' failed: {exception.Message}");
                }
                finally
                {
                    if(effectBatchOpen)
                        sb.End();

                    // Re-open the host's batch without the effect before the
                    // next effect group (and for remaining systems, host
                    // overlays, and the host's finally-End()). The host batch
                    // must be open at the start of every iteration because
                    // each effect group closes it before its own Begin.
                    batchState.Begin(sb);
                }
            }
        }

        /// <summary>Draw-order entry for the iso depth merge: one world sprite keyed by its transform's world Y. Seq preserves the SortingLayer-ordered hook list order for equal keys.</summary>
        private readonly struct IsoMergeSprite
        {
            public IsoMergeSprite(float key, int seq, SpriteComponent sprite, TransformComponent transform, Texture2D texture, Microsoft.Xna.Framework.Rectangle? source)
            {
                Key = key;
                Seq = seq;
                Sprite = sprite;
                Transform = transform;
                Texture = texture;
                Source = source;
            }

            public float Key { get; }
            public int Seq { get; }
            public SpriteComponent Sprite { get; }
            public TransformComponent Transform { get; }
            public Texture2D Texture { get; }
            public Microsoft.Xna.Framework.Rectangle? Source { get; }
        }

        private static void DrawSprite(SpriteBatch sb, SpriteComponent sc, TransformComponent transform, Texture2D texture, Microsoft.Xna.Framework.Rectangle? sourceRectangle)
        {
            // Same math as the legacy inline path: force the raw texture (or its
            // source rectangle) into the transform's bounding box, then apply the
            // entity's local scale modifier.
            Vector2 rawDimension = sourceRectangle.HasValue
                ? new Vector2(sourceRectangle.Value.Width, sourceRectangle.Value.Height)
                : new Vector2(texture.Width, texture.Height);

            if(rawDimension.X == 0 || rawDimension.Y == 0)
                return;

            Vector2 baseScale = new Vector2(
                transform.SizeX / rawDimension.X,
                transform.SizeY / rawDimension.Y
            );

            Vector2 finalScale = baseScale * transform.Scale;

            // Same byte-contract conversion as DrawSprites — the float ctor
            // saturates 0–255 values.
            Color c = sc.ToRenderColor();

            // SpriteBatch expects the origin in source-texture pixels and then
            // scales it by draw scale; passing the Size-based world offset here
            // double-applied scaling and shifted stretched/sheet sprites off
            // their colliders. Convert the transform pivot into source pixels.
            Vector2 sourceOrigin = transform.GetOriginInSourcePixels(rawDimension);

            sb.Draw(
                texture,
                transform.WorldPosition,
                sourceRectangle,
                c,
                // Component rotation offset rides on top of the transform's.
                transform.Rotation + sc.Rotation,
                sourceOrigin,
                finalScale,
                sc.Effects,
                sc.LayerDepth
            );
        }

        /// <summary>
        /// Iso entity-vs-tile depth merge flush (doc 27 §4): sorts both streams
        /// by the shared painter key (center world Y, Seq tie-break) and draws
        /// them as one painter's sequence — tiles first on ties, so a unit
        /// standing on a cell paints over its own diamond while the diamond one
        /// row down occludes it. Same single host batch; no state changes.
        /// </summary>
        private void DrawIsoMerged(SpriteBatch sb, List<Engine.Core.Gameplay.TileMapRenderSystem.IsoTileDraw> tiles, List<IsoMergeSprite> sprites)
        {
            Engine.Core.Gameplay.IsoDrawMerge.SortByDepth(tiles, static t => (t.Key, t.Seq));
            Engine.Core.Gameplay.IsoDrawMerge.SortByDepth(sprites, static s => (s.Key, s.Seq));

            _isoMergeOrder.Clear();
            Engine.Core.Gameplay.IsoDrawMerge.BuildOrder(
                tiles, static t => (t.Key, t.Seq),
                sprites, static s => (s.Key, s.Seq),
                _isoMergeOrder);

            foreach(var (isTile, index) in _isoMergeOrder)
            {
                if(isTile)
                {
                    var tile = tiles[index];
                    sb.Draw(tile.Texture, tile.DestRect, tile.SourceRect, Color.White);
                }
                else
                {
                    var sprite = sprites[index];
                    DrawSprite(sb, sprite.Sprite, sprite.Transform, sprite.Texture, sprite.Source);
                }
            }
        }

        /// <summary>
        /// Sets the effect's MatrixTransform parameter (when declared) to the
        /// batch transform multiplied by an orthographic projection over the
        /// current viewport, matching what SpriteBatch's default vertex shader
        /// does internally. MonoGame never sets MatrixTransform on custom
        /// effects, so hand-written effects with a vertex shader would collapse
        /// to a degenerate projection without this.
        /// </summary>
        private static void ApplyMatrixTransform(SpriteBatch sb, Effect effect, SpriteBatchState? batchState)
        {
            var transform = effect.Parameters["MatrixTransform"];
            if(transform == null)
                return;

            var vp = sb.GraphicsDevice.Viewport;
            Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, -1, out var projection);
            transform.SetValue((batchState?.TransformMatrix ?? Matrix.Identity) * projection);
        }

        // Shared 1x1 white fallback for unset texture parameters (and the
        // declared-but-unbound EngineLightMap this frame, decision 16): black
        // would punch holes in mask-style graphs. Cached per device.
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

        private sealed class EffectGroup
        {
            public EffectGroup(string effectKey, string groupKey)
            {
                EffectKey = effectKey;
                GroupKey = groupKey;
            }

            public string EffectKey { get; }

            /// <summary>Canonical group key: effect asset key + "|" + parameter signature.</summary>
            public string GroupKey { get; }

            public Effect? Effect { get; set; }

            /// <summary>
            /// The first ShaderComponent (sorted order) that joined the group;
            /// its parameter values drive the whole batch.
            /// </summary>
            public ShaderComponent? Shader { get; set; }

            public List<(SpriteComponent sc, TransformComponent transform)> Sprites { get; } = new();
        }

        // LightingSystem's Tier 2 normals pass reads the hooked sprite list
        // through ContextScene.Systems (Engine/ECS/GameScene.cs) — no new
        // engine→editor dependency, and the same list the sprite pass draws.
        public IReadOnlyList<SpriteComponent> HookedSprites => _hookedComponents;

        // Load-pass gating: the version this system last swept at. Starts
        // below the counter's initial 0 so the very first pass always runs.
        // Two extra conditions re-arm the pass besides a version bump:
        // sprites hooking after a committed sweep (e.g. the first scene update
        // aborted by another system's exception, leaving the first sweep to
        // run on an empty hook list), and the retry flag below.
        private int _lastSweptLoadVersion = -1;
        private int _lastSweptHookedCount = -1;
        private bool _needsLoadRetry;

        // Scratch for the per-sweep failed-load report; warned-set keeps the
        // retry loop from logging the same sprite every frame.
        private readonly List<SpriteComponent> _failedLoadBuffer = new();
        private readonly HashSet<SpriteComponent> _warnedLoadFailures = new();

        public void LoadSprites(ContentManager cm)
        {
            // Load-gating: the render pass used to re-check every hooked
            // sprite's load state (and its shader's) every frame. Everything
            // the pass can react to — components added/removed, sprite or
            // shader asset keys changed, sprites (re)enabled, released asset
            // sets — bumps SystemsManager.ContentLoadVersion, so an unchanged
            // version means the pass would find nothing to do: skip it.
            var systems = ContextScene?.Systems;
            if(systems == null)
                return;

            int versionAtStart = _lastSweptLoadVersion;
            int hookedCount = _hookedComponents.Count;
            bool hooksChanged = hookedCount != _lastSweptHookedCount;
            if(systems.ContentLoadVersion == versionAtStart && !hooksChanged && !_needsLoadRetry)
                return;
            _lastSweptLoadVersion = systems.ContentLoadVersion;
            _lastSweptHookedCount = hookedCount;
            _needsLoadRetry = false;

            try
            {
                _failedLoadBuffer.Clear();
                foreach(var sc in _hookedComponents)
                {
                    if(!sc.isSpriteLoaded)
                    {
                        sc.LoadSprite(cm);

                        // LoadSprite owns the loaded flag. A sprite that
                        // authored an asset (sheet or flat texture) but still
                        // has no texture re-arms the sweep: a transient failure
                        // (content root not ready during a host swap, asset
                        // appearing later) self-heals instead of leaving the
                        // sprite invisible forever. A sprite with nothing
                        // authored has had its stale Texture/SourceRectangle
                        // dropped by LoadSprite, so it draws nothing (and a
                        // never-loaded one stays unloaded and silent).
                        bool authored = SpriteComponent.HasAuthoredPath(sc.SpriteSheetPath)
                                        || SpriteComponent.HasAuthoredPath(sc.TexturePath);
                        if(authored && sc.Texture == null)
                            _failedLoadBuffer.Add(sc);
                        else
                            _warnedLoadFailures.Remove(sc);
                    }

                    var shader = sc.gameObject?.GetComponent<ShaderComponent>();
                    if(shader != null && !shader.isEffectLoaded)
                    {
                        shader.LoadEffect(cm);
                    }
                }

                if(_failedLoadBuffer.Count > 0)
                {
                    _needsLoadRetry = true;

                    foreach(var sc in _failedLoadBuffer)
                    {
                        if(!_warnedLoadFailures.Add(sc))
                            continue;

                        Log.Warning(
                            $"[SpriteRenderSystem] Sprite on '{sc.gameObject?.Name ?? "?"}' loaded no texture " +
                            $"(sheet '{sc.SpriteSheetPath}', texture '{sc.TexturePath ?? "<none>"}'); retrying next frame.");
                    }
                }
            }
            catch
            {
                // A failed load (e.g. content not built yet) must not pin the
                // pass: retry next frame instead of skipping it forever.
                // Per-sprite successes stay (isSpriteLoaded guards them).
                _needsLoadRetry = true;
                throw;
            }
        }

        public void HandleSpriteModified(SpriteComponent sprite)
        {
            // Handle sprite changes here, e.g., update rendering data
            // This is where you would implement logic to respond to sprite changes
            _needsSorting = true;

        }
    }
}
