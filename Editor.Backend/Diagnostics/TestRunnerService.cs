using System.Diagnostics;
using Editor.Backend.Processes;

namespace Editor.Backend.Diagnostics;

/// <summary>One of the three known xUnit test projects the runner can drive.</summary>
/// <param name="Id">Stable id used as the `testrunner.run` input.</param>
/// <param name="ProjectFile">csproj path relative to the repository root; identical to the `-Project` value in scripts/run-tests.ps1.</param>
public sealed record TestRunnerProject(string Id, string ProjectFile)
{
    /// <summary>TRX file name dotnet test writes into artifacts/test-results (matches scripts/run-tests.ps1's derivation).</summary>
    public string TrxFileName => Path.GetFileNameWithoutExtension(ProjectFile) + ".trx";
}

/// <summary>
/// The three test projects of the repository (debug tools plan, Tool 3). The
/// solution is deliberately never run — `dotnet test` is always spawned per
/// project, matching scripts/build.ps1:47-69.
/// </summary>
public static class TestRunnerCatalog
{
    public static readonly IReadOnlyList<TestRunnerProject> Projects = new[]
    {
        new TestRunnerProject("Engine.Tests", "Engine.Tests/Engine.Tests.csproj"),
        new TestRunnerProject("Engine.Frontend.Tests", "Engine.Frontend.Tests/Engine.Frontend.Tests.csproj"),
        new TestRunnerProject("Editor.Backend.Tests", "Editor.Backend.Tests/Editor.Backend.Tests.csproj"),
    };

    public static bool TryGet(string id, out TestRunnerProject project)
    {
        foreach (var candidate in Projects)
        {
            if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
            {
                project = candidate;
                return true;
            }
        }

        project = null!;
        return false;
    }
}

/// <summary>Parsed TRX counts for one finished run (camelCase over the bridge).</summary>
public sealed record TestRunResultsDto(
    int Passed,
    int Failed,
    int Skipped,
    IReadOnlyList<string> FailedTests);

/// <summary>
/// One polled snapshot of the runner state. <see cref="Phase"/> is
/// "idle" (nothing started yet), "running", "completed" (exit code 0) or
/// "failed" (non-zero exit code, spawn failure, or TRX parse failure).
/// </summary>
public sealed record TestRunSnapshot(
    string? Project,
    string Phase,
    int? ExitCode,
    bool? Success,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    TestRunResultsDto? Results,
    string? Error,
    string OutputTail)
{
    public bool IsRunning => Phase == "running";
}

/// <summary>
/// Owns the at-most-one concurrent `dotnet test` process for the Test Runner
/// tool (debug tools plan, Tool 3). `testrunner.run` kicks the process off on a
/// background task and returns immediately; the React panel polls
/// `testrunner.status` until <see cref="TestRunSnapshot.IsRunning"/> is false.
/// The command bridge is synchronous per dispatch, so a blocking call would pin
/// the bridge for minutes — spawn + poll is the decided long-running design.
///
/// State is in-memory only (a single static snapshot): a finished run's counts
/// survive until the next run or editor restart, and nothing is written outside
/// the TRX files that `dotnet test` itself produces.
/// </summary>
public static class TestRunnerService
{
    private const int OutputTailLimit = 8000;

    private static readonly object Gate = new();

    private static TestRunSnapshot _snapshot = new(
        null, "idle", null, null, null, null, null, null, string.Empty);

    public static TestRunSnapshot Snapshot()
    {
        lock (Gate)
        {
            return _snapshot;
        }
    }

    /// <summary>
    /// Starts `dotnet test` for one project in a detached background task.
    /// Returns immediately; poll <see cref="Snapshot"/> for progress. Throws
    /// <see cref="ArgumentException"/> for an unknown project or unsupported
    /// configuration, and reports <paramref name="started"/> = false when a run
    /// is already in flight.
    /// </summary>
    public static TestRunSnapshot TryStart(string projectId, string configuration, out bool started)
    {
        ArgumentNullException.ThrowIfNull(projectId);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!TestRunnerCatalog.TryGet(projectId, out var project))
        {
            throw new ArgumentException($"Unknown test project '{projectId}'.", nameof(projectId));
        }

        if (!string.Equals(configuration, "Debug", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(configuration, "Release", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Unsupported configuration '{configuration}' (expected Debug or Release).", nameof(configuration));
        }

        var repoRoot = LocateRepositoryRoot();
        if (repoRoot is null)
        {
            throw new InvalidOperationException(
                "Could not locate the repository root (Tesseract2D.sln); the test runner cannot resolve project paths.");
        }

        lock (Gate)
        {
            if (_snapshot.IsRunning)
            {
                started = false;
                return _snapshot;
            }

            var startedAt = DateTime.UtcNow;
            var resultsDirectory = Path.Combine(repoRoot, "artifacts", "test-results");
            _snapshot = new TestRunSnapshot(
                project.Id, "running", null, null, startedAt, null, null, null, string.Empty);

            var configurationName = string.Equals(configuration, "Release", StringComparison.OrdinalIgnoreCase)
                ? "Release"
                : "Debug";
            var trxBefore = CurrentTrxWriteTimeUtc(Path.Combine(resultsDirectory, project.TrxFileName));
            Task.Run(() => Execute(project, configurationName, repoRoot, resultsDirectory, trxBefore, startedAt));

            started = true;
            return _snapshot;
        }
    }

    /// <summary>Test-only: forget any recorded run (the state is otherwise static for the process lifetime).</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _snapshot = new TestRunSnapshot(
                null, "idle", null, null, null, null, null, null, string.Empty);
        }
    }

    private static void Execute(
        TestRunnerProject project,
        string configuration,
        string repoRoot,
        string resultsDirectory,
        DateTime trxWriteTimeBefore,
        DateTime startedAt)
    {
        // Same invocation shape as scripts/run-tests.ps1 (extracted from
        // scripts/build.ps1): per-project `dotnet test`, TRX logger, results in
        // artifacts/test-results. Never the .sln.
        var arguments = string.Format(
            "test \"{0}\" -c {1} --nologo --results-directory \"{2}\" --logger \"trx;LogFileName={3}\"",
            Path.Combine(repoRoot, project.ProjectFile),
            configuration,
            resultsDirectory,
            project.TrxFileName);

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = repoRoot,
                },
            };

            process.StartInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            EditorProcessRegistry.Register(process, $"test run: {arguments}");
            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            process.WaitForExit();

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            var output = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\nERRORS:\n{stderr}";
            var exitCode = process.ExitCode;

            EditorProcessRegistry.Unregister(process);
            CompleteRun(project, startedAt, exitCode, output, trxWriteTimeBefore, resultsDirectory);
        }
        catch (Exception ex)
        {
            CompleteRun(project, startedAt, null, string.Empty, trxWriteTimeBefore, resultsDirectory, ex.Message);
        }
    }

    private static void CompleteRun(
        TestRunnerProject project,
        DateTime startedAt,
        int? exitCode,
        string output,
        DateTime trxWriteTimeBefore,
        string resultsDirectory,
        string? spawnError = null)
    {
        var completedAt = DateTime.UtcNow;
        var tail = output.Length > OutputTailLimit
            ? output[^OutputTailLimit..]
            : output;

        TestRunResultsDto? results = null;
        string? error = spawnError;
        var trxPath = Path.Combine(resultsDirectory, project.TrxFileName);
        if (error is null && File.Exists(trxPath) && File.GetLastWriteTimeUtc(trxPath) > trxWriteTimeBefore)
        {
            try
            {
                var summary = TestRunTrxParser.Parse(File.ReadAllText(trxPath));
                results = new TestRunResultsDto(
                    summary.Passed, summary.Failed, summary.Skipped, summary.FailedTests);
            }
            catch (Exception ex)
            {
                error = $"Failed to parse the TRX results file '{project.TrxFileName}': {ex.Message}";
            }
        }
        else if (error is null)
        {
            // dotnet test writes the per-project TRX even for failing runs, so
            // a missing file only means the run died before reporting anything.
            error = $"No TRX results were written for this run (expected '{project.TrxFileName}' under artifacts/test-results).";
        }

        var success = exitCode is 0 && results is not null;
        var phase = exitCode is 0 && error is null ? "completed" : "failed";

        lock (Gate)
        {
            // A newer run may have replaced the snapshot; never clobber it.
            if (_snapshot.IsRunning && string.Equals(_snapshot.Project, project.Id, StringComparison.Ordinal))
            {
                _snapshot = new TestRunSnapshot(
                    project.Id, phase, exitCode, success, startedAt, completedAt, results, error, tail);
            }
        }
    }

    private static DateTime CurrentTrxWriteTimeUtc(string trxPath)
        => File.Exists(trxPath) ? File.GetLastWriteTimeUtc(trxPath) : DateTime.MinValue;

    /// <summary>
    /// Walks up from the host's base directory to the checkout root; the same
    /// convention ProjectFileCommands and the frontend contract tests use.
    /// </summary>
    private static string? LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tesseract2D.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName;
    }
}
