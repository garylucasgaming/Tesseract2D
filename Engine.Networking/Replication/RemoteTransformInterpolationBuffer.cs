using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Engine.Networking.Replication;

/// <summary>
/// Small receive-timestamped ring buffer of remote transform snapshots used by
/// <see cref="NetworkComponentSystem"/> to interpolate replicated,
/// non-locally-owned transforms on the client role. Each received snapshot
/// sample records the replication clock instant it arrived; the live
/// <c>TransformComponent</c> is sampled at
/// <c>now - delay (2 x sync interval)</c> so remote entities move smoothly at
/// frame rate instead of snapping at the replication tick rate.
/// </summary>
/// <remarks>
/// Samples are kept in receive-time order. Sampling clamps at both ends
/// (before the oldest sample or after the newest one) and linearly interpolates
/// position and rotation between the two bracketing samples (rotation is a raw
/// float, matching <see cref="TransformHistory"/> — the engine has no angle
/// wrapping). Old samples behind the current sample time are pruned while
/// keeping the bracketing pair.
/// </remarks>
public sealed class RemoteTransformInterpolationBuffer
{
    /// <summary>Maximum recent samples retained per remote transform (covers 2 ticks of delay plus jitter).</summary>
    public const int Capacity = 8;

    private struct TransformSample
    {
        public float Time;
        public Vector2 Position;
        public float Rotation;
    }

    private readonly List<TransformSample> _samples = new(Capacity);

    /// <summary>
    /// Sampling delay in seconds for this object, set when a snapshot is
    /// buffered (auto = two replication intervals, or the configured override).
    /// </summary>
    public float DelaySeconds;

    /// <summary>Number of retained samples.</summary>
    public int Count => _samples.Count;

    /// <summary>True once at least one sample has been buffered.</summary>
    public bool HasSamples => _samples.Count > 0;

    /// <summary>Newest buffered position (the interpolation target, not the delayed render value).</summary>
    public Vector2 LatestPosition => _samples[^1].Position;

    /// <summary>Newest buffered rotation.</summary>
    public float LatestRotation => _samples[^1].Rotation;

    /// <summary>Drops all buffered samples (teleport/spawn/despawn/ownership change).</summary>
    public void Reset() => _samples.Clear();

    /// <summary>
    /// Appends one received sample. Samples sharing the same receive instant
    /// (several ticks landing inside one frame) overwrite the newest entry
    /// instead of creating a zero-width interval; older samples beyond
    /// <see cref="Capacity"/> are dropped.
    /// </summary>
    public void Add(float time, Vector2 position, float rotation)
    {
        if(_samples.Count > 0 && time <= _samples[^1].Time)
        {
            _samples[^1] = new TransformSample { Time = time, Position = position, Rotation = rotation };
            return;
        }

        _samples.Add(new TransformSample { Time = time, Position = position, Rotation = rotation });
        if(_samples.Count > Capacity)
            _samples.RemoveAt(0);
    }

    /// <summary>
    /// Samples the buffered timeline at <paramref name="time"/> (replication
    /// clock seconds). Clamps outside the buffered range and linearly
    /// interpolates position and rotation between the bracketing samples.
    /// </summary>
    public void Sample(float time, out Vector2 position, out float rotation)
    {
        if(_samples.Count == 1)
        {
            position = _samples[0].Position;
            rotation = _samples[0].Rotation;
            return;
        }

        // Keep the bracketing pair: drop samples that lie entirely before the
        // next bracketing start.
        while(_samples.Count > 2 && _samples[1].Time <= time)
            _samples.RemoveAt(0);

        if(time <= _samples[0].Time)
        {
            position = _samples[0].Position;
            rotation = _samples[0].Rotation;
            return;
        }

        int last = _samples.Count - 1;
        if(time >= _samples[last].Time)
        {
            position = _samples[last].Position;
            rotation = _samples[last].Rotation;
            return;
        }

        for(int i = 0; i < last; i++)
        {
            var a = _samples[i];
            var b = _samples[i + 1];
            if(time < a.Time || time > b.Time)
                continue;

            float span = b.Time - a.Time;
            float t = span > 1e-6f ? (time - a.Time) / span : 1f;
            position = Vector2.Lerp(a.Position, b.Position, t);
            rotation = a.Rotation + (b.Rotation - a.Rotation) * t;
            return;
        }

        // Unreachable while samples stay ordered; clamp to newest safely.
        position = _samples[last].Position;
        rotation = _samples[last].Rotation;
    }
}
