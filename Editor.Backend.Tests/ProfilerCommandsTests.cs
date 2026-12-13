using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Diagnostics;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Engine.Core.Diagnostics;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Command-bridge coverage for the profiler tool readout (debug tools plan,
/// Tool 1). Exercises profiler.stats / profiler.setEnabled / profiler.reset
/// through the same CommandCatalog/CommandDispatcher path as the Photino host.
/// The DTO records mirror the backend's anonymous output shapes.
/// </summary>
public sealed class ProfilerCommandsTests : IDisposable
{
    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public ProfilerCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-profiler-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();

        _catalog = new CommandCatalog();
        ProfilerCommands.Register(_catalog);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        // Never leak the global profiler toggle into other tests.
        DebugTools.SetEnabled(DebugTool.Profiler, false);
        Profiler.Reset();
        FrameRecorder.Frames.Clear();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task StatsReportsDisabledProfilerWithEmptySections()
    {
        var previous = DebugTools.IsEnabled(DebugTool.Profiler);
        DebugTools.SetEnabled(DebugTool.Profiler, false);
        try
        {
            var result = await Dispatch("profiler.stats", new { });

            Assert.True(result.Success, result.Error ?? "command failed");
            var dto = Deserialize<ProfilerStatsDto>(result.Output);
            Assert.False(dto.Enabled);
            Assert.NotNull(dto.Sections);
            Assert.Empty(dto.Sections);
            Assert.NotNull(dto.Frames);
            Assert.Equal(0, dto.Frames.Retained);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.Profiler, previous);
        }
    }

    [Fact]
    public async Task SetEnabledFlipsTheEngineToggleAndStatsFollow()
    {
        var previous = DebugTools.IsEnabled(DebugTool.Profiler);
        try
        {
            var result = await Dispatch("profiler.setEnabled", new { enabled = true });

            Assert.True(result.Success, result.Error ?? "command failed");
            Assert.True(DebugTools.IsEnabled(DebugTool.Profiler));

            var toggleDto = Deserialize<ProfilerToggleDto>(result.Output);
            Assert.True(toggleDto.Enabled);

            // The engine records into the shared aggregates at the next
            // Begin/End; the stats readout must reflect the new state.
            Profiler.Begin("TestSection");
            Profiler.End();
            var stats = await Dispatch("profiler.stats", new { });
            var dto = Deserialize<ProfilerStatsDto>(stats.Output);
            Assert.True(dto.Enabled);
            Assert.Contains(dto.Sections, section => section.Name == "TestSection");
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.Profiler, previous);
        }
    }

    [Fact]
    public async Task ResetClearsSectionAggregatesAndTheFrameRing()
    {
        var previous = DebugTools.IsEnabled(DebugTool.Profiler);
        try
        {
            DebugTools.SetEnabled(DebugTool.Profiler, true);
            Profiler.Begin("TestSection");
            Profiler.End();
            FrameRecorder.Frames.Record(new FrameSample { FrameMs = 1.0 });

            var result = await Dispatch("profiler.reset", new { });

            Assert.True(result.Success, result.Error ?? "command failed");
            var dto = Deserialize<ProfilerStatsDto>(result.Output);
            Assert.Empty(dto.Sections);
            Assert.Equal(0, dto.Frames.Retained);
            Assert.False(Profiler.TryGet("TestSection", out _));
            Assert.Equal(0, FrameRecorder.Frames.Count);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.Profiler, previous);
        }
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException("Command output was empty.");

    // Mirror of the backend's camelCase output shapes (see ProfilerCommands).
    private sealed record ProfilerStatsDto(
        bool Enabled,
        IReadOnlyList<ProfilerSectionDto> Sections,
        ProfilerFramesDto Frames);

    private sealed record ProfilerSectionDto(
        string Name,
        int Samples,
        double TotalMs,
        double AverageMs,
        double MinMs,
        double MaxMs,
        double P95Ms);

    private sealed record ProfilerFramesDto(
        int Retained,
        int Capacity,
        FrameAggregateDto FrameMs,
        FrameAggregateDto DeltaSeconds,
        int MaxFixedStepsRun,
        ProfilerLastFrameDto? Last);

    private sealed record FrameAggregateDto(
        double Average,
        double Minimum,
        double Maximum,
        double P95);

    private sealed record ProfilerLastFrameDto(
        double FrameMs,
        double DeltaSeconds,
        int FixedStepsRun,
        double AccumulatorRemainingMs,
        int EntityCount,
        int DrawCallCount);

    private sealed record ProfilerToggleDto(bool Enabled);
}
