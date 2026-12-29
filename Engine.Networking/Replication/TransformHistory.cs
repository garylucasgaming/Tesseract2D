using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Engine.Networking.Replication;

/// <summary>
/// One transform sample returned by the lag-compensation lookups
/// (<see cref="NetworkComponentSystem.TryGetHistoricalTransform(Guid,float,out HistoricalTransform)"/>).
/// Field types mirror what <c>TransformComponent</c> actually syncs:
/// WorldPosition and Scale are <see cref="Vector2"/>s, Rotation is a plain
/// float (the engine has no quaternion and no angle wrapping, so Rotation
/// interpolates linearly as a raw number).
/// </summary>
public struct HistoricalTransform
{
    /// <summary>Interpolated WorldPosition at the requested instant.</summary>
    public Vector2 Position;
    /// <summary>Interpolated Rotation at the requested instant.</summary>
    public float Rotation;
    /// <summary>Interpolated Scale at the requested instant.</summary>
    public Vector2 Scale;
}

/// <summary>One timestamped observed transform inside a per-object ring buffer.</summary>
internal struct TransformHistoryEntry
{
    /// <summary>Replication-clock value (<c>NetworkComponentSystem</c> elapsed seconds) when observed.</summary>
    public float Time;
    public Vector2 Position;
    public float Rotation;
    public Vector2 Scale;
}

/// <summary>
/// Server-side rolling transform history for lag compensation
/// (Networking-Plan Phase 3 item 15): one ring buffer of timestamped observed
/// transforms per networked object, filled by the server replication sweep
/// before any dirty-compare or value application runs, and sampled by hit
/// checks asking "where was this object <c>secondsAgo</c> seconds ago".
///
/// Buffers hold structs and are pooled across objects, so recording at the
/// replication tick rate allocates nothing per tick; a buffer is only (re)
/// allocated when an object starts being tracked or the retention window is
/// reconfigured. Times are strictly increasing per object: several ticks can
/// land inside one <c>Update</c> (same elapsed value), and those re-observations
/// overwrite the newest entry instead of stacking a zero-width pair.
///
/// Sampling clamps at both ends: a request older than the retained window
/// returns the oldest kept entry (never fails), a request newer than the
/// newest entry returns the newest, and the request between two entries
/// interpolates linearly on all three channels. Unknown ids and empty
/// histories return false.
/// </summary>
public sealed class TransformHistory
{
    /// <summary>Floor for the derived ring size so tiny retentions stay usable.</summary>
    private const int MinRingCapacity = 4;

    /// <summary>Upper bound on buffers parked for reuse (bounds teardown spikes).</summary>
    private const int MaxPooledBuffers = 64;

    private readonly Dictionary<Guid, Ring> _byGuid = new();
    private readonly Dictionary<ushort, Ring> _byNetworkId = new();
    private readonly Stack<TransformHistoryEntry[]> _bufferPool = new();

    /// <summary>Seconds of history retained per object (default 1.0 s).</summary>
    public float RetentionSeconds { get; set; } = 1.0f;

    /// <summary>
    /// Tick rate used to size the rings: one entry per replication tick plus
    /// slack, so a ring holds at least the retention window at this rate.
    /// Kept in sync with <see cref="NetworkComponentSystem.TickRateHz"/>.
    /// </summary>
    public float TickRateHz { get; set; } = NetworkComponentSystem.DefaultTickRateHz;

    /// <summary>Objects currently tracked (diagnostic).</summary>
    public int TrackedObjectCount => _byGuid.Count;

    /// <summary>
    /// Records one observed transform for the object. <paramref name="time"/>
    /// is the replication-clock value at the sweep visit; entries older than
    /// <c>time - RetentionSeconds</c> are dropped on the spot.
    /// </summary>
    public void Record(Guid guid, ushort networkId, float time,
        Vector2 position, float rotation, Vector2 scale)
    {
        if(!_byGuid.TryGetValue(guid, out var ring))
        {
            ring = new Ring { NetworkId = networkId };
            _byGuid.Add(guid, ring);
            _byNetworkId[networkId] = ring;
        }
        else if(ring.NetworkId != networkId)
        {
            // Defensive: an id reassignment while tracked must not leave the
            // old alias resolving to this ring.
            _byNetworkId.Remove(ring.NetworkId);
            ring.NetworkId = networkId;
            _byNetworkId[networkId] = ring;
        }

        EnsureCapacity(ring);

        var entry = new TransformHistoryEntry
        {
            Time = time,
            Position = position,
            Rotation = rotation,
            Scale = scale,
        };

        int length = ring.Entries.Length;
        if(ring.Count > 0)
        {
            int newest = (ring.Head + ring.Count - 1) % length;
            if(time <= ring.Entries[newest].Time)
            {
                // Several ticks can land inside one Update (same elapsed
                // value): overwrite the newest entry so times stay strictly
                // increasing and interpolation never divides by zero. The
                // later observation of that instant is the current one.
                ring.Entries[newest] = entry;
                PruneOlderThan(ring, time);
                return;
            }
        }

        int next = (ring.Head + ring.Count) % length;
        ring.Entries[next] = entry;
        if(ring.Count == length)
            ring.Head = (ring.Head + 1) % length; // capacity wrap: oldest falls off
        else
            ring.Count++;

        PruneOlderThan(ring, time);
    }

    /// <summary>
    /// Samples the object's transform at an absolute replication-clock
    /// instant: interpolated between the two bracketing entries, clamped to
    /// the oldest retained entry for older requests and to the newest entry
    /// for newer requests. False when the object is unknown or has no entries.
    /// </summary>
    public bool TrySample(Guid guid, float time, out HistoricalTransform sample)
    {
        sample = default;
        return _byGuid.TryGetValue(guid, out var ring) && TrySampleRing(ring, time, ref sample);
    }

    /// <summary>Same as <see cref="TrySample(Guid,float,out HistoricalTransform)"/> keyed by network id.</summary>
    public bool TrySample(ushort networkId, float time, out HistoricalTransform sample)
    {
        sample = default;
        return _byNetworkId.TryGetValue(networkId, out var ring) && TrySampleRing(ring, time, ref sample);
    }

    /// <summary>
    /// Drops the object's history (despawn cleanup). The ring's struct buffer
    /// returns to the pool for the next object; subsequent lookups by either
    /// key fail.
    /// </summary>
    public void Remove(Guid guid)
    {
        if(!_byGuid.Remove(guid, out var ring))
            return;

        _byNetworkId.Remove(ring.NetworkId);
        ReturnBuffer(ring.Entries);
        ring.Entries = Array.Empty<TransformHistoryEntry>();
        ring.Head = 0;
        ring.Count = 0;
    }

    /// <summary>Drops all history and pooled buffers (configuration teardown).</summary>
    public void Clear()
    {
        _byGuid.Clear();
        _byNetworkId.Clear();
        _bufferPool.Clear();
    }

    private static bool TrySampleRing(Ring ring, float time, ref HistoricalTransform sample)
    {
        int length = ring.Entries.Length;
        if(ring.Count == 0)
            return false;

        int newest = (ring.Head + ring.Count - 1) % length;
        if(time >= ring.Entries[newest].Time)
        {
            SampleFrom(ring.Entries[newest], ref sample); // request newer than newest: clamp
            return true;
        }

        int oldest = ring.Head;
        if(time <= ring.Entries[oldest].Time)
        {
            SampleFrom(ring.Entries[oldest], ref sample); // older than retention: clamp, never fail
            return true;
        }

        // Strictly inside the window: walk back from the newest entry to the
        // first pair bracketing the request (rings are small — retention
        // seconds × tick rate — so a backwards scan beats a binary search).
        int newer = newest;
        for(int step = 1; step < ring.Count; step++)
        {
            int older = (newest - step + length) % length;
            if(ring.Entries[older].Time <= time)
            {
                var a = ring.Entries[older];
                var b = ring.Entries[newer];
                float span = b.Time - a.Time;
                float t = span > 0f ? (time - a.Time) / span : 0f;
                sample = new HistoricalTransform
                {
                    Position = Vector2.Lerp(a.Position, b.Position, t),
                    Rotation = a.Rotation + (b.Rotation - a.Rotation) * t,
                    Scale = Vector2.Lerp(a.Scale, b.Scale, t),
                };
                return true;
            }
            newer = older;
        }

        // Unreachable (time is strictly inside the window), but stay total.
        SampleFrom(ring.Entries[oldest], ref sample);
        return true;
    }

    private static void SampleFrom(in TransformHistoryEntry entry, ref HistoricalTransform sample)
    {
        sample = new HistoricalTransform
        {
            Position = entry.Position,
            Rotation = entry.Rotation,
            Scale = entry.Scale,
        };
    }

    private void PruneOlderThan(Ring ring, float time)
    {
        float oldestKept = time - RetentionSeconds;
        int length = ring.Entries.Length;
        while(ring.Count > 0 && ring.Entries[ring.Head].Time < oldestKept)
        {
            ring.Head = (ring.Head + 1) % length;
            ring.Count--;
        }
    }

    /// <summary>
    /// Sizes the ring from the retention window and tick rate (one entry per
    /// tick plus slack). Only acts when the configuration changed, so steady-
    /// state recording never allocates; on resize the kept entries are copied
    /// in chronological order and the old buffer returns to the pool.
    /// </summary>
    private void EnsureCapacity(Ring ring)
    {
        int desired = Math.Max(MinRingCapacity,
            (int)MathF.Ceiling(RetentionSeconds * MathF.Max(1f, TickRateHz)) + 2);
        if(ring.Entries.Length == desired)
            return;

        var fresh = TakeBuffer(desired);
        int length = ring.Entries.Length;
        for(int i = 0; i < ring.Count; i++)
            fresh[i] = ring.Entries[(ring.Head + i) % length];
        ReturnBuffer(ring.Entries);
        ring.Entries = fresh;
        ring.Head = 0;
    }

    private TransformHistoryEntry[] TakeBuffer(int capacity)
    {
        while(_bufferPool.Count > 0)
        {
            var pooled = _bufferPool.Pop();
            if(pooled.Length == capacity)
                return pooled;
            // Wrong size for the current configuration: drop it (the pool is
            // drained lazily rather than scanned).
        }
        return new TransformHistoryEntry[capacity];
    }

    private void ReturnBuffer(TransformHistoryEntry[]? buffer)
    {
        if(buffer != null && buffer.Length > 0 && _bufferPool.Count < MaxPooledBuffers)
            _bufferPool.Push(buffer);
    }

    /// <summary>Per-object ring buffer: entries as structs, oldest at Head.</summary>
    private sealed class Ring
    {
        public TransformHistoryEntry[] Entries = Array.Empty<TransformHistoryEntry>();
        public int Head;
        public int Count;
        /// <summary>Network id the ring is aliased under in <see cref="_byNetworkId"/>.</summary>
        public ushort NetworkId;
    }
}
