using Engine.Core.Diagnostics;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Tool 1 verification: the GameHost frame loop feeds the scope profiler and
/// the shared frame ring while the Profiler debug tool is enabled, and stays
/// silent while it is off. Uses the headless host + Main.scene harness the
/// FrameProfiler tests already rely on.
/// </summary>
public sealed class ProfilerInstrumentationTests
{
    [Fact]
    public void RunFramesRecordsHostSectionsPerSystemSectionsAndFrameSamples()
    {
        var previous = DebugTools.IsEnabled(DebugTool.Profiler);
        try
        {
            DebugTools.SetEnabled(DebugTool.Profiler, true);
            Profiler.Reset();
            FrameRecorder.Frames.Clear();

            var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
            var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
            var session = new SessionGlobals(context, new NullInputSource());
            var host = new GameHost(context, session, new NullFrameRenderer());

            host.LoadScene(Path.Combine(fixtureRoot, "Content", "Assets", "Scenes", "Main.scene"));
            host.RunFrames(10, 1f / 60f);
            host.Shutdown();

            // Host-level sections: one sample per frame per pass.
            Assert.True(Profiler.TryGet("GameHost.Update", out var update));
            Assert.True(update.Samples >= 10, $"Expected >= 10 update samples, got {update.Samples}.");
            Assert.True(Profiler.TryGet("GameHost.TickUpdate", out var tick));
            Assert.True(tick.Samples >= 10, $"Expected >= 10 tick samples, got {tick.Samples}.");
            Assert.True(Profiler.TryGet("GameHost.Render", out var draw));
            Assert.True(draw.Samples >= 10, $"Expected >= 10 draw samples, got {draw.Samples}.");

            // Per-system iteration sections ("<SystemType>.Update").
            var snapshot = Profiler.Snapshot();
            Assert.Contains(snapshot, section => section.Name.EndsWith(".Update", StringComparison.Ordinal));

            // Frame ring: one sample per frame with real workload numbers.
            var frames = FrameRecorder.Frames;
            Assert.True(frames.Count >= 10, $"Expected >= 10 retained frames, got {frames.Count}.");
            Assert.True(frames.TryGetLast(out var last));
            Assert.True(last.FrameMs > 0.0, "Expected a positive frame cost.");
            Assert.Equal((double)(1f / 60f), last.DeltaSeconds, 4);
            Assert.True(last.FixedStepsRun >= 1, "Expected at least one fixed tick per RunFrames frame.");
            Assert.True(last.EntityCount > 0, "Expected the scene's entities in the sample.");
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.Profiler, previous);
            Profiler.Reset();
            FrameRecorder.Frames.Clear();
        }
    }

    [Fact]
    public void DisabledProfilerRecordsNothing()
    {
        var previous = DebugTools.IsEnabled(DebugTool.Profiler);
        try
        {
            DebugTools.SetEnabled(DebugTool.Profiler, false);
            Profiler.Reset();
            FrameRecorder.Frames.Clear();

            var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
            var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
            var session = new SessionGlobals(context, new NullInputSource());
            var host = new GameHost(context, session, new NullFrameRenderer());

            host.LoadScene(Path.Combine(fixtureRoot, "Content", "Assets", "Scenes", "Main.scene"));
            host.RunFrames(10, 1f / 60f);
            host.Shutdown();

            Assert.False(Profiler.TryGet("GameHost.Update", out _));
            Assert.Equal(0, FrameRecorder.Frames.Count);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.Profiler, previous);
            Profiler.Reset();
            FrameRecorder.Frames.Clear();
        }
    }
}
