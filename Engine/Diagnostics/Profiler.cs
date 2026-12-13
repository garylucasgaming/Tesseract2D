using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;

namespace Engine.Core.Diagnostics;

/// <summary>
/// Aggregated statistics for one named profiler section (a timed scope
/// label), as served to the profiling readout. Immutable snapshot; the live
/// aggregate lives inside <see cref="Profiler"/>'s section store.
/// </summary>
public sealed class ProfilerSectionStats
{
    public string Name { get; init; } = string.Empty;

    /// <summary>How many times the section was timed since the last reset.</summary>
    public int Samples { get; init; }

    /// <summary>Sum of all sample durations, in milliseconds.</summary>
    public double TotalMs { get; init; }

    /// <summary>TotalMs / Samples, or 0 with no samples.</summary>
    public double AverageMs => Samples > 0 ? TotalMs / Samples : 0.0;

    public double MinMs { get; init; }

    public double MaxMs { get; init; }

    /// <summary>95th percentile over the section's retained sample window (nearest-rank).</summary>
    public double P95Ms { get; init; }
}

/// <summary>
/// Disposable timing scope returned by <see cref="Profiler.Scope"/>;
/// <see cref="Dispose"/> closes the section opened in the constructor.
/// </summary>
public readonly struct ProfilerScope : IDisposable
{
    private readonly bool _active;

    internal ProfilerScope(string name)
    {
        // Check the gate first so a disabled profiler does no work at all;
        // a scope constructed while disabled must also no-op on dispose.
        _active = Profiler.Enabled;
        if(_active)
            Profiler.Begin(name);
    }

    public void Dispose()
    {
        if(_active)
            Profiler.End();
    }
}

/// <summary>
/// Static stopwatch-based scope profiler with thread-safe aggregates
/// (samples / total / min / max / p95) per section name.
///
/// Usage: <c>using Profiler.Scope("Physics.Step")</c>, or
/// <c>Profiler.Begin("X")</c> ... <c>Profiler.End()</c> on the same thread.
/// Scopes nest (per thread) and concurrent threads aggregate independently
/// into shared per-section stats.
///
/// Overhead when disabled (see <see cref="Enabled"/>): one bool check per
/// Begin/End pair and one short-lived struct allocation per <c>Scope</c>
/// call — no timing calls, no dictionary traffic, no allocations on the
/// Begin/End path. Readouts (<see cref="Snapshot"/>, <see cref="TryGet"/>)
/// are pull-based; the engine exposes data only through them.
///
/// Toggle: wired to the debug-tool registry's <see cref="DebugTool.Profiler"/>
/// entry, seeded from <c>TESSERACT2D_TOOL_PROFILER</c> and settable at
/// runtime via <see cref="DebugTools.SetEnabled"/>.
/// </summary>
public static class Profiler
{
    /// <summary>How many of a section's most recent samples are retained for the p95 window.</summary>
    public const int P95SampleWindow = 256;

    private static readonly ConcurrentDictionary<string, Section> _sections = new(StringComparer.Ordinal);

    /// <summary>The profiler runs only while the Profiler debug tool is enabled.</summary>
    public static bool Enabled => DebugTools.IsEnabled(DebugTool.Profiler);

    /// <summary>Opens a timed scope; time is attributed on dispose. No-op when disabled.</summary>
    public static ProfilerScope Scope(string name) => new(name);

    /// <summary>Starts a timed section on the current thread; close it with <see cref="End"/>. No-op when disabled.</summary>
    public static void Begin(string name)
    {
        if(!Enabled)
            return;

        if(string.IsNullOrEmpty(name))
            return;

        var stack = _stack;
        if(stack == null)
            _stack = stack = new SampleStack();

        stack.Push(name, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Closes the most recently begun section on the current thread and
    /// records its duration. Pops even when the profiler was disabled
    /// mid-scope (the sample is simply not recorded) so Begin/End pairs stay
    /// balanced on every thread.
    /// </summary>
    public static void End()
    {
        var stack = _stack;
        if(stack == null || !stack.TryPop(out var name, out var startTicks))
            return;

        if(!Enabled || string.IsNullOrEmpty(name))
            return;

        var ms = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
        _sections.GetOrAdd(name, static key => new Section(key)).Record(ms);
    }

    /// <summary>Snapshot of one section's aggregates, or false when the section has no samples.</summary>
    public static bool TryGet(string name, out ProfilerSectionStats stats)
    {
        if(name != null && _sections.TryGetValue(name, out var section))
        {
            stats = section.Snapshot();
            return stats.Samples > 0;
        }

        stats = new ProfilerSectionStats { Name = name ?? string.Empty, Samples = 0 };
        return false;
    }

    /// <summary>
    /// Snapshots every sampled section, ordered by total time descending
    /// (top-N consumers take the first entries). Readout path only.
    /// </summary>
    public static IReadOnlyList<ProfilerSectionStats> Snapshot()
    {
        var list = new List<ProfilerSectionStats>(_sections.Count);
        foreach(var section in _sections.Values)
        {
            var stats = section.Snapshot();
            if(stats.Samples > 0)
                list.Add(stats);
        }

        list.Sort(static (a, b) => b.TotalMs.CompareTo(a.TotalMs));
        return list;
    }

    /// <summary>Clears all accumulated section aggregates. In-flight scopes on other threads keep their Begin/End pairs balanced and simply record into fresh sections.</summary>
    public static void Reset() => _sections.Clear();

    // Per-thread begin/end stack. The frame loop is single-threaded, but the
    // API allows concurrent threads to profile independently.
    [ThreadStatic]
    private static SampleStack _stack;

    private sealed class SampleStack
    {
        private string[] _names = Array.Empty<string>();
        private long[] _ticks = Array.Empty<long>();
        private int _count;

        public void Push(string name, long ticks)
        {
            if(_count == _names.Length)
            {
                var newSize = _names.Length == 0 ? 8 : _names.Length * 2;
                Array.Resize(ref _names, newSize);
                Array.Resize(ref _ticks, newSize);
            }

            _names[_count] = name;
            _ticks[_count] = ticks;
            _count++;
        }

        public bool TryPop(out string name, out long ticks)
        {
            if(_count == 0)
            {
                name = null;
                ticks = 0;
                return false;
            }

            _count--;
            name = _names[_count];
            ticks = _ticks[_count];
            return true;
        }
    }

    /// <summary>Mutable aggregate + bounded p95 sample ring for one section name.</summary>
    private sealed class Section
    {
        private readonly string _name;
        private readonly double[] _window = new double[P95SampleWindow];
        private readonly object _gate = new();
        private int _windowHead;
        private int _windowCount;
        private int _samples;
        private double _totalMs;
        private double _minMs = double.PositiveInfinity;
        private double _maxMs = double.NegativeInfinity;

        public Section(string name) => _name = name;

        public void Record(double ms)
        {
            lock(_gate)
            {
                _window[_windowHead] = ms;
                _windowHead = (_windowHead + 1) % _window.Length;
                if(_windowCount < _window.Length)
                    _windowCount++;

                _samples++;
                _totalMs += ms;
                if(ms < _minMs)
                    _minMs = ms;
                if(ms > _maxMs)
                    _maxMs = ms;
            }
        }

        public ProfilerSectionStats Snapshot()
        {
            lock(_gate)
            {
                if(_samples == 0)
                    return new ProfilerSectionStats { Name = _name, Samples = 0 };

                var p95 = 0.0;
                if(_windowCount > 0)
                {
                    var sorted = new double[_windowCount];
                    var start = _windowCount < _window.Length ? 0 : _windowHead;
                    for(var i = 0; i < _windowCount; i++)
                        sorted[i] = _window[(start + i) % _window.Length];

                    Array.Sort(sorted);
                    p95 = sorted[FrameStats.NearestRankIndex(_windowCount, 0.95)];
                }

                return new ProfilerSectionStats
                {
                    Name = _name,
                    Samples = _samples,
                    TotalMs = _totalMs,
                    MinMs = _minMs,
                    MaxMs = _maxMs,
                    P95Ms = p95,
                };
            }
        }
    }
}
