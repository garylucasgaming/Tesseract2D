using System;

namespace Engine.Core.Diagnostics;

/// <summary>
/// Process-wide sink for the host loop's per-frame statistics. The frame loop
/// records one <see cref="FrameSample"/> per frame here (see
/// <c>GameHost.Update/TickUpdate/Render</c>); readouts — the editor profiling
/// panel, the debug overlay, tests — read aggregates from this well-known
/// instance without needing a reference to the specific <c>GameHost</c>
/// (hosts are replaced on scene loads and play transitions; the ring
/// deliberately survives them).
///
/// Recording is opt-in: the host only writes samples while the Profiler or
/// DebugOverlay debug tool is enabled, so an off profiler pays nothing beyond
/// one bool check per frame. Thread-safety comes from <see cref="FrameStats"/>' internal lock.
/// </summary>
public static class FrameRecorder
{
    /// <summary>The shared per-frame ring buffer.</summary>
    public static FrameStats Frames { get; } = new(FrameStats.DefaultCapacity);
}
