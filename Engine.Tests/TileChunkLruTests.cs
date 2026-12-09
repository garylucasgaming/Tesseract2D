using Engine.Core.Gameplay;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6a chunked render caching — the pure byte-budget LRU the chunk cache
/// delegates to: least-recently-used eviction order, the current-frame
/// protection (entries possibly still referenced by pending sprite batches
/// must never be evicted), and byte accounting.
/// </summary>
public class TileChunkLruTests
{
    [Fact]
    public void EvictionPopsLeastRecentlyUsedFirst()
    {
        var lru = new TileChunkLru<string>(budgetBytes: 25);
        lru.Register("a", 10, frame: 1);
        lru.Register("b", 10, frame: 2);
        lru.Register("c", 10, frame: 3);

        // Over budget (30 > 25): the caller would pop a, then b, then c.
        Assert.True(lru.TryPopEvictionCandidate(currentFrame: 4, out var first));
        Assert.Equal("a", first);
        Assert.True(lru.TryPopEvictionCandidate(4, out var second));
        Assert.Equal("b", second);
        Assert.True(lru.TryPopEvictionCandidate(4, out var third));
        Assert.Equal("c", third);
        Assert.False(lru.TryPopEvictionCandidate(4, out _));
    }

    [Fact]
    public void CurrentFrameEntriesAreNeverEvicted()
    {
        var lru = new TileChunkLru<string>(budgetBytes: 25);
        lru.Register("a", 10, frame: 7);
        lru.Register("b", 10, frame: 7);

        // Same frame: nothing may be popped (targets can be referenced by
        // pending sprite batches this frame).
        Assert.False(lru.TryPopEvictionCandidate(currentFrame: 7, out _));

        // Next frame both become evictable.
        Assert.True(lru.TryPopEvictionCandidate(currentFrame: 8, out _));
        Assert.True(lru.TryPopEvictionCandidate(8, out _));
        Assert.False(lru.TryPopEvictionCandidate(8, out _));
    }

    [Fact]
    public void TouchReordersEviction()
    {
        var lru = new TileChunkLru<string>(budgetBytes: 25);
        lru.Register("a", 10, frame: 1);
        lru.Register("b", 10, frame: 2);
        lru.Touch("a", frame: 3);

        Assert.True(lru.TryPopEvictionCandidate(currentFrame: 4, out var first));
        Assert.Equal("b", first);
        Assert.True(lru.TryPopEvictionCandidate(4, out var second));
        Assert.Equal("a", second);
    }

    [Fact]
    public void RegisterUpdatesAndRemoveDropsByteAccounting()
    {
        var lru = new TileChunkLru<string>(budgetBytes: 1024);
        lru.Register("a", 10, frame: 1);
        Assert.Equal(10, lru.TotalBytes);

        lru.Register("a", 20, frame: 2); // re-register: replaces, does not stack
        Assert.Equal(20, lru.TotalBytes);

        lru.Remove("a");
        Assert.Equal(0, lru.TotalBytes);
        Assert.Equal(0, lru.Count);
    }

    [Fact]
    public void ClearResetsEverything()
    {
        var lru = new TileChunkLru<string>(budgetBytes: 1024);
        lru.Register("a", 10, frame: 1);
        lru.Register("b", 5, frame: 1);
        lru.Clear();

        Assert.Equal(0, lru.TotalBytes);
        Assert.Equal(0, lru.Count);
        Assert.False(lru.TryPopEvictionCandidate(10, out _));
    }

    [Fact]
    public void BudgetHasAFloorSoZeroBudgetCannotDivideByZeroPolicy()
    {
        var lru = new TileChunkLru<string>(budgetBytes: 0);
        Assert.True(lru.BudgetBytes >= 1024);
    }

    [Fact]
    public void KeysEvictIndependentlyPerMap()
    {
        // The real cache keys chunks by (map, x, y); any key type must behave.
        var lru = new TileChunkLru<(object Map, int X, int Y)>(budgetBytes: 1024);
        var mapA = new object();
        var mapB = new object();
        lru.Register((mapA, 0, 0), 10, frame: 1);
        lru.Register((mapB, 0, 0), 10, frame: 2);

        Assert.True(lru.TryPopEvictionCandidate(currentFrame: 3, out var victim));
        Assert.Equal((mapA, 0, 0), victim);
        Assert.Equal(10, lru.TotalBytes);
    }
}
