using System.Text.Json;
using Editor.Backend.Commands;
using Engine.Core.Diagnostics;

namespace Editor.Backend.Diagnostics;

/// <summary>
/// Registers the command surface for the Test Runner debug tool (debug tools
/// plan, Tool 3). `dotnet test` takes minutes, so the commands follow a
/// spawn-and-poll design over the synchronous command bridge:
///
/// - `testrunner.run` validates the request, spawns the process in a detached
///   background task (<see cref="TestRunnerService"/>), and returns a snapshot
///   immediately — it never blocks the bridge for the run's duration.
/// - `testrunner.status` is the polled readout the React panel uses until the
///   snapshot's phase leaves "running" (counts + failing test names come from
///   the run's TRX file, parsed by <see cref="TestRunTrxParser"/>).
/// - `testrunner.list` returns the three known projects (per-project `dotnet
///   test`, never the .sln — same flags as scripts/build.ps1 via
///   scripts/run-tests.ps1).
///
/// Running is gated on the engine toggle (`DebugTools.TestRunner`, seeded from
/// `TESSERACT2D_TOOL_TEST_RUNNER`, OFF by default) exactly like the profiler.
/// Nothing here mutates scenes or creates undo entries.
/// </summary>
public static class TestRunnerCommands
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
                "testrunner.list",
                "List Test Projects",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "diagnostics:read" }),
            (_, _) => Serialize(BuildList()));

        catalog.Register(
            CreateMetadata(
                "testrunner.setEnabled",
                "Set Test Runner Enabled",
                new[] { "enabled" },
                Array.Empty<string>(),
                new[] { "diagnostics:write" }),
            (input, _) =>
            {
                var request = Deserialize<TestRunnerToggleRequest>(input);
                var enabled = request.Enabled ?? false;
                DebugTools.SetEnabled(DebugTool.TestRunner, enabled);
                return Serialize(new { enabled = DebugTools.IsEnabled(DebugTool.TestRunner) });
            });

        catalog.Register(
            CreateMetadata(
                "testrunner.run",
                "Run Test Project",
                new[] { "project" },
                Array.Empty<string>(),
                new[] { "diagnostics:write" }),
            (input, _) =>
            {
                if (!DebugTools.IsEnabled(DebugTool.TestRunner))
                {
                    throw new CommandBlockedException(
                        "The Test Runner debug tool is disabled; enable it with testrunner.setEnabled " +
                        "(or seed it with TESSERACT2D_TOOL_TEST_RUNNER).");
                }

                var request = Deserialize<TestRunnerRunRequest>(input);
                var configuration = string.IsNullOrWhiteSpace(request.Configuration)
                    ? "Debug"
                    : request.Configuration!;
                var snapshot = TestRunnerService.TryStart(request.Project!, configuration, out var started);
                if (!started)
                {
                    throw new CommandBlockedException(
                        $"A test run for '{snapshot.Project}' is already in progress; poll testrunner.status.");
                }

                return Serialize(BuildStatus());
            });

        catalog.Register(
            CreateMetadata(
                "testrunner.status",
                "Test Runner Status",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "diagnostics:read" }),
            (_, _) => Serialize(BuildStatus()));
    }

    private static object BuildList()
    {
        var projects = TestRunnerCatalog.Projects.Select(project => new
        {
            project.Id,
            project.ProjectFile,
            project.TrxFileName,
        });

        return new
        {
            Enabled = DebugTools.IsEnabled(DebugTool.TestRunner),
            Projects = projects,
        };
    }

    private static object BuildStatus()
    {
        var snapshot = TestRunnerService.Snapshot();
        return new
        {
            Enabled = DebugTools.IsEnabled(DebugTool.TestRunner),
            Run = new
            {
                snapshot.Project,
                snapshot.Phase,
                snapshot.ExitCode,
                snapshot.Success,
                snapshot.StartedAtUtc,
                snapshot.CompletedAtUtc,
                Results = snapshot.Results is null
                    ? null
                    : (object)new
                    {
                        snapshot.Results.Passed,
                        snapshot.Results.Failed,
                        snapshot.Results.Skipped,
                        snapshot.Results.FailedTests,
                    },
                snapshot.Error,
                snapshot.OutputTail,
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

    private sealed class TestRunnerToggleRequest
    {
        public bool? Enabled { get; set; }
    }

    private sealed class TestRunnerRunRequest
    {
        public string? Project { get; set; }

        public string? Configuration { get; set; }
    }
}
