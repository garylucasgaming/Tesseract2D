using System;
using System.Collections.Generic;

namespace Engine.Core.Diagnostics;

/// <summary>
/// One frame's debug-overlay readout, captured by <see cref="DebugOverlay.Capture"/>.
/// A pure assembly of Phase 0 data — <see cref="FrameRecorder.Frames"/> aggregates,
/// <see cref="Profiler"/> top sections, and GC counters — with no stats system of
/// its own. Drawing happens in the host's render path (see <c>DebugOverlayRenderer</c>).
/// </summary>
public sealed class DebugOverlaySnapshot
{
    /// <summary>Frames per second implied by the loop's recent delta seconds (engine work rate when no deltas are available).</summary>
    public double Fps { get; init; }

    /// <summary>Aggregate of recent frame times in milliseconds (avg / min / max / p95).</summary>
    public FrameAggregate FrameMs { get; init; } = FrameAggregate.Empty;

    /// <summary>Most recent frame times in milliseconds, oldest first (the frame-time graph input).</summary>
    public IReadOnlyList<double> GraphFrameMs { get; init; } = Array.Empty<double>();

    /// <summary>Live entity count at capture time.</summary>
    public int EntityCount { get; init; }

    /// <summary>Primary active scene's name, or the empty string with no active scene.</summary>
    public string SceneName { get; init; } = string.Empty;

    /// <summary>Managed heap size estimate (GC.GetTotalMemory, no forced collection).</summary>
    public double ManagedMemoryBytes { get; init; }

    /// <summary>Generation 0 collection count since the process started.</summary>
    public int Gen0Collections { get; init; }

    /// <summary>Generation 1 collection count since the process started.</summary>
    public int Gen1Collections { get; init; }

    /// <summary>Generation 2 collection count since the process started.</summary>
    public int Gen2Collections { get; init; }

    /// <summary>Whether the profiler tool was on at capture time (the sections list is only populated then).</summary>
    public bool ProfilerActive { get; init; }

    /// <summary>Top profiler sections ordered by total ms descending; empty when the profiler tool is off.</summary>
    public IReadOnlyList<ProfilerSectionStats> ProfilerSections { get; init; } = Array.Empty<ProfilerSectionStats>();
}

/// <summary>
/// Assembles <see cref="DebugOverlaySnapshot"/> readouts for the in-engine debug
/// overlay (Tool 2). A thin consumer of Phase 0 data: the frame ring, the
/// profiler, and GC counters — nothing here records or aggregates on its own.
/// Capture is a readout-path call (it allocates the graph/section lists), made
/// once per frame only while the overlay tool is enabled.
/// </summary>
public static class DebugOverlay
{
    /// <summary>How many recent frame times the frame-time graph shows.</summary>
    public const int GraphSampleCount = 96;

    /// <summary>How many profiler sections the overlay lists at most.</summary>
    public const int TopSectionCount = 8;

    /// <summary>Frames the FPS and frame-time aggregates cover (bounded by what the ring retains).</summary>
    public const int AggregateWindow = 120;

    /// <summary>
    /// Captures one overlay readout. <paramref name="sceneName"/> is the active
    /// scene's name (may be null/empty) and <paramref name="entityCount"/> its
    /// live entity count — both supplied by the host loop, which owns the
    /// scene state; everything else is read from Phase 0 diagnostics here.
    /// </summary>
    public static DebugOverlaySnapshot Capture(string? sceneName, int entityCount)
    {
        var frames = FrameRecorder.Frames;
        var frameAggregate = frames.Aggregate(AggregateWindow, static sample => sample.FrameMs);
        var deltaAggregate = frames.Aggregate(AggregateWindow, static sample => sample.DeltaSeconds);

        // FPS from the loop's delta cadence; deltas are zero on hosts that never
        // record them (or pass fixed deltas), so fall back to the engine-work rate.
        var fps = deltaAggregate.Count > 0 && deltaAggregate.Average > 0.0
            ? 1.0 / deltaAggregate.Average
            : frameAggregate.Average > 0.0 ? 1000.0 / frameAggregate.Average : 0.0;

        // Recent frame times for the graph, oldest first, from the shared ring.
        var retained = frames.Count;
        var graphCount = Math.Min(GraphSampleCount, retained);
        var graph = new double[graphCount];
        var start = retained - graphCount;
        for(var i = 0; i < graphCount; i++)
            graph[i] = frames.TryGet(start + i, out var sample) ? sample.FrameMs : 0.0;

        // GC info without forcing a collection (the bool overload only reports).
        var profilerActive = Profiler.Enabled;
        var sections = profilerActive ? TakeTopSections(Profiler.Snapshot(), TopSectionCount) : Array.Empty<ProfilerSectionStats>();

        return new DebugOverlaySnapshot
        {
            Fps = fps,
            FrameMs = frameAggregate,
            GraphFrameMs = graph,
            EntityCount = entityCount,
            SceneName = sceneName ?? string.Empty,
            ManagedMemoryBytes = GC.GetTotalMemory(false),
            Gen0Collections = GC.CollectionCount(0),
            Gen1Collections = GC.CollectionCount(1),
            Gen2Collections = GC.CollectionCount(2),
            ProfilerActive = profilerActive,
            ProfilerSections = sections,
        };
    }

    private static IReadOnlyList<ProfilerSectionStats> TakeTopSections(IReadOnlyList<ProfilerSectionStats> snapshot, int count)
    {
        if(snapshot.Count <= count)
            return snapshot;

        var top = new ProfilerSectionStats[count];
        for(var i = 0; i < count; i++)
            top[i] = snapshot[i];

        return top;
    }
}
