using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Xunit;

namespace Engine.Tests;

public sealed class FrameProfilerTests
{
    [Fact]
    public void ReportAggregatesBucketsAndSortsTopSystems()
    {
        var previous = FrameProfiler.Enabled;
        var lines = new List<string>();
        void Handler(LogSeverity severity, string message) => lines.Add(message);
        try
        {
            FrameProfiler.Enabled = true;
            FrameProfiler.Reset();
            Log.OnLogMessage += Handler;

            // Two frames' worth of buckets (bucket ms are real stopwatch
            // samples, so only the recorded system samples have exact values).
            for(var frame = 0; frame < 2; frame++)
            {
                FrameProfiler.BeginUpdate();
                FrameProfiler.EndUpdate(1, 12);
                FrameProfiler.BeginTick();
                FrameProfiler.EndTick();
                FrameProfiler.BeginDraw();
                FrameProfiler.EndDraw();
            }

            FrameProfiler.RecordSystem("TransformSystem", 2.0);
            FrameProfiler.RecordSystem("PhysicsSystem", 1.0);
            FrameProfiler.RecordSystem("TransformSystem", 2.0);

            FrameProfiler.Report();
        }
        finally
        {
            Log.OnLogMessage -= Handler;
            FrameProfiler.Reset();
            FrameProfiler.Enabled = previous;
        }

        var line = lines.FirstOrDefault(l => l.Contains("[FrameProfiler]", StringComparison.Ordinal));
        Assert.False(line is null, "Expected a FrameProfiler summary line.");
        Assert.Contains("2 frames", line);
        Assert.Contains("frame ", line);
        Assert.Contains("ms avg (update ", line);
        Assert.Contains("tick ", line);
        Assert.Contains("draw ", line);
        Assert.Contains("scenes 1, entities 12", line);

        var topIndex = line.IndexOf("top systems:", StringComparison.Ordinal);
        Assert.True(topIndex >= 0, $"Expected a top systems list: {line}");
        var transformIndex = line.IndexOf("TransformSystem 2.00ms", StringComparison.Ordinal);
        var physicsIndex = line.IndexOf("PhysicsSystem 0.50ms", StringComparison.Ordinal);
        Assert.True(transformIndex >= 0, $"Expected aggregated TransformSystem sample: {line}");
        Assert.True(physicsIndex >= 0, $"Expected aggregated PhysicsSystem sample: {line}");
        Assert.True(transformIndex < physicsIndex, $"Expected descending top-system order: {line}");
    }

    [Fact]
    public void ReportWithoutFramesIsSilent()
    {
        var previous = FrameProfiler.Enabled;
        var lines = new List<string>();
        void Handler(LogSeverity severity, string message) => lines.Add(message);
        try
        {
            FrameProfiler.Enabled = true;
            FrameProfiler.Reset();
            Log.OnLogMessage += Handler;

            FrameProfiler.Report();
        }
        finally
        {
            Log.OnLogMessage -= Handler;
            FrameProfiler.Reset();
            FrameProfiler.Enabled = previous;
        }

        Assert.DoesNotContain(lines, l => l.Contains("[FrameProfiler]", StringComparison.Ordinal));
    }

    [Fact]
    public void InstrumentedHostRunFramesEmitsSummaryLine()
    {
        var previous = FrameProfiler.Enabled;
        var lines = new List<string>();
        void Handler(LogSeverity severity, string message) => lines.Add(message);
        try
        {
            FrameProfiler.Enabled = true;
            FrameProfiler.Reset();
            Log.OnLogMessage += Handler;

            var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
            var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
            var session = new SessionGlobals(context, new NullInputSource());
            var host = new GameHost(context, session, new NullFrameRenderer());

            host.LoadScene(Path.Combine(fixtureRoot, "Content", "Assets", "Scenes", "Main.scene"));
            host.RunFrames(10, 1f / 60f);
            FrameProfiler.Report();
            host.Shutdown();
        }
        finally
        {
            Log.OnLogMessage -= Handler;
            FrameProfiler.Reset();
            FrameProfiler.Enabled = previous;
        }

        var line = lines.FirstOrDefault(l => l.Contains("[FrameProfiler]", StringComparison.Ordinal));
        Assert.False(line is null, "Expected a FrameProfiler summary from the host frame loop.");
        Assert.Contains("frames", line);
        Assert.Contains("top systems:", line);
    }
}
