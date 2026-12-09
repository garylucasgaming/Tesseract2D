using System;
using System.Collections.Generic;

namespace Engine.Core.Gameplay;

/// <summary>
/// Phase 6a chunked render caching — pure byte-budget LRU bookkeeping over
/// chunk keys, no MonoGame types. <c>TileMapChunkCache</c> (the GPU-side owner)
/// delegates all accounting here so eviction order stays unit-testable without
/// a GraphicsDevice.
///
/// Policy: the chunk least recently used in a frame STRICTLY BEFORE the current
/// frame is the eviction candidate. Entries touched in the current frame are
/// never returned — their render targets may still be referenced by pending
/// sprite batches, so disposing them mid-frame would corrupt that frame.
/// Ties on the same frame break arbitrarily (dictionary order).
/// </summary>
public sealed class TileChunkLru<TKey>
    where TKey : notnull
{
    private readonly Dictionary<TKey, (long Bytes, long Frame)> _entries = new();

    /// <summary>Total baked bytes the cache may hold before eviction starts.</summary>
    public long BudgetBytes { get; }

    /// <summary>Sum of the registered entries' byte costs.</summary>
    public long TotalBytes { get; private set; }

    /// <summary>Registered key count.</summary>
    public int Count => _entries.Count;

    public TileChunkLru(long budgetBytes)
    {
        BudgetBytes = Math.Max(1024, budgetBytes);
    }

    /// <summary>Registers a key with its byte cost and last-use frame (add or update).</summary>
    public void Register(TKey key, long bytes, long frame)
    {
        bytes = Math.Max(0, bytes);
        if (_entries.TryGetValue(key, out var existing))
        {
            TotalBytes += bytes - existing.Bytes;
            _entries[key] = (bytes, frame);
            return;
        }

        TotalBytes += bytes;
        _entries[key] = (bytes, frame);
    }

    /// <summary>Updates a key's last-use frame (no byte change).</summary>
    public void Touch(TKey key, long frame)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            _entries[key] = (existing.Bytes, frame);
        }
    }

    /// <summary>Unregisters a key.</summary>
    public void Remove(TKey key)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            TotalBytes -= existing.Bytes;
            _entries.Remove(key);
        }
    }

    /// <summary>
    /// Pops the least-recently-used entry whose last use was strictly before
    /// <paramref name="currentFrame"/> — the caller is expected to dispose
    /// whatever owns its bytes. False when nothing is evictable (all entries
    /// were used this frame, or the cache is empty).
    /// </summary>
    public bool TryPopEvictionCandidate(long currentFrame, out TKey key)
    {
        var found = false;
        TKey oldest = default!;
        var oldestFrame = long.MaxValue;

        foreach (var (candidateKey, entry) in _entries)
        {
            if (entry.Frame < currentFrame && entry.Frame < oldestFrame)
            {
                oldest = candidateKey;
                oldestFrame = entry.Frame;
                found = true;
            }
        }

        if (!found)
        {
            key = default!;
            return false;
        }

        key = oldest;
        Remove(key);
        return true;
    }

    /// <summary>Drops all bookkeeping (callers dispose the owners separately).</summary>
    public void Clear()
    {
        _entries.Clear();
        TotalBytes = 0;
    }
}
