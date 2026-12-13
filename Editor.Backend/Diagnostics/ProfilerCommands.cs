using System.Text.Json;
using Editor.Backend.Commands;
using Engine.Core.Diagnostics;

namespace Editor.Backend.Diagnostics;

/// <summary>
/// Registers the readout commands for the engine profiler debug tool
/// (debug tools plan, Tool 1 — serves BF24). Everything is pull-based: the
/// React Profiler panel polls <c>profiler.stats</c>; the panel's toggle and
/// reset buttons drive <c>profiler.setEnabled</c> / <c>profiler.reset</c>.
///
/// All state lives in the engine (<c>Engine.Core.Diagnostics.Profiler</c>,
/// <c>DebugTools</c>, <c>FrameRecorder</c>); this module only validates
/// command input, reads the engine snapshots, and serializes DTO output.
/// Nothing here mutates scenes or creates undo entries.
/// </summary>
public static class ProfilerCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        catalog.Register(
            CreateMetadata(
                "profiler.stats",
                "Profiler Stats",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "diagnostics:read" }),
            (_, _) => Serialize(BuildStats()));

        catalog.Register(
            CreateMetadata(
                "profiler.setEnabled",
                "Set Profiler Enabled",
                new[] { "enabled" },
                Array.Empty<string>(),
                new[] { "diagnostics:write" }),
            (input, _) =>
            {
                var request = Deserialize<ProfilerToggleRequest>(input);
                var enabled = request.Enabled ?? false;
                DebugTools.SetEnabled(DebugTool.Profiler, enabled);
                return Serialize(new { enabled = Profiler.Enabled });
            });

        catalog.Register(
            CreateMetadata(
                "profiler.reset",
                "Reset Profiler",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "diagnostics:write" }),
            (_, _) =>
            {
                // Drops accumulated section aggregates and retained frames so
                // the next stats readout covers a clean measurement window.
                Profiler.Reset();
                FrameRecorder.Frames.Clear();
                return Serialize(BuildStats());
            });
    }

    /// <summary>
    /// One polled snapshot: the profiler toggle state, every sampled section
    /// (ordered by total time descending — top-N consumers take the head),
    /// and the frame-window aggregates from the host loop's ring buffer.
    /// </summary>
    private static object BuildStats()
    {
        var sections = Profiler.Snapshot().Select(section => new
        {
            section.Name,
            section.Samples,
            section.TotalMs,
            section.AverageMs,
            section.MinMs,
            section.MaxMs,
            section.P95Ms,
        });

        var frames = FrameRecorder.Frames;
        object? last = null;
        if(frames.TryGetLast(out var lastFrame))
        {
            last = new
            {
                lastFrame.FrameMs,
                lastFrame.DeltaSeconds,
                lastFrame.FixedStepsRun,
                lastFrame.AccumulatorRemainingMs,
                lastFrame.EntityCount,
                lastFrame.DrawCallCount,
            };
        }

        return new
        {
            Enabled = Profiler.Enabled,
            Sections = sections,
            Frames = new
            {
                Retained = frames.Count,
                Capacity = frames.Capacity,
                FrameMs = frames.Aggregate(0, static sample => sample.FrameMs),
                DeltaSeconds = frames.Aggregate(0, static sample => sample.DeltaSeconds),
                MaxFixedStepsRun = frames.MaxFixedStepsRun(0),
                Last = last,
            },
        };
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class ProfilerToggleRequest
    {
        public bool? Enabled { get; set; }
    }
}
