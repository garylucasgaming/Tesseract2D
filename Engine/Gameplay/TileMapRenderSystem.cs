using Engine.Core.GamePlay;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Engine.Core.Serialization;

namespace Engine.Core.Gameplay
{
    /// <summary>
    /// Draws scene maps. Phase 4b added ruleset-driven smart tiling, Phase 5
    /// the global animation clock, and Phase 6a chunked render caching: static
    /// map regions bake once into <c>RenderTarget2D</c>s (one per
    /// <see cref="TileChunkMath.ChunkSize"/> × <see cref="TileChunkMath.ChunkSize"/>
    /// chunk of cells) and draw as single textured quads; only chunks touched
    /// by edits (or signature changes) re-bake.
    ///
    /// Pixel-identity contract with the per-cell paths (all three grid types):
    /// - Chunk bakes and per-cell draws share one cell-draw code path
    ///   (<see cref="DrawSquareCell"/> / <see cref="DrawIsoCell"/> /
    ///   <see cref="DrawDualDisplayCell"/>) — same source rects, same
    ///   destination rounding, same in-chunk draw order as the legacy loops.
    /// - A bake positions each cell at <c>round(Origin + p) − chunkOrigin</c>
    ///   inside its target and the quad draws at <c>round(Origin + chunkOrigin)</c>,
    ///   so every cell lands exactly where the per-cell path puts it (adding
    ///   an integer commutes with rounding). <c>Origin</c> is baked in; a
    ///   changed <c>Origin</c> invalidates the map's chunks.
    /// - Chunk quads draw in chunk row-major order, which preserves the iso
    ///   row-major occlusion order for every overlapping cell pair (verified
    ///   pair-by-pair: only non-overlapping pairs can swap order). Dual keeps
    ///   its slot-0 skip; square cells never overlap.
    /// - Animated cells are excluded from bakes (see <see cref="DrawIsoCell"/>
    ///   docs) so the animation clock never dirties chunks.
    /// - Render targets round-trip through 8-bit RGBA, so alpha-blended tile
    ///   edges can quantize by 1/255 versus direct draws; opaque tiles are
    ///   bit-exact. At non-integer camera zoom with linear filtering, texel
    ///   blending at tile boundaries inside a chunk can differ sub-pixel.
    /// </summary>
    public class TileMapRenderSystem : IAssetUser
    {
        // Cache loaded textures to prevent reloading them every frame
        private readonly Dictionary<string, Texture2D> _textureCache = new Dictionary<string, Texture2D>();

        // Resolved .sprsheet tileset bindings: map → (cached texture key, the
        // sheet's own cell metrics). Metrics seed slicing for maps that bound
        // a sheet without copying the Spr* dimensions onto the Map itself;
        // Map's serialized fields are never mutated.
        private readonly Dictionary<Map, (string TexturePath, TileSheetMetrics Metrics)> _sheetBindings = new();

        // Phase 4b smart tiling: rulesets load per map through TileRulesetSerializer
        // and are cached by absolute path + file timestamp, so editor saves pick up
        // live without any editor dependency here. A failed load caches null so a
        // missing file is only probed once per timestamp.
        private readonly Dictionary<string, (DateTime Stamp, TileRuleset? Ruleset)> _rulesetCache = new();

        // Phase 5 animated tiles: ONE global animation clock for every rendered
        // map. All instances of an animated sheet tile read the same frame from
        // this accumulator, so water animates in sync everywhere with no
        // per-cell state and no extra grid memory. GameScene.Update feeds it
        // the same delta the rest of the scene's time-dependent systems get;
        // Render() itself stays delta-free and only reads the accumulated time.
        private float _animationTotalSeconds;

        // Phase 6a chunked render caching. Global escape hatch: bakes are
        // pixel-identical to the per-cell paths (shared cell-draw code, order
        // preserved), byte-budgeted with automatic per-cell fallback, and never
        // reused across GraphicsDevices — so the default is ON. Flip to false
        // to force every host back onto the per-cell paths.
        public static bool ChunkedCachingEnabled { get; set; } = true;

        // Iso entity-vs-tile depth merge (doc 27 §4). When the drain flag is on,
        // isometric cells are NOT drawn by the tile pass; they are queued with a
        // painter's depth key (tile quad center world Y) and the sprite pass
        // interleaves them with world sprites by the same key
        // (SpriteRenderSystem.DrawSprites → IsoDrawMerge.BuildOrder). Square and
        // DualGrid maps always draw directly — the merge is iso-only, so scenes
        // without iso maps keep the exact legacy draw sequence.
        //
        // Per-frame handshake, driven by GameScene.Render (same order the hosts
        // use: scene.Render → Systems.Render):
        // 1. GameScene sets IsoMergeDrainActive = the sprite system will run.
        // 2. Render() clears the queue, then enqueues iso cells while
        //    IsoMergeActive holds (also: iso maps skip the chunked path — a
        //    baked chunk quad covers a whole Y band and cannot interleave).
        // 3. SpriteRenderSystem.DrainIsoTileMerge takes the queued cells and
        //    draws them merged — but only if the queue's frame stamp matches
        //    the CURRENT frame counter, so a drain can never replay a previous
        //    frame's cells: the one-frame-late reversed-order case is
        //    impossible (a drain without a same-frame tile pass sees an empty
        //    list), not just bounded.
        // If the sprite pass never drains (sprite system disabled), the flag
        // stays off and iso maps draw directly — no tiles can vanish.

        /// <summary>One queued isometric cell draw for the depth merge. <see cref="Key"/> is the tile quad's center world Y — the same painter's basis as the entity's anchored world Y (default <c>TransformOrigin</c> is TopLeft, so the component's anchor point is the sort basis; anchor a unit's sort point at the diamond center), so a sprite standing on a cell ties with its own diamond and the tile draws first (the unit paints over its own floor, the diamond one row down occludes it).</summary>
        public readonly record struct IsoTileDraw(int Seq, float Key, Texture2D Texture, Rectangle DestRect, Rectangle SourceRect);

        private readonly List<IsoTileDraw> _isoMergeQueue = new();
        private readonly List<IsoTileDraw> _isoMergeHandoff = new();
        private bool _isoMergeDrain;
        private bool _isoMergeActive;
        private int _isoMergeSeq;
        private long _isoMergeFrameStamp;

        /// <summary>Testable merge-activation decision (doc 27 §4): a sprite pass is expected AND every map in the scene is isometric. Mixed scenes (iso + square/DualGrid) deactivate the merge entirely and keep the legacy LayerOrder map-then-sprites order.</summary>
        internal static bool ShouldActivateIsoMerge(bool drainExpected, IEnumerable<Map> maps)
            => drainExpected && (maps?.All(m => m.GridType == MapGridType.Isometric) ?? false);

        /// <summary>Testable chunked-path decision: iso maps bypass chunk baking while the depth merge is active (a baked chunk quad covers a whole Y band and cannot interleave with sprites); every other map keeps the chunked path.</summary>
        internal static bool UseChunkedPath(bool chunkedCachingEnabled, Map map, bool isoMergeActive)
            => chunkedCachingEnabled && !(map.GridType == MapGridType.Isometric && isoMergeActive);

        /// <summary>GameScene.Render sets this each frame: true when the scene's sprite pass will run and drain the iso merge queue.</summary>
        public void SetIsoMergeDrain(bool active) => _isoMergeDrain = active;

        /// <summary>True while this frame's tile pass queued iso cells for the merge (all renderable maps were isometric and a sprite pass is expected). Read by hosts/tests; the sprite pass drains through <see cref="DrainIsoMergeQueue"/>.</summary>
        public bool IsoMergeActive => _isoMergeActive;

        /// <summary>
        /// SpriteRenderSystem takes the queued iso cells here (once per frame, after the tile pass).
        /// Returns an empty list when no merge ran this frame OR the queue was not stamped by this
        /// frame's tile pass (a late drain can never replay previous-frame cells); the returned list
        /// is a snapshot the caller may sort in place — the tile pass re-owns the cleared queue on
        /// its next Render.
        /// </summary>
        public List<IsoTileDraw> DrainIsoMergeQueue()
        {
            if(!_isoMergeActive || _isoMergeFrameStamp != _frameCounter)
            {
                _isoMergeActive = false;
                _isoMergeQueue.Clear();
                _isoMergeHandoff.Clear();
                return _isoMergeHandoff;
            }

            _isoMergeActive = false;
            _isoMergeHandoff.Clear();
            _isoMergeHandoff.AddRange(_isoMergeQueue);
            _isoMergeQueue.Clear();
            return _isoMergeHandoff;
        }

        // One store for every rendered map's baked chunks; keys are
        // (map, chunkX, chunkY) and the byte budget is shared across maps, so
        // total GPU memory for bakes is bounded by the budget alone.
        private readonly TileMapChunkCache _chunkCache = new(TileMapChunkCache.DefaultBudgetBytes);

        // Per-map chunk-cache bookkeeping: the render signature the chunks were
        // baked against and the ruleset instance behind them (a reloaded
        // ruleset — file mtime change — swaps the instance, which must treat
        // the whole map as dirty).
        private readonly Dictionary<Map, MapChunkState> _chunkStates = new();

        private long _frameCounter;
        private GraphicsDevice? _bakeDevice;
        private SpriteBatch? _bakeBatch;

        // Scratch reused by the per-frame dirty drain (no per-frame allocation).
        private readonly List<MapCellRect> _drainedRects = new();

        private sealed class MapChunkState
        {
            public MapSignature Signature;
            public TileRuleset? LastRuleset;
        }

        private readonly record struct MapSignature(
            int Width,
            int Height,
            int TileSize,
            string TileSetPath,
            MapGridType GridType,
            float OriginX,
            float OriginY,
            // Spritesheet binding: pitch changes must rebake even when the
            // texture path is unchanged.
            TileSheetMetrics SprSheet,
            // Sheet-textured maps have no TileSetPath; the .sprsheet key then
            // identifies the texture so swapping sheets re-bakes chunks.
            string? SheetPath,
            // Defense in depth: TileProperties mutations bump this stamp, so
            // even a future in-place mutation that bypasses the Map mutators
            // invalidates baked chunks on the next frame.
            int TilePropertiesVersion);

        /// <summary>Advances the global tile-animation clock (call once per update with the scene delta).</summary>
        public void AdvanceAnimation(float deltaTime)
        {
            if (float.IsNaN(deltaTime) || float.IsInfinity(deltaTime) || deltaTime <= 0f)
                return;

            // Clamp huge deltas (alt-tab stalls) so non-looping animations do
            // not jump straight to their last frame.
            _animationTotalSeconds += Math.Min(deltaTime, 1f);
        }

        public void Render(SpriteBatch sb, ContentManager cm, IEnumerable<Map> maps)
        {
            if(maps == null || sb == null || cm == null)
                return;

            var sortedMaps = maps
                .Where(m => m != null)
                .OrderBy(m => m.LayerOrder)
                .ToList();

            // Depth-merge frame reset: stale cells from a previous frame are
            // dropped (the sprite pass either drained them or never ran), then
            // the merge activates only when a sprite pass is expected AND every
            // map in the scene is isometric — a non-iso map would keep its
            // legacy draw-direct position (before all sprites) while iso cells
            // interleaved after it, breaking LayerOrder for mixed scenes.
            // Enqueues stamp the queue with the frame counter (bumped below),
            // and a drain only accepts a current-frame stamp.
            _frameCounter++;
            _isoMergeQueue.Clear();
            _isoMergeSeq = 0;
            _isoMergeActive = ShouldActivateIsoMerge(_isoMergeDrain, sortedMaps);
            _isoMergeFrameStamp = _isoMergeActive ? _frameCounter : 0;

            if (!ChunkedCachingEnabled && _bakeDevice != null)
            {
                // Toggle turned off: drop every device-bound bake resource so
                // no render targets linger.
                DisposeBakePipeline();
            }

            // Maps removed from the scene must not keep baked chunks (or GPU
            // targets) alive.
            PruneRemovedMaps(sortedMaps);

            foreach(var map in sortedMaps)
            {
                // A sheet-bound map (no TileSetPath, .sprsheet key present)
                // takes its tileset texture from the sheet asset; genuinely
                // unbound maps still skip.
                bool sheetTextured = string.IsNullOrEmpty(map.TileSetPath) && !string.IsNullOrWhiteSpace(map.SprSheetPath);
                if((string.IsNullOrEmpty(map.TileSetPath) && !sheetTextured) || map.Grid == null || !map.IsEnabled)
                    continue;

                Texture2D tilesetTexture = sheetTextured
                    ? GetOrLoadSheetTexture(cm, map)
                    : GetOrLoadTexture(cm, map.TileSetPath);
                if(tilesetTexture == null)
                    continue;

                int tileSize = map.TileSize > 0 ? map.TileSize : 32;
                // Spritesheet-bound maps slice by the sheet's computed cell
                // grid (the effective column count also feeds ruleset template
                // math); legacy maps keep uniform TileSize slicing.
                int textureColumns;
                var effectiveMetrics = GetEffectiveMetrics(map);
                if (effectiveMetrics.IsSpritesheet)
                {
                    (textureColumns, _) = Spritesheet.ComputeGrid(
                        effectiveMetrics.CellWidth,
                        effectiveMetrics.CellHeight,
                        effectiveMetrics.Spacing,
                        effectiveMetrics.Margin,
                        tilesetTexture.Width,
                        tilesetTexture.Height);
                }
                else
                {
                    textureColumns = tilesetTexture.Width / tileSize;
                }

                if(textureColumns <= 0)
                    textureColumns = 1;

                // Smart tiling (Phase 4b): the map's ruleset governs cells whose
                // custom int matches a family; everything else keeps the plain
                // TileProperties mapping. Null when no ruleset is bound/loadable.
                TileRuleset? ruleset = GetRuleset(map, cm);

                int width = map.Width;
                int height = map.Height;

                // Maps draw at their authored world-space origin; cell (0,0) lands on
                // Origin instead of the world origin. Parallax (ScrollFactor) needs a
                // camera context this render system does not have yet — TODO: apply
                // map.ScrollFactor relative to the active camera once a camera/parallax
                // context is plumbed into Render().
                float originX = map.Origin.X;
                float originY = map.Origin.Y;

                if (UseChunkedPath(ChunkedCachingEnabled, map, _isoMergeActive))
                {
                    EnsureBakeDevice(sb.GraphicsDevice);
                    EnsureChunkState(map, ruleset, width, height, tileSize, originX, originY);

                    // True = the chunked path drew the map. False = the map is
                    // over the bake budget (would thrash the LRU without a
                    // camera/view signal to cull by) — fall back per-cell.
                    if (TryRenderChunked(sb, map, ruleset, tilesetTexture, tileSize, textureColumns, width, height, originX, originY, _animationTotalSeconds))
                        continue;

                    // Dirty rects were not consumed on that path; drain them
                    // below with the legacy path so the map's queue stays clean.
                }

                map.DrainRenderDirty(_drainedRects, out _);

                switch (map.GridType)
                {
                    case MapGridType.Isometric:
                        RenderIsometric(sb, map, ruleset, tilesetTexture, tileSize, textureColumns, width, height, originX, originY, _animationTotalSeconds,
                            mergeSink: _isoMergeActive ? _isoMergeQueue : null);
                        break;
                    case MapGridType.DualGrid:
                        RenderDualGrid(sb, map, ruleset, tilesetTexture, tileSize, textureColumns, width, height, originX, originY, _animationTotalSeconds);
                        break;
                    default:
                        RenderSquare(sb, map, ruleset, tilesetTexture, tileSize, textureColumns, width, height, originX, originY, _animationTotalSeconds);
                        break;
                }
            }
        }

        // ------------------------------------------------------------------
        // Phase 6a chunked render caching
        // ------------------------------------------------------------------

        /// <summary>
        /// Renders the map through baked chunk targets. False when the map's
        /// full bake would exceed the shared byte budget — without a camera or
        /// view signal in <see cref="Render"/>, every drawn chunk must stay
        /// cached for the whole frame, so an over-budget map would thrash the
        /// LRU and re-bake every frame; those maps keep the per-cell path.
        /// </summary>
        private bool TryRenderChunked(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime)
        {
            // Lattice units: cells for square/iso, display tiles for dual
            // (the dual renderer draws the inclusive (w+1) × (h+1) range).
            bool dual = map.GridType == MapGridType.DualGrid;
            int latticeCols = dual ? width + 1 : width;
            int latticeRows = dual ? height + 1 : height;
            if (latticeCols <= 0 || latticeRows <= 0)
                return true; // nothing to draw

            var (chunkCols, chunkRows) = TileChunkMath.ChunkLattice(latticeCols, latticeRows);
            var maxBounds = TileChunkMath.ChunkQuadBounds(map.GridType, 0, 0, latticeCols, latticeRows, tileSize, tileSize);
            var maxChunkBytes = (long)(Math.Ceiling(maxBounds.MaxX) - Math.Floor(maxBounds.MinX))
                                * (long)(Math.Ceiling(maxBounds.MaxY) - Math.Floor(maxBounds.MinY)) * 4;
            if ((long)chunkCols * chunkRows * maxChunkBytes > _chunkCache.BudgetBytes)
                return false;

            ConsumeDirtyChunks(map, map.GridType, width, height);

            switch (map.GridType)
            {
                case MapGridType.Isometric:
                    RenderIsometricChunked(sb, map, ruleset, tileset, tileSize, textureColumns, width, height, originX, originY, animationTime);
                    break;
                case MapGridType.DualGrid:
                    RenderDualGridChunked(sb, map, ruleset, tileset, tileSize, textureColumns, width, height, originX, originY, animationTime);
                    break;
                default:
                    RenderSquareChunked(sb, map, ruleset, tileset, tileSize, textureColumns, width, height, originX, originY, animationTime);
                    break;
            }

            return true;
        }

        /// <summary>
        /// Square projection chunks: bake per chunk, draw one quad per chunk in
        /// chunk row-major order (square cells never overlap, so the quad order
        /// cannot affect pixels), then animated cells per-cell on top.
        /// </summary>
        private void RenderSquareChunked(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime)
        {
            var (chunkCols, chunkRows) = TileChunkMath.ChunkLattice(width, height);
            for (var cy = 0; cy < chunkRows; cy++)
            {
                for (var cx = 0; cx < chunkCols; cx++)
                {
                    if (TryBakeChunk(sb, map, ruleset, tileset, tileSize, textureColumns, MapGridType.Square, width, height, originX, originY, animationTime, cx, cy, forceRebake: false, out var entry)
                        && entry is { Target: not null })
                    {
                        sb.Draw(entry.Target, entry.QuadDest, map.RenderColor);
                    }
                }
            }

            DrawOverlayCells(sb, map, ruleset, tileset, tileSize, textureColumns, MapGridType.Square, width, height, originX, originY, animationTime);
        }

        /// <summary>
        /// Isometric chunks: same bake-and-quad flow, quads in chunk row-major
        /// order so the original row-major occlusion holds across chunk seams.
        /// Chunks containing animated cells re-bake every frame (with the
        /// current animation frame baked in) — overlaying animated cells on top
        /// of the quads would break occlusion order, because iso tile quads
        /// overlap and later rows must draw over earlier animated cells.
        /// </summary>
        private void RenderIsometricChunked(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime)
        {
            var (chunkCols, chunkRows) = TileChunkMath.ChunkLattice(width, height);
            for (var cy = 0; cy < chunkRows; cy++)
            {
                for (var cx = 0; cx < chunkCols; cx++)
                {
                    _chunkCache.TryGetEntry(map, cx, cy, out var existing);
                    var forceRebake = existing?.RebakesEveryFrame == true;
                    if (TryBakeChunk(sb, map, ruleset, tileset, tileSize, textureColumns, MapGridType.Isometric, width, height, originX, originY, animationTime, cx, cy, forceRebake, out var entry)
                        && entry is { Target: not null })
                    {
                        sb.Draw(entry.Target, entry.QuadDest, map.RenderColor);
                    }
                }
            }
        }

        /// <summary>
        /// DualGrid chunks over the inclusive (w+1) × (h+1) display-tile
        /// lattice, quads in chunk row-major order, then animated display
        /// tiles per-cell on top (dual quads touch but never overlap).
        /// </summary>
        private void RenderDualGridChunked(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime)
        {
            var (chunkCols, chunkRows) = TileChunkMath.ChunkLattice(width + 1, height + 1);
            for (var cy = 0; cy < chunkRows; cy++)
            {
                for (var cx = 0; cx < chunkCols; cx++)
                {
                    if (TryBakeChunk(sb, map, ruleset, tileset, tileSize, textureColumns, MapGridType.DualGrid, width + 1, height + 1, originX, originY, animationTime, cx, cy, forceRebake: false, out var entry)
                        && entry is { Target: not null })
                    {
                        sb.Draw(entry.Target, entry.QuadDest, map.RenderColor);
                    }
                }
            }

            DrawOverlayCells(sb, map, ruleset, tileset, tileSize, textureColumns, MapGridType.DualGrid, width + 1, height + 1, originX, originY, animationTime);
        }

        /// <summary>
        /// Draws the cells a chunk's bake excluded (square/dual animated tiles)
        /// per-cell on top of the chunk quads, in chunk order. Their dest rects
        /// never overlap other tiles' quads, so this is pixel-identical to the
        /// per-cell path while animated tiles keep animating.
        /// </summary>
        private void DrawOverlayCells(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            MapGridType type,
            int latticeCols,
            int latticeRows,
            float originX,
            float originY,
            float animationTime)
        {
            var (chunkCols, chunkRows) = TileChunkMath.ChunkLattice(latticeCols, latticeRows);
            for (var cy = 0; cy < chunkRows; cy++)
            {
                for (var cx = 0; cx < chunkCols; cx++)
                {
                    if (!_chunkCache.TryGetEntry(map, cx, cy, out var entry) || entry == null || entry.OverlayCells.Count == 0)
                        continue;

                    foreach (var cell in entry.OverlayCells)
                    {
                        if (type == MapGridType.DualGrid)
                        {
                            DrawDualDisplayCell(sb, map, ruleset, tileset, tileSize, textureColumns, cell.X, cell.Y, originX, originY, animationTime, offsetX: 0, offsetY: 0, recordAnimated: null, out _, map.RenderColor);
                        }
                        else
                        {
                            DrawSquareCell(sb, map, ruleset, tileset, tileSize, textureColumns, cell.X, cell.Y, originX, originY, animationTime, offsetX: 0, offsetY: 0, recordAnimated: null, out _, map.RenderColor);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Bakes chunk (cx, cy) if it has no usable target and returns its
        /// cache entry. False when the chunk could not get a render target
        /// under the byte budget — that chunk's cells were drawn per-cell
        /// directly to <paramref name="sb"/> instead (pixel-identical, just
        /// uncached).
        ///
        /// Bake mechanics: the map's <c>Origin</c> is baked into the target.
        /// Each cell draws at <c>round(Origin + p) − round(Origin + chunkMin)</c>
        /// inside the target and the entry's <see cref="TileMapChunkCache.ChunkEntry.QuadDest"/>
        /// is <c>round(Origin + chunkMin)</c>, so drawing the quad reproduces
        /// the per-cell path's exact integer dest rects.
        /// </summary>
        private bool TryBakeChunk(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            MapGridType type,
            int latticeCols,
            int latticeRows,
            float originX,
            float originY,
            float animationTime,
            int cx,
            int cy,
            bool forceRebake,
            out TileMapChunkCache.ChunkEntry? entry)
        {
            entry = null;

            _chunkCache.TryGetEntry(map, cx, cy, out var existing);
            RenderTarget2D? reuseTarget = null;
            if (existing != null)
            {
                // Device-context loss guard: a lost target's contents are gone.
                if (existing.Target is { IsContentLost: true })
                {
                    _chunkCache.Remove(map, cx, cy);
                }
                else if (!forceRebake)
                {
                    existing.LastUseFrame = _frameCounter;
                    _chunkCache.Touch(map, cx, cy, _frameCounter);
                    entry = existing;
                    return true;
                }
                else if (existing.Target != null)
                {
                    // Per-frame rebake (iso animated chunks): redraw into the
                    // SAME target instead of reallocating GPU memory each frame.
                    reuseTarget = existing.Target;
                }
            }

            var chunkRect = TileChunkMath.ChunkCellRect(cx, cy, latticeCols, latticeRows);
            if (chunkRect.Width <= 0 || chunkRect.Height <= 0)
                return true; // nothing in this chunk (empty lattice overlap)

            var bounds = TileChunkMath.ChunkQuadBounds(type, cx, cy, latticeCols, latticeRows, tileSize, tileSize);
            var destX = (int)MathF.Round(originX + bounds.MinX);
            var destY = (int)MathF.Round(originY + bounds.MinY);
            var destW = (int)MathF.Round(originX + bounds.MaxX) - destX;
            var destH = (int)MathF.Round(originY + bounds.MaxY) - destY;
            if (destW <= 0 || destH <= 0)
                return true;

            var device = sb.GraphicsDevice;
            var target = reuseTarget;
            if (target == null)
            {
                target = _chunkCache.CreateTarget(map, cx, cy, device, destW, destH, _frameCounter);
                if (target == null)
                {
                    // Budget refusal: draw this chunk's cells directly this frame.
                    DrawCellsLive(sb, map, ruleset, tileset, tileSize, textureColumns, type, chunkRect, originX, originY, animationTime);
                    return false;
                }
            }

            var overlayCells = new List<MapCell>();
            int drawn;
            bool animatedFound = false;
            var savedViewport = device.Viewport;
            var savedScissor = device.ScissorRectangle;
            var savedTargets = device.GetRenderTargets();
            try
            {
                // Bakes use a private SpriteBatch: the caller's batch is open
                // (deferred) and must not flush into the chunk target.
                if (savedTargets.Length == 0)
                    device.SetRenderTarget(target);
                else
                    device.SetRenderTargets(target);
                // Chunk targets hold only authored tiles: clear to transparent so
                // empty cells show the scene/camera background instead of the
                // GPU's uninitialized (black) surface.
                device.Clear(Color.Transparent);
                _bakeBatch!.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp);
                switch (type)
                {
                    case MapGridType.Isometric:
                        drawn = DrawIsometricCellRange(
                            _bakeBatch, map, ruleset, tileset, tileSize, textureColumns,
                            chunkRect.X, chunkRect.X + chunkRect.Width, chunkRect.Y, chunkRect.Y + chunkRect.Height,
                            originX, originY, animationTime, -destX, -destY,
                            recordAnimated: null, out animatedFound, drawColorOverride: Color.White);
                        break;
                    case MapGridType.DualGrid:
                        drawn = DrawDualDisplayRange(
                            _bakeBatch, map, ruleset, tileset, tileSize, textureColumns,
                            chunkRect.X, chunkRect.X + chunkRect.Width, chunkRect.Y, chunkRect.Y + chunkRect.Height,
                            originX, originY, animationTime, -destX, -destY,
                            overlayCells, out animatedFound, Color.White);
                        break;
                    default:
                        drawn = DrawSquareCellRange(
                            _bakeBatch, map, ruleset, tileset, tileSize, textureColumns,
                            chunkRect.X, chunkRect.X + chunkRect.Width, chunkRect.Y, chunkRect.Y + chunkRect.Height,
                            originX, originY, animationTime, -destX, -destY,
                            overlayCells, out animatedFound, Color.White);
                        break;
                }

                _bakeBatch.End();
            }
            finally
            {
                // Restore exactly what the host had bound (back buffer for all
                // current hosts), and undo SetRenderTarget's viewport/scissor
                // rewiring: hosts render through a letterboxed game viewport
                // that must survive the bake untouched.
                if (savedTargets.Length == 0)
                    device.SetRenderTarget(null);
                else
                    device.SetRenderTargets(savedTargets);
                device.Viewport = savedViewport;
                device.ScissorRectangle = savedScissor;
            }

            var quadDest = new Rectangle(destX, destY, destW, destH);
            if (drawn == 0 && overlayCells.Count == 0)
            {
                // Empty chunk: keep a target-less entry so it is not re-baked
                // every frame, but never draw it. Register replaces (and
                // disposes) whatever target the old entry held.
                if (!ReferenceEquals(reuseTarget, target))
                    target.Dispose();
                entry = _chunkCache.Register(map, cx, cy, target: null, quadDest, rebakesEveryFrame: false, overlayCells, _frameCounter);
                return true;
            }

            // Iso chunks with animated cells change every frame; rebake them
            // per frame with the live animation frame (see RenderIsometricChunked).
            var rebakesEveryFrame = type == MapGridType.Isometric && animatedFound;
            entry = _chunkCache.Register(map, cx, cy, target, quadDest, rebakesEveryFrame, overlayCells, _frameCounter);
            return true;
        }

        /// <summary>Draws a chunk's cells per-cell (budget-refusal fallback) with plain legacy semantics.</summary>
        private void DrawCellsLive(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            MapGridType type,
            MapCellRect chunkRect,
            float originX,
            float originY,
            float animationTime)
        {
            switch (type)
            {
                case MapGridType.Isometric:
                    DrawIsometricCellRange(sb, map, ruleset, tileset, tileSize, textureColumns,
                        chunkRect.X, chunkRect.X + chunkRect.Width, chunkRect.Y, chunkRect.Y + chunkRect.Height,
                        originX, originY, animationTime, 0, 0, null, out _, drawColorOverride: map.RenderColor);
                    break;
                case MapGridType.DualGrid:
                    DrawDualDisplayRange(sb, map, ruleset, tileset, tileSize, textureColumns,
                        chunkRect.X, chunkRect.X + chunkRect.Width, chunkRect.Y, chunkRect.Y + chunkRect.Height,
                        originX, originY, animationTime, 0, 0, null, out _, map.RenderColor);
                    break;
                default:
                    DrawSquareCellRange(sb, map, ruleset, tileset, tileSize, textureColumns,
                        chunkRect.X, chunkRect.X + chunkRect.Width, chunkRect.Y, chunkRect.Y + chunkRect.Height,
                        originX, originY, animationTime, 0, 0, null, out _, map.RenderColor);
                    break;
            }
        }

        /// <summary>
        /// Translates the map's queued dirty cell rects into chunk invalidation.
        /// Map queues RAW logical-cell rects (projection-agnostic); the
        /// projection decides which lattice units re-resolve:
        /// - square/iso: smart tiling samples the 4-neighbourhood, so a changed
        ///   cell can change its neighbours' display — expand by one cell.
        /// - dual: a changed cell is a corner of the display tiles at
        ///   (x..x+1, y..y+1) — extend right/down by one display tile.
        /// </summary>
        private void ConsumeDirtyChunks(Map map, MapGridType type, int width, int height)
        {
            if (!map.DrainRenderDirty(_drainedRects, out var allDirty))
                return;

            if (allDirty)
            {
                _chunkCache.RemoveMap(map);
                _drainedRects.Clear();
                return;
            }

            bool dual = type == MapGridType.DualGrid;
            int latticeCols = dual ? width + 1 : width;
            int latticeRows = dual ? height + 1 : height;

            foreach (var rect in _drainedRects)
            {
                var unitX = dual ? rect.X : rect.X - 1;
                var unitY = dual ? rect.Y : rect.Y - 1;
                var unitW = dual ? rect.Width + 1 : rect.Width + 2;
                var unitH = dual ? rect.Height + 1 : rect.Height + 2;

                var range = TileChunkMath.ChunksForLatticeRect(unitX, unitY, unitW, unitH, latticeCols, latticeRows);
                for (var cy = range.MinChunkY; cy <= range.MaxChunkY; cy++)
                {
                    for (var cx = range.MinChunkX; cx <= range.MaxChunkX; cx++)
                    {
                        _chunkCache.Remove(map, cx, cy);
                    }
                }
            }

            _drainedRects.Clear();
        }

        private void EnsureChunkState(Map map, TileRuleset? ruleset, int width, int height, int tileSize, float originX, float originY)
        {
            var signature = new MapSignature(
                width, height, tileSize, map.TileSetPath, map.GridType, originX, originY,
                // Effective metrics: authored values, else the bound sheet's own
                // grid (a sheet-side pitch change must rebake too).
                GetEffectiveMetrics(map),
                string.IsNullOrEmpty(map.TileSetPath) ? map.SprSheetPath : null,
                map.TilePropertiesVersion);
            if (!_chunkStates.TryGetValue(map, out var state))
            {
                state = new MapChunkState { Signature = signature, LastRuleset = ruleset };
                _chunkStates[map] = state;
                return;
            }

            // Any baked-affecting map change (size, tile size, sheet, projection,
            // origin — queued as full-dirty by Map) or a reloaded ruleset (the
            // ruleset cache swaps instances on file mtime change) invalidates
            // every baked chunk of the map.
            if (state.Signature != signature || !ReferenceEquals(state.LastRuleset, ruleset))
            {
                _chunkCache.RemoveMap(map);
                state.Signature = signature;
                state.LastRuleset = ruleset;
            }
        }

        private void PruneRemovedMaps(List<Map> currentMaps)
        {
            if (_chunkStates.Count == 0 && _sheetBindings.Count == 0)
                return;

            HashSet<Map>? doomed = null;
            CollectDeadMaps(currentMaps, _chunkStates.Keys, ref doomed);
            CollectDeadMaps(currentMaps, _sheetBindings.Keys, ref doomed);

            if (doomed == null)
                return;

            foreach (var map in doomed)
            {
                _chunkCache.RemoveMap(map);
                _chunkStates.Remove(map);
                _sheetBindings.Remove(map);
            }
        }

        // Shared dead-map scan for the per-map caches (reference-keyed).
        private static void CollectDeadMaps(List<Map> currentMaps, ICollection<Map> tracked, ref HashSet<Map>? doomed)
        {
            foreach (var map in tracked)
            {
                bool alive = false;
                foreach (var current in currentMaps)
                {
                    if (ReferenceEquals(current, map))
                    {
                        alive = true;
                        break;
                    }
                }

                if (!alive)
                    (doomed ??= new HashSet<Map>()).Add(map);
            }
        }

        private void EnsureBakeDevice(GraphicsDevice device)
        {
            if (ReferenceEquals(_bakeDevice, device) && _bakeBatch != null)
                return;

            // Render targets are device-bound: never reuse them across devices.
            DisposeBakePipeline();
            _bakeDevice = device;
            _bakeBatch = new SpriteBatch(device);
            device.DeviceReset += OnBakeDeviceReset;
        }

        private void OnBakeDeviceReset(object? sender, EventArgs e)
        {
            // Target CONTENT is lost on device reset — drop every baked chunk
            // (targets stay device-keyed to this same GraphicsDevice instance;
            // a device swap goes through EnsureBakeDevice instead).
            _chunkCache.Clear();
        }

        private void DisposeBakePipeline()
        {
            if (_bakeDevice != null)
            {
                _bakeDevice.DeviceReset -= OnBakeDeviceReset;
            }

            _bakeDevice = null;
            _bakeBatch?.Dispose();
            _bakeBatch = null;
            _chunkCache.Clear();
        }

        // ------------------------------------------------------------------
        // Cell drawing — the single draw code path for bakes, overlays, chunk
        // fallbacks and the legacy per-cell paths.
        // ------------------------------------------------------------------

        /// <summary>
        /// Square projection — the legacy path, plus Phase 4b smart tiling:
        /// logical cell (x, y) resolves to a sheet tile via the ruleset family
        /// (when one governs its custom int), falling back to TileProperties,
        /// and draws at Origin + (x, y) * tileSize. Column-major order (x
        /// outer, y inner) as the legacy loop.
        /// </summary>
        private void RenderSquare(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tilesetTexture,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime)
        {
            DrawSquareCellRange(sb, map, ruleset, tilesetTexture, tileSize, textureColumns,
                0, width, 0, height, originX, originY, animationTime, offsetX: 0, offsetY: 0,
                recordAnimated: null, out _, map.RenderColor);
        }

        /// <summary>
        /// 2:1 diamond projection (MapGridMath.CellToWorld): the tile quad for
        /// logical cell (x, y) is the W×H bounding box whose top-left is
        /// Origin + ((x−y)·w/2, (x+y)·h/2). Requires a 2:1 diamond-authored
        /// tilesheet. Draw order is row-major (y outer, x inner) so lower rows
        /// occlude upper rows. Smart tiling (Phase 4b) resolves family cells
        /// through the ruleset like the square path.
        /// </summary>
        private void RenderIsometric(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tilesetTexture,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime,
            List<IsoTileDraw>? mergeSink = null)
        {
            DrawIsometricCellRange(sb, map, ruleset, tilesetTexture, tileSize, textureColumns,
                0, width, 0, height, originX, originY, animationTime, offsetX: 0, offsetY: 0,
                recordAnimated: null, out _, mergeSink, map.RenderColor);
        }

        /// <summary>
        /// DualGrid projection: display tiles are offset half a tile from the
        /// logical lattice and each one resolves from its 4 surrounding logical
        /// cells (TL, TR, BL, BR) into the 16-slot dual layout index
        /// (TL&lt;&lt;3)|(TR&lt;&lt;2)|(BL&lt;&lt;1)|BR — a logical cell is filled when its
        /// custom int is non-zero. The tilesheet must be authored as those 16
        /// slots in row-major order; slot 0 (all empty) draws nothing. The
        /// logical grid [0, w) × [0, h) needs display tiles (0..w, 0..h)
        /// inclusive, hence the inclusive loops.
        /// Smart tiling (Phase 4b): when the map has a ruleset with a dual
        /// family, the first filled logical corner whose custom int is governed
        /// by a dual-mode family resolves the display tile through that family
        /// (template + overrides + variants); other display tiles keep the
        /// legacy slot → sheet-slot mapping.
        /// </summary>
        private void RenderDualGrid(
            SpriteBatch sb,
            Map map,
            TileRuleset? ruleset,
            Texture2D tilesetTexture,
            int tileSize,
            int textureColumns,
            int width,
            int height,
            float originX,
            float originY,
            float animationTime)
        {
            DrawDualDisplayRange(sb, map, ruleset, tilesetTexture, tileSize, textureColumns,
                0, width + 1, 0, height + 1, originX, originY, animationTime, offsetX: 0, offsetY: 0,
                recordAnimated: null, out _, map.RenderColor);
        }

        /// <summary>
        /// Square cells [x0,x1) × [y0,y1) in the legacy column-major order.
        /// <paramref name="offsetX"/>/<paramref name="offsetY"/> shift the
        /// rounded world dest rects: 0 for live draws, the negated chunk-quad
        /// top-left for bakes (adding an integer commutes with rounding, so the
        /// bake reproduces the per-cell dest rects exactly).
        /// <paramref name="recordAnimated"/> non-null = bake mode: animated
        /// cells are appended to the list instead of drawn (excluded from the
        /// bake — their source rect changes every animation frame). Returns the
        /// number of draws issued.
        /// </summary>
        private int DrawSquareCellRange(
            SpriteBatch batch,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int x0,
            int x1,
            int y0,
            int y1,
            float originX,
            float originY,
            float animationTime,
            int offsetX,
            int offsetY,
            List<MapCell>? recordAnimated,
            out bool animatedFound,
            Color drawColor)
        {
            animatedFound = false;
            var drawn = 0;
            for (var x = x0; x < x1; x++)
            {
                for (var y = y0; y < y1; y++)
                {
                    var drew = DrawSquareCell(batch, map, ruleset, tileset, tileSize, textureColumns,
                        x, y, originX, originY, animationTime, offsetX, offsetY, recordAnimated, out var cellAnimated, drawColor);
                    animatedFound |= cellAnimated;
                    if (drew)
                        drawn++;
                }
            }

            return drawn;
        }

        /// <summary>Single square cell (inner body shared by bakes and live draws).</summary>
        private bool DrawSquareCell(
            SpriteBatch batch,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int x,
            int y,
            float originX,
            float originY,
            float animationTime,
            int offsetX,
            int offsetY,
            List<MapCell>? recordAnimated,
            out bool animatedFound,
            Color drawColor)
        {
            animatedFound = false;
            if (!TileDisplayResolver.TryResolveBaseTile(map, ruleset, map.GetGridValue(x, y), x, y, textureColumns, out var baseTile))
                return false;

            if (TileDisplayResolver.IsAnimatedTile(ruleset, baseTile))
            {
                animatedFound = true;
                if (recordAnimated != null)
                {
                    recordAnimated.Add(new MapCell(x, y));
                    return false;
                }
            }

            var destRect = new Rectangle(
                (int)MathF.Round(originX + x * tileSize) + offsetX,
                (int)MathF.Round(originY + y * tileSize) + offsetY,
                tileSize,
                tileSize);

            batch.Draw(tileset, destRect,
                TileDisplayResolver.SourceRect(TileDisplayResolver.AnimatedIndex(ruleset, baseTile, animationTime), tileSize, textureColumns, tileset.Width, tileset.Height, GetEffectiveMetrics(map)),
                drawColor);
            return true;
        }

        /// <summary>
        /// Isometric cells [x0,x1) × [y0,y1) in the legacy row-major order (y
        /// outer, x inner — lower rows occlude upper rows). With a non-null
        /// <paramref name="mergeSink"/> the cells are queued for the depth merge
        /// instead of drawn (they sort by center world Y in the sprite pass; iso
        /// diamonds never overlap each other, so re-keying them cannot break
        /// tile-vs-tile occlusion).
        /// <paramref name="recordAnimated"/> stays null everywhere: iso bakes
        /// draw animated cells with the live frame (order inside the chunk must
        /// match the per-cell path exactly) and flag them via
        /// <paramref name="animatedFound"/> so the chunk re-bakes every frame.
        /// </summary>
        private int DrawIsometricCellRange(
            SpriteBatch batch,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int x0,
            int x1,
            int y0,
            int y1,
            float originX,
            float originY,
            float animationTime,
            int offsetX,
            int offsetY,
            List<MapCell>? recordAnimated,
            out bool animatedFound,
            List<IsoTileDraw>? mergeSink = null,
            Color? drawColorOverride = null)
        {
            var drawColor = drawColorOverride ?? map.RenderColor;
            animatedFound = false;
            var drawn = 0;
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var drew = DrawIsoCell(batch, map, ruleset, tileset, tileSize, textureColumns,
                        x, y, originX, originY, animationTime, offsetX, offsetY, recordAnimated, out var cellAnimated, mergeSink, drawColor);
                    animatedFound |= cellAnimated;
                    if (drew)
                        drawn++;
                }
            }

            return drawn;
        }

        /// <summary>Single isometric cell (inner body shared by bakes and live draws). With a non-null <paramref name="mergeSink"/> the draw is queued for the depth merge instead (doc 27 §4): the key is the UNROUNDED diamond-center world Y (<c>Origin + topLeft.Y + h/2</c>) so an entity snapped to the cell center ties exactly with its own tile.</summary>
        private bool DrawIsoCell(
            SpriteBatch batch,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int x,
            int y,
            float originX,
            float originY,
            float animationTime,
            int offsetX,
            int offsetY,
            List<MapCell>? recordAnimated,
            out bool animatedFound,
            List<IsoTileDraw>? mergeSink = null,
            Color? drawColorOverride = null)
        {
            var drawColor = drawColorOverride ?? map.RenderColor;
            animatedFound = false;
            if (!TileDisplayResolver.TryResolveBaseTile(map, ruleset, map.GetGridValue(x, y), x, y, textureColumns, out var baseTile))
                return false;

            if (TileDisplayResolver.IsAnimatedTile(ruleset, baseTile))
            {
                animatedFound = true;
                if (recordAnimated != null)
                {
                    recordAnimated.Add(new MapCell(x, y));
                    return false;
                }
            }

            var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, x, y, tileSize, tileSize);
            var destRect = new Rectangle(
                (int)MathF.Round(originX + topLeft.X) + offsetX,
                (int)MathF.Round(originY + topLeft.Y) + offsetY,
                tileSize,
                tileSize);
            var sourceRect = TileDisplayResolver.SourceRect(TileDisplayResolver.AnimatedIndex(ruleset, baseTile, animationTime), tileSize, textureColumns, tileset.Width, tileset.Height, GetEffectiveMetrics(map));

            if(mergeSink != null)
            {
                // Depth merge (doc 27 §4): enqueue with the painter's key — the
                // diamond center's authored world Y — and let the sprite pass
                // interleave this with world sprites (IsoDrawMerge.BuildOrder).
                mergeSink.Add(new IsoTileDraw(
                    _isoMergeSeq++,
                    IsoDrawMerge.TileKey(originY, topLeft.Y, offsetY, tileSize),
                    tileset,
                    destRect,
                    sourceRect));
                return true;
            }

            batch.Draw(tileset, destRect, sourceRect, drawColor);
            return true;
        }

        /// <summary>
        /// DualGrid display tiles [dx0,dx1) × [dy0,dy1) in the legacy order (dy
        /// outer, dx inner), including the slot-0 skip. Bake mode records
        /// animated display tiles into <paramref name="recordAnimated"/>.
        /// </summary>
        private int DrawDualDisplayRange(
            SpriteBatch batch,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int dx0,
            int dx1,
            int dy0,
            int dy1,
            float originX,
            float originY,
            float animationTime,
            int offsetX,
            int offsetY,
            List<MapCell>? recordAnimated,
            out bool animatedFound,
            Color drawColor)
        {
            animatedFound = false;
            var drawn = 0;
            for (var dy = dy0; dy < dy1; dy++)
            {
                for (var dx = dx0; dx < dx1; dx++)
                {
                    var drew = DrawDualDisplayCell(batch, map, ruleset, tileset, tileSize, textureColumns,
                        dx, dy, originX, originY, animationTime, offsetX, offsetY, recordAnimated, out var cellAnimated, drawColor);
                    animatedFound |= cellAnimated;
                    if (drew)
                        drawn++;
                }
            }

            return drawn;
        }

        /// <summary>Single DualGrid display tile (inner body shared by bakes, overlays and live draws).</summary>
        private bool DrawDualDisplayCell(
            SpriteBatch batch,
            Map map,
            TileRuleset? ruleset,
            Texture2D tileset,
            int tileSize,
            int textureColumns,
            int dx,
            int dy,
            float originX,
            float originY,
            float animationTime,
            int offsetX,
            int offsetY,
            List<MapCell>? recordAnimated,
            out bool animatedFound,
            Color drawColor)
        {
            animatedFound = false;
            MapGridMath.DualCornerCells(dx, dy, out var tl, out var tr, out var bl, out var br);

            // Smart-tiling attempt: a dual-mode family governing one of
            // the four corner cells owns this display tile.
            if (TileDisplayResolver.TryResolveBaseDualTile(map, ruleset, tl, tr, bl, br, dx, dy, textureColumns, out var familyBase))
            {
                if (TileDisplayResolver.IsAnimatedTile(ruleset, familyBase))
                {
                    animatedFound = true;
                    if (recordAnimated != null)
                    {
                        recordAnimated.Add(new MapCell(dx, dy));
                        return false;
                    }
                }

                batch.Draw(tileset, DualDestRect(originX, originY, dx, dy, tileSize, offsetX, offsetY),
                    TileDisplayResolver.SourceRect(TileDisplayResolver.AnimatedIndex(ruleset, familyBase, animationTime), tileSize, textureColumns, tileset.Width, tileset.Height, GetEffectiveMetrics(map)),
                    drawColor);
                return true;
            }

            int slot = MapGridMath.DualSlotIndex(
                map.GetGridValue(tl.X, tl.Y) != 0,
                map.GetGridValue(tr.X, tr.Y) != 0,
                map.GetGridValue(bl.X, bl.Y) != 0,
                map.GetGridValue(br.X, br.Y) != 0);
            if (slot == 0)
                return false;

            // Phase 5: legacy dual slots remap through the ruleset's
            // animations too (a ruleset may animate a tile the legacy
            // path draws); without a ruleset there is no animation
            // source and the index passes through untouched.
            if (TileDisplayResolver.IsAnimatedTile(ruleset, slot))
            {
                animatedFound = true;
                if (recordAnimated != null)
                {
                    recordAnimated.Add(new MapCell(dx, dy));
                    return false;
                }
            }

            batch.Draw(tileset, DualDestRect(originX, originY, dx, dy, tileSize, offsetX, offsetY),
                TileDisplayResolver.SourceRect(TileDisplayResolver.AnimatedIndex(ruleset, slot, animationTime), tileSize, textureColumns, tileset.Width, tileset.Height, GetEffectiveMetrics(map)),
                drawColor);
            return true;
        }

        private static Rectangle DualDestRect(float originX, float originY, int dx, int dy, int tileSize, int offsetX, int offsetY)
        {
            var topLeft = MapGridMath.DisplayTileToWorld(dx, dy, tileSize, tileSize);
            return new Rectangle(
                (int)MathF.Round(originX + topLeft.X) + offsetX,
                (int)MathF.Round(originY + topLeft.Y) + offsetY,
                tileSize,
                tileSize);
        }

        /// <summary>
        /// Loads (and caches by timestamp) the ruleset bound to the map's
        /// <c>TileRulesetPath</c>. Relative paths resolve against the map's
        /// project root (the editor saves rule assets under the project
        /// directory), falling back to the content root. Never throws: an
        /// unreadable file just renders without smart tiling.
        /// </summary>
        private TileRuleset? GetRuleset(Map map, ContentManager cm)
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
                    : Path.Combine(cm.RootDirectory, rawPath);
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
                    // Version mismatches rethrow from the serializer; degrade to
                    // legacy rendering instead of breaking the frame.
                    Log.Error($"[TileMapRenderSystem] Failed to load ruleset '{absolutePath}': {ex.Message}");
                    ruleset = null;
                }
            }

            _rulesetCache[absolutePath] = (stamp, ruleset);
            return ruleset;
        }

        private Texture2D GetOrLoadTexture(ContentManager cm, string assetPath)
        {
            if(string.IsNullOrEmpty(assetPath))
                return null;

            // Direct key first: pass the full project-relative path through so
            // nested textures (e.g. "kenney_pixel-platformer/Tilemap/pack")
            // resolve to their real Content subfolder — the same way the sprite
            // side resolves TexturePath.
            var directPath = AssetManager.GetContentRelativePath(assetPath, AssetType.Texture);

            if(_textureCache.TryGetValue(directPath, out var cachedTexture))
            {
                return cachedTexture;
            }

            try
            {
                var texture = cm.Load<Texture2D>(directPath);
                _textureCache[directPath] = texture;
                return texture;
            }
            catch(Exception)
            {
                // A miss here falls through to the legacy stripped key below;
                // the error is only reported once BOTH keys have failed.
            }

            // Legacy fallback: maps authored with a bare filename (or flat
            // Content layouts) strip the subfolder, as this method always did.
            string cleanPath = Path.GetFileNameWithoutExtension(assetPath);
            var legacyPath = AssetManager.GetContentRelativePath(cleanPath, AssetType.Texture);
            if(string.Equals(legacyPath, directPath, StringComparison.OrdinalIgnoreCase))
            {
                Log.Error($"[TileMapRenderSystem] Failed to load tileset '{directPath}'.");
                return null;
            }

            if(_textureCache.TryGetValue(legacyPath, out cachedTexture))
            {
                return cachedTexture;
            }

            try
            {
                var texture = cm.Load<Texture2D>(legacyPath);
                _textureCache[legacyPath] = texture;
                return texture;
            }
            catch(Exception ex)
            {
                Log.Error($"[TileMapRenderSystem] Failed to load tileset '{directPath}' (legacy key '{legacyPath}' also missing): {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Tileset texture for a sheet-bound map: loads the map's
        /// <c>.sprsheet</c> asset, loads its texture through the same
        /// <see cref="_textureCache"/> keys the legacy tilesets use (so the
        /// scene-boundary sweep and release cover it), and remembers the
        /// sheet's own cell metrics for <see cref="GetEffectiveMetrics"/>.
        /// Returns null (logged, never throws) when the sheet or its texture
        /// cannot load, skipping the map for this frame.
        /// </summary>
        private Texture2D? GetOrLoadSheetTexture(ContentManager cm, Map map)
        {
            if(_sheetBindings.TryGetValue(map, out var binding) &&
               _textureCache.TryGetValue(binding.TexturePath, out var cachedTexture))
                return cachedTexture;

            // Live scene context over the static Current (host-dependent),
            // mirroring the sprite side.
            var sheet = Spritesheet.TryLoad(cm, map.SprSheetPath, map.ContextScene?.Context);
            if(sheet == null)
            {
                Log.Error($"[TileMapRenderSystem] Failed to load tileset sheet '{map.SprSheetPath}' for map '{map.MapName}'.");
                return null;
            }

            try
            {
                sheet.LoadTexture(cm);
            }
            catch(Exception ex)
            {
                Log.Error($"[TileMapRenderSystem] Failed to load tileset texture for sheet '{map.SprSheetPath}': {ex.Message}");
                return null;
            }

            var relativePath = AssetManager.GetContentRelativePath(sheet.TexturePath, AssetType.Texture);
            _textureCache[relativePath] = sheet.Texture;
            _sheetBindings[map] = (relativePath, new TileSheetMetrics(sheet.CellWidth, sheet.CellHeight, sheet.Spacing, sheet.Margin));
            return sheet.Texture;
        }

        // The map's authored metrics when set; otherwise the bound sheet's own
        // grid (author bound a sheet but did not copy the cell dimensions).
        // Legacy maps (no binding) get None — uniform TileSize slicing as before.
        private TileSheetMetrics GetEffectiveMetrics(Map map)
        {
            var authored = map.SprSheetMetrics;
            if(authored.IsSpritesheet)
                return authored;

            if(_sheetBindings.TryGetValue(map, out var binding) && binding.Metrics.IsSpritesheet)
                return binding.Metrics;

            return TileSheetMetrics.None;
        }

        // BF35: tileset keys for the scene-boundary asset sweep.
        public IEnumerable<string> EnumerateAssetKeys() => _textureCache.Keys;

        // Drops the cached tileset textures so a re-activation reloads them
        // lazily through GetOrLoadTexture instead of serving disposed GPUs.
        public void ReleaseLoadedAssets() => _textureCache.Clear();
    }
}
