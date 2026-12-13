using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Diagnostics;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Engine.Core.Diagnostics;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Command-bridge coverage for the Test Runner tool (debug tools plan, Tool 3).
/// Exercises testrunner.list / setEnabled / run / status through the same
/// CommandCatalog/CommandDispatcher path as the Photino host. The actual
/// `dotnet test` process is never spawned here: run-path tests only cover
/// validation and gating (unknown project, unsupported configuration, disabled
/// toggle), and the TRX parser is covered against an inline sample document.
/// </summary>
public sealed class TestRunnerCommandsTests : IDisposable
{
    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public TestRunnerCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-test-runner-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();

        _catalog = new CommandCatalog();
        TestRunnerCommands.Register(_catalog);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        // Never leak the global tool toggle or a recorded run into other tests.
        DebugTools.SetEnabled(DebugTool.TestRunner, false);
        TestRunnerService.Reset();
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
    public async Task ListReturnsTheThreeKnownProjects()
    {
        var result = await Dispatch("testrunner.list", new { });

        Assert.True(result.Success, result.Error ?? "command failed");
        var dto = Deserialize<TestRunnerListDto>(result.Output);
        Assert.False(dto.Enabled);
        Assert.Equal(new[] { "Engine.Tests", "Engine.Frontend.Tests", "Editor.Backend.Tests" }, dto.Projects.Select(project => project.Id));
        Assert.All(dto.Projects, project => Assert.Matches(@"^[^/\\]+/[^/\\]+\.csproj$", project.ProjectFile));
        Assert.All(dto.Projects, project => Assert.EndsWith(".trx", project.TrxFileName, StringComparison.Ordinal));
    }

    [Fact]
    public async Task StatusReportsIdleBeforeAnyRun()
    {
        var result = await Dispatch("testrunner.status", new { });

        Assert.True(result.Success, result.Error ?? "command failed");
        var dto = Deserialize<TestRunnerStatusDto>(result.Output);
        Assert.False(dto.Enabled);
        Assert.NotNull(dto.Run);
        Assert.Equal("idle", dto.Run.Phase);
        Assert.Null(dto.Run.Results);
        Assert.Null(dto.Run.ExitCode);
    }

    [Fact]
    public async Task RunIsBlockedWhileTheToolToggleIsOff()
    {
        DebugTools.SetEnabled(DebugTool.TestRunner, false);

        var result = await Dispatch("testrunner.run", new { project = "Engine.Tests" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, result.Error);
        // Nothing may have been spawned while disabled.
        Assert.Equal("idle", TestRunnerService.Snapshot().Phase);
    }

    [Fact]
    public async Task SetEnabledFlipsTheEngineToggleAndListFollows()
    {
        var previous = DebugTools.IsEnabled(DebugTool.TestRunner);
        try
        {
            var result = await Dispatch("testrunner.setEnabled", new { enabled = true });

            Assert.True(result.Success, result.Error ?? "command failed");
            Assert.True(DebugTools.IsEnabled(DebugTool.TestRunner));
            Assert.True(Deserialize<TestRunnerToggleDto>(result.Output).Enabled);

            var list = await Dispatch("testrunner.list", new { });
            Assert.True(Deserialize<TestRunnerListDto>(list.Output).Enabled);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.TestRunner, previous);
        }
    }

    [Fact]
    public async Task RunRejectsUnknownProjectsWithoutSpawning()
    {
        DebugTools.SetEnabled(DebugTool.TestRunner, true);
        try
        {
            var result = await Dispatch("testrunner.run", new { project = "Not.A.Project" });

            Assert.False(result.Success);
            Assert.Equal(CommandErrors.CommandFailed, result.Error);
            Assert.Equal("idle", TestRunnerService.Snapshot().Phase);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.TestRunner, false);
        }
    }

    [Fact]
    public async Task RunRejectsUnsupportedConfigurationsWithoutSpawning()
    {
        DebugTools.SetEnabled(DebugTool.TestRunner, true);
        try
        {
            var result = await Dispatch("testrunner.run", new { project = "Engine.Tests", configuration = "Weird" });

            Assert.False(result.Success);
            Assert.Equal(CommandErrors.CommandFailed, result.Error);
            Assert.Equal("idle", TestRunnerService.Snapshot().Phase);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.TestRunner, false);
        }
    }

    [Fact]
    public void TrxParserCountsOutcomesAndCollectsFailingTestNames()
    {
        var summary = TestRunTrxParser.Parse(SampleTrx);

        Assert.Equal(2, summary.Passed);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(1, summary.Skipped);
        Assert.Equal(new[] { "Engine.Tests.EditorBackendHostTests.CatalogContract" }, summary.FailedTests);
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException("Command output was empty.");

    // Minimal TRX shape dotnet test writes; local-name matching must not
    // depend on the exact TeamTest namespace version.
    private const string SampleTrx = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            <UnitTestResult testName="Engine.Tests.ProfilerTests.AggregatesSections" outcome="Passed" />
            <UnitTestResult testName="Engine.Tests.ProfilerTests.ResetClears" outcome="Passed" />
            <UnitTestResult testName="Engine.Tests.EditorBackendHostTests.CatalogContract" outcome="Failed" />
            <UnitTestResult testName="Engine.Tests.FrameRecorderTests.Ring" outcome="NotExecuted" />
          </Results>
        </TestRun>
        """;

    // Mirror of the backend's camelCase output shapes (see TestRunnerCommands).
    private sealed record TestRunnerListDto(bool Enabled, IReadOnlyList<TestRunnerProjectDto> Projects);

    private sealed record TestRunnerProjectDto(string Id, string ProjectFile, string TrxFileName);

    private sealed record TestRunnerStatusDto(bool Enabled, TestRunSnapshotDto Run);

    private sealed record TestRunSnapshotDto(
        string? Project,
        string Phase,
        int? ExitCode,
        bool? Success,
        TestRunResultsDto? Results,
        string? Error,
        string OutputTail);

    private sealed record TestRunResultsDto(int Passed, int Failed, int Skipped, IReadOnlyList<string> FailedTests);

    private sealed record TestRunnerToggleDto(bool Enabled);
}
