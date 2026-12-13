using System;

namespace Engine.Core.Runtime.Audio
{
    /// <summary>
    /// ENGINE-INTERNAL graph-node abstraction for a streaming DSP effect. This is
    /// deliberately NOT a user extensibility contract: users never implement it
    /// in gameplay code. Effects are attached programmatically inside the engine
    /// (Phase 3b: serialized mixer-asset effect slots + editor tooling; Phase 4:
    /// per-voice editor UI). The interface is internal; test assemblies fake it
    /// through Engine.Core's InternalsVisibleTo(Engine.Tests) seam.
    ///
    /// <para><see cref="Process"/> always receives interleaved stereo floats in
    /// [-1, 1] (L, R, L, R, ...) of exactly the rendered frame count, and must
    /// process in place. <see cref="Reset"/> clears delay-line/curve state when a
    /// voice is stopped or the graph restarts, so no stale audio bleeds into the
    /// next play.</para>
    /// </summary>
    internal interface IAudioEffect
    {
        /// <summary>Processes <paramref name="interleavedStereo"/> in place (interleaved L/R floats).</summary>
        void Process(Span<float> interleavedStereo, int sampleRate);

        /// <summary>Drops all accumulated state (delay lines, envelopes, smoothing).</summary>
        void Reset();
    }
}
