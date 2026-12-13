using System;

namespace Engine.Core.Diagnostics;

/// <summary>
/// One recorded frame of engine-loop statistics. Written into
/// <see cref="FrameStats"/>' ring buffer by the host loop each frame
/// (wiring is Tool 1/Tool 2 work; this type only defines the record shape).
///
/// Fields cover the four things the debug overlay and profiling readouts
/// need per frame: how long the engine work took, what delta the frame ran
/// with, how the fixed-step accumulator behaved, and the entity/draw
/// workload of the frame.
/// </summary>
public struct FrameSample
{
    /// <summary>Wall cost of the frame's engine work (update + fixed ticks + draw), in milliseconds.</summary>
    public double FrameMs { get; set; }

    /// <summary>Delta the frame ran with, in seconds (as supplied by the game loop, before any clamping).</summary>
    public double DeltaSeconds { get; set; }

    /// <summary>How many fixed-step ticks executed inside this frame's accumulator pass.</summary>
    public int FixedStepsRun { get; set; }

    /// <summary>
    /// Accumulator time left over after the frame's fixed-step pass, in
    /// milliseconds. Persistently growing values are the spiral-of-death /
    /// overrun signal; a steady small positive value is normal.
    /// </summary>
    public double AccumulatorRemainingMs { get; set; }

    /// <summary>Live entity count at the end of the frame.</summary>
    public int EntityCount { get; set; }

    /// <summary>Draw calls (or sprite batches) issued by the frame's render pass.</summary>
    public int DrawCallCount { get; set; }
}

/// <summary>
/// Aggregated result of a selector over a window of frames (min / avg / max
/// / p95, as used by the profiling readouts). Produced by
/// <see cref="FrameStats.Aggregate"/>, never stored by the ring buffer.
/// </summary>
public readonly struct FrameAggregate
{
    /// <summary>How many frames the aggregation covered.</summary>
    public int Count { get; init; }

    /// <summary>Mean of the selected value over <see cref="Count"/> frames.</summary>
    public double Average { get; init; }

    /// <summary>Minimum of the selected value over the window.</summary>
    public double Minimum { get; init; }

    /// <summary>Maximum of the selected value over the window.</summary>
    public double Maximum { get; init; }

    /// <summary>95th percentile of the selected value over the window (nearest-rank).</summary>
    public double P95 { get; init; }

    /// <summary>Empty aggregate for an empty window.</summary>
    public static FrameAggregate Empty { get; } = new()
    {
        Count = 0,
        Average = 0.0,
        Minimum = 0.0,
        Maximum = 0.0,
        P95 = 0.0,
    };
}

/// <summary>
/// Capacity-bounded ring buffer of the most recent engine frames'
/// statistics. The host loop records one <see cref="FrameSample"/> per frame
/// and consumers (overlay, profiling readout, tests) read aggregates or
/// individual recent frames.
///
/// Thread-safety: recording happens on the frame thread, but readouts may
/// come from other threads (editor bridge, tests), so every operation takes
/// a cheap lock. No allocations on the record path; aggregation allocates
/// one temporary array for its window and is meant for the readout path.
/// </summary>
public sealed class FrameStats
{
    /// <summary>Default capacity: ~8 seconds of history at 60 FPS.</summary>
    public const int DefaultCapacity = 512;

    private readonly FrameSample[] _samples;
    private readonly object _gate = new();
    private int _head; // next write index
    private int _count;

    public FrameStats(int capacity = DefaultCapacity)
    {
        if(capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Ring capacity must be at least 1.");

        _samples = new FrameSample[capacity];
    }

    /// <summary>Maximum number of frames retained.</summary>
    public int Capacity => _samples.Length;

    /// <summary>How many frames are currently retained (grows to <see cref="Capacity"/> then stays there).</summary>
    public int Count
    {
        get
        {
            lock(_gate)
                return _count;
        }
    }

    /// <summary>Records one frame, overwriting the oldest sample once full.</summary>
    public void Record(in FrameSample sample)
    {
        lock(_gate)
        {
            _samples[_head] = sample;
            _head = (_head + 1) % _samples.Length;
            if(_count < _samples.Length)
                _count++;
        }
    }

    /// <summary>
    /// Copies the sample at <paramref name="index"/>. Index 0 is the oldest
    /// retained frame; <see cref="Count"/> - 1 is the most recent one.
    /// </summary>
    public bool TryGet(int index, out FrameSample sample)
    {
        lock(_gate)
        {
            if(index < 0 || index >= _count)
            {
                sample = default;
                return false;
            }

            // Oldest retained frame sits at the head once full, at 0 before.
            var start = _count < _samples.Length ? 0 : _head;
            sample = _samples[(start + index) % _samples.Length];
            return true;
        }
    }

    /// <summary>Copies the most recent retained frame.</summary>
    public bool TryGetLast(out FrameSample sample) => TryGet(Count - 1, out sample);

    /// <summary>
    /// Aggregates <paramref name="selector"/> over the most recent
    /// <paramref name="recent"/> frames (all retained frames when the
    /// requested window exceeds what is retained). Returns
    /// <see cref="FrameAggregate.Empty"/> when nothing is retained.
    /// Allocates a temporary array of the window size: readout-path use only.
    /// </summary>
    public FrameAggregate Aggregate(int recent, Func<FrameSample, double> selector)
    {
        if(selector == null)
            throw new ArgumentNullException(nameof(selector));

        double[] window;
        int count;
        lock(_gate)
        {
            if(_count == 0)
                return FrameAggregate.Empty;

            count = recent <= 0 || recent > _count ? _count : recent;
            window = new double[count];
            var start = _count < _samples.Length ? 0 : _head;
            for(var i = 0; i < count; i++)
                window[i] = selector(_samples[(_count - count + i + start) % _samples.Length]);
        }

        Array.Sort(window);

        var total = 0.0;
        foreach(var value in window)
            total += value;

        return new FrameAggregate
        {
            Count = count,
            Average = total / count,
            Minimum = window[0],
            Maximum = window[count - 1],
            P95 = window[NearestRankIndex(count, 0.95)],
        };
    }

    /// <summary>Largest fixed-tick count in the window (spiral-of-death indicator).</summary>
    public int MaxFixedStepsRun(int recent)
    {
        var max = 0;
        lock(_gate)
        {
            if(_count == 0)
                return 0;

            var count = recent <= 0 || recent > _count ? _count : recent;
            var start = _count < _samples.Length ? 0 : _head;
            for(var i = _count - count; i < _count; i++)
            {
                var steps = _samples[(i + start) % _samples.Length].FixedStepsRun;
                if(steps > max)
                    max = steps;
            }
        }

        return max;
    }

    /// <summary>Drops all retained frames.</summary>
    public void Clear()
    {
        lock(_gate)
        {
            _head = 0;
            _count = 0;
            Array.Clear(_samples, 0, _samples.Length);
        }
    }

    /// <summary>Nearest-rank percentile index into a sorted array of length <paramref name="count"/>.</summary>
    internal static int NearestRankIndex(int count, double percentile)
    {
        var rank = (int)Math.Ceiling(percentile * count);
        if(rank < 1)
            rank = 1;
        if(rank > count)
            rank = count;
        return rank - 1;
    }
}
