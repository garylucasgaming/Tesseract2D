using System;
using System.Collections.Generic;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Core.Gameplay;

/// <summary>
/// Phase 6a chunked render caching — the GPU-side store of baked chunk
/// render targets for every rendered map. Owned by <c>TileMapRenderSystem</c>;
/// one cache per system instance (one per <c>GameScene</c>).
///
/// Targets are DEVICE-BOUND: the render system discards the whole cache when
/// the drawing <c>GraphicsDevice</c> changes or resets, and never reuses a
/// target across devices. Each entry also gets a per-use
/// <c>IsContentLost</c> check as a belt-and-braces guard for driver-level
/// context loss that no reset event surfaces.
///
/// Budget: total baked bytes are capped by a shared LRU
/// (<see cref="TileChunkLru"/>). Creating a target that would exceed the
/// budget evicts least-recently-used chunks from earlier frames; if even that
/// cannot fit the new chunk, <see cref="CreateTarget"/> returns null and the
/// render system falls back to drawing that chunk's cells directly this frame.
/// </summary>
public sealed class TileMapChunkCache : IDisposable
{
    /// <summary>Default total baked-byte budget (128 MiB — roughly 125 chunks of 512×512 RGBA).</summary>
    public const long DefaultBudgetBytes = 128L << 20;

    /// <summary>One baked chunk. <see cref="Target"/> is null for chunks whose bake drew nothing.</summary>
    public sealed class ChunkEntry
    {
        /// <summary>The baked chunk texture; null when the chunk bakes no pixels (all cells empty or overlay-only).</summary>
        public RenderTarget2D? Target;

        /// <summary>Rounded, Origin-inclusive world-space dest rect the chunk quad draws at.</summary>
        public Microsoft.Xna.Framework.Rectangle QuadDest;

        /// <summary>Isometric only: the chunk contains animated cells, so its pixels change every frame and it rebakes per frame to keep exact occlusion order.</summary>
        public bool RebakesEveryFrame;

        /// <summary>Square/DualGrid only: cells excluded from the bake (animated tiles), drawn per-cell on top each frame.</summary>
        public List<MapCell> OverlayCells = new();

        public long LastUseFrame;
    }

    private readonly Dictionary<(Map Map, int X, int Y), ChunkEntry> _entries = new();
    private readonly TileChunkLru<(Map Map, int X, int Y)> _lru;

    public TileMapChunkCache(long budgetBytes = DefaultBudgetBytes)
    {
        _lru = new TileChunkLru<(Map Map, int X, int Y)>(budgetBytes);
    }

    /// <summary>Total baked bytes currently held across all maps.</summary>
    public long TotalBytes => _lru.TotalBytes;

    /// <summary>Baked-byte budget shared by every cached chunk.</summary>
    public long BudgetBytes => _lru.BudgetBytes;

    public bool TryGetEntry(Map map, int chunkX, int chunkY, out ChunkEntry? entry)
        => _entries.TryGetValue((map, chunkX, chunkY), out entry);

    /// <summary>
    /// Allocates the render target for a chunk bake, evicting earlier-frame LRU
    /// chunks to stay under the byte budget. Null when the chunk cannot fit
    /// (its map should fall back to per-cell drawing for this chunk).
    /// </summary>
    public RenderTarget2D? CreateTarget(
        Map map,
        int chunkX,
        int chunkY,
        GraphicsDevice device,
        int width,
        int height,
        long frame)
    {
        var bytes = (long)width * height * 4; // SurfaceFormat.Color
        while (_lru.TotalBytes + bytes > _lru.BudgetBytes
               && _lru.TryPopEvictionCandidate(frame, out var victim))
        {
            Remove(victim.Map, victim.X, victim.Y);
        }

        if (_lru.TotalBytes + bytes > _lru.BudgetBytes)
            return null;

        return new RenderTarget2D(
            device,
            width,
            height,
            mipMap: false,
            SurfaceFormat.Color,
            DepthFormat.None,
            preferredMultiSampleCount: 0,
            RenderTargetUsage.DiscardContents);
    }

    /// <summary>Stores a completed bake (registering its byte cost under the LRU). Re-registering the same target instance (per-frame rebake reuse) keeps it alive.</summary>
    public ChunkEntry Register(
        Map map,
        int chunkX,
        int chunkY,
        RenderTarget2D? target,
        Microsoft.Xna.Framework.Rectangle quadDest,
        bool rebakesEveryFrame,
        List<MapCell> overlayCells,
        long frame)
    {
        var key = (map, chunkX, chunkY);
        if (_entries.Remove(key, out var old))
        {
            if (!ReferenceEquals(old.Target, target))
                old.Target?.Dispose();
            _lru.Remove(key);
        }

        var entry = new ChunkEntry
        {
            Target = target,
            QuadDest = quadDest,
            RebakesEveryFrame = rebakesEveryFrame,
            OverlayCells = overlayCells,
            LastUseFrame = frame,
        };
        _entries[key] = entry;
        _lru.Register(key, target != null ? (long)target.Width * target.Height * 4 : 0, frame);
        return entry;
    }

    /// <summary>Marks a baked chunk in use this frame (keeps it out of eviction).</summary>
    public void Touch(Map map, int chunkX, int chunkY, long frame)
    {
        _lru.Touch((map, chunkX, chunkY), frame);
    }

    /// <summary>Drops one chunk (dirty invalidation or eviction): disposes its target.</summary>
    public void Remove(Map map, int chunkX, int chunkY)
    {
        var key = (map, chunkX, chunkY);
        if (!_entries.Remove(key, out var entry))
        {
            _lru.Remove(key);
            return;
        }

        _lru.Remove(key);
        entry.Target?.Dispose();
    }

    /// <summary>Drops every chunk of one map (map removed from the scene, or full-map invalidation).</summary>
    public void RemoveMap(Map map)
    {
        List<(int X, int Y)>? doomed = null;
        foreach (var (key, _) in _entries)
        {
            if (ReferenceEquals(key.Map, map))
            {
                doomed ??= new List<(int, int)>();
                doomed.Add((key.X, key.Y));
            }
        }

        if (doomed == null)
            return;

        foreach (var (x, y) in doomed)
        {
            Remove(map, x, y);
        }
    }

    /// <summary>Drops everything (device change/reset, toggle off): disposes all targets.</summary>
    public void Clear()
    {
        foreach (var entry in _entries.Values)
        {
            entry.Target?.Dispose();
        }

        _entries.Clear();
        _lru.Clear();
    }

    public void Dispose() => Clear();
}
