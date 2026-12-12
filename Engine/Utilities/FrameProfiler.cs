using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace Engine.Core.Utilities
{
    /// <summary>
    /// Lightweight, always-compiled per-frame cost instrumentation for the
    /// engine's update loop. The profiler is OFF by default; when off the only
    /// hot-path cost is a single static-bool check per bucket/frame and zero
    /// allocations.
    ///
    /// Enable once at startup with the TESSERACT2D_PROFILE environment
    /// variable ("1" or "true"), read exactly one time in the static
    /// initializer. Nothing in Engine.Core depends on the editor.
    ///
    /// Samples are aggregated per system name and per frame bucket (update =
    /// the variable GameHost.Update pass, tick = the fixed-step
    /// GameHost.TickUpdate pass, draw = GameHost.Render). Present is driven by
    /// the MonoGame game loop outside GameHost and is not measured.
    ///
    /// Every <see cref="ReportIntervalSeconds"/> of wall time one aggregated
    /// Log.Info summary line is emitted and the window resets. Call
    /// <see cref="Report"/> to flush early and <see cref="Reset"/> to start a
    /// clean window (e.g. when play mode starts).
    ///
    /// Not thread-safe by design: the frame loop is single-threaded and
    /// sampling uses one shared <see cref="SampleStopwatch"/>; samples must
    /// not nest.
    /// </summary>
    public static class FrameProfiler
    {
        /// <summary>Mutation gate for tests and tools; initialized once from the environment.</summary>
        public static bool Enabled = ReadEnabledFromEnvironment();

        /// <summary>Wall-time window between automatic summary lines.</summary>
        public const double ReportIntervalSeconds = 5.0;

        /// <summary>How many systems appear in the "top systems" list.</summary>
        public const int TopSystemCount = 8;

        /// <summary>
        /// Shared sampling stopwatch: Restart before the measured call, stop
        /// after. Kept public so call sites avoid any per-sample allocation.
        /// </summary>
        public static readonly Stopwatch SampleStopwatch = new();

        // Bucket timing stopwatch. Sequential with SampleStopwatch usage (the
        // bucket wraps the whole pass, samples run inside it), so no conflict.
        private static readonly Stopwatch _bucketStopwatch = new();

        private static readonly Dictionary<string, double> _systemMs = new();

        private static double _updateMs;
        private static double _tickMs;
        private static double _drawMs;
        private static int _frames;
        private static long _windowStartTicks;
        private static int _lastSceneCount;
        private static int _lastEntityCount;

        /// <summary>Starts the variable-update bucket timer. Call only when <see cref="Enabled"/>.</summary>
        public static void BeginUpdate() => _bucketStopwatch.Restart();

        /// <summary>Closes the variable-update bucket and counts one frame.</summary>
        public static void EndUpdate(int sceneCount, int entityCount)
        {
            _updateMs += _bucketStopwatch.Elapsed.TotalMilliseconds;
            _lastSceneCount = sceneCount;
            _lastEntityCount = entityCount;
            _frames++;
            MaybeReport();
        }

        /// <summary>Starts the fixed-tick bucket timer. Call only when <see cref="Enabled"/>.</summary>
        public static void BeginTick() => _bucketStopwatch.Restart();

        /// <summary>Closes the fixed-tick bucket.</summary>
        public static void EndTick()
        {
            _tickMs += _bucketStopwatch.Elapsed.TotalMilliseconds;
            MaybeReport();
        }

        /// <summary>Starts the draw bucket timer. Call only when <see cref="Enabled"/>.</summary>
        public static void BeginDraw() => _bucketStopwatch.Restart();

        /// <summary>Closes the draw bucket.</summary>
        public static void EndDraw()
        {
            _drawMs += _bucketStopwatch.Elapsed.TotalMilliseconds;
            MaybeReport();
        }

        /// <summary>Accumulates one system Update sample (milliseconds).</summary>
        public static void RecordSystem(string systemName, double ms)
        {
            _systemMs[systemName] = _systemMs.TryGetValue(systemName, out var existing)
                ? existing + ms
                : ms;
        }

        /// <summary>Clears all accumulators and starts a fresh window.</summary>
        public static void Reset()
        {
            _systemMs.Clear();
            _updateMs = 0.0;
            _tickMs = 0.0;
            _drawMs = 0.0;
            _frames = 0;
            _windowStartTicks = 0;
            _lastSceneCount = 0;
            _lastEntityCount = 0;
        }

        /// <summary>Flushes the current window as one Log.Info line and resets it. No-op with no frames recorded.</summary>
        public static void Report()
        {
            var now = Stopwatch.GetTimestamp();
            if(_windowStartTicks == 0 || _frames == 0)
                return;

            Report((now - _windowStartTicks) / (double)Stopwatch.Frequency);
        }

        private static void MaybeReport()
        {
            var now = Stopwatch.GetTimestamp();
            if(_windowStartTicks == 0)
            {
                _windowStartTicks = now;
                return;
            }

            var elapsed = (now - _windowStartTicks) / (double)Stopwatch.Frequency;
            if(elapsed < ReportIntervalSeconds)
                return;

            Report(elapsed);
        }

        private static void Report(double elapsedSeconds)
        {
            var message = BuildSummary(elapsedSeconds);
            Reset();
            Log.Info(message, source: "FrameProfiler", category: "Profiling");
        }

        private static string BuildSummary(double elapsedSeconds)
        {
            var frames = Math.Max(1, _frames);
            var frameAvgMs = (_updateMs + _tickMs + _drawMs) / frames;

            var sb = new StringBuilder(256);
            sb.Append("[FrameProfiler] ")
              .Append(elapsedSeconds.ToString("0.0")).Append("s, ")
              .Append(_frames).Append(" frames | frame ")
              .Append(frameAvgMs.ToString("0.0")).Append("ms avg (update ")
              .Append((_updateMs / frames).ToString("0.0")).Append("ms, tick ")
              .Append((_tickMs / frames).ToString("0.0")).Append("ms, draw ")
              .Append((_drawMs / frames).ToString("0.0")).Append("ms)")
              .Append(" | scenes ").Append(_lastSceneCount)
              .Append(", entities ").Append(_lastEntityCount);

            if(_systemMs.Count > 0)
            {
                var top = _systemMs
                    .OrderByDescending(kvp => kvp.Value)
                    .Take(TopSystemCount)
                    .Select(kvp => kvp.Key + " " + (kvp.Value / frames).ToString("0.00") + "ms");
                sb.Append(" | top systems: ").Append(string.Join(", ", top));
            }

            return sb.ToString();
        }

        private static bool ReadEnabledFromEnvironment()
        {
            var raw = Environment.GetEnvironmentVariable("TESSERACT2D_PROFILE");
            return raw is "1" or "true" or "True" or "TRUE";
        }
    }
}
