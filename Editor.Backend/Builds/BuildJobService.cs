using System.Text;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Content;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Scripts;
using Engine.Content.Builder;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Content.Pipeline;

namespace Editor.Backend.Builds;

public sealed record BuildJobStartedDto(string JobId, string Kind, string? Target);

/// <summary>
/// State of one build job. <see cref="State"/> is <c>queued</c> or <c>running</c>
/// while the job works, then terminal: <c>completed</c>, <c>failed</c>, or
/// <c>cancelled</c> (<see cref="Success"/> carries the outcome alongside).
/// </summary>
public sealed record BuildJobStatusDto(
    string JobId,
    string Kind,
    string State,
    string Stage,
    string? Target,
    bool? Success,
    string? Message,
    string? ExecutablePath,
    string? OutputDirectory,
    string? AssemblyPath,
    string? OutputLog);

/// <summary>
/// Single-flight background build jobs behind <c>build.jobs.*</c>. One job runs
/// at a time; a second <c>start</c> fails structured instead of queueing.
///
/// The job threads publish <c>BuildJobUpdated</c> / <c>BuildJobCompleted</c>
/// straight onto the event bus (same pattern as
/// <c>GameplayScriptService</c>): the dispatcher's automatic
/// <c>EmittedEvents</c> only fire on the dispatching call with the command
/// output as payload, which cannot carry progress from a background task.
///
/// Kinds: <c>package</c> reuses <see cref="IProjectBuildService.BuildAsync"/>
/// (the exact invocation <c>build.run</c> uses — content build + dotnet
/// publish, kept working unchanged); <c>scripts</c> compiles the gameplay
/// project only; <c>content</c> runs the content-pipeline discovery + build
/// pass alone (same <see cref="EditorContentBuildService.BuildArguments"/>
/// invocation the packaging flow uses) without dotnet publish or packaging,
/// reporting per-asset progress lines in the job log and the log bridge. A
/// full script hot-reload stays on the synchronous
/// <c>scripts.reloadTypes</c> path because it swaps the collectible ALC and
/// auto-saves/reloads the active scene — session state that must not be touched
/// from a fire-and-forget task.
/// </summary>
public sealed class BuildJobService
{
    public const string KindPackage = "package";
    public const string KindScripts = "scripts";
    public const string KindContent = "content";

    public const string StateQueued = "queued";
    public const string StateRunning = "running";
    public const string StateCompleted = "completed";
    public const string StateFailed = "failed";
    public const string StateCancelled = "cancelled";

    public const string StageQueued = "queued";
    public const string StageDone = "done";
    public const string StageContent = "content";

    private const int OutputLogLimit = 12000;

    private readonly IProjectBuildService _builds;
    private readonly EditorSceneSession _session;
    private readonly EventBus _eventBus;
    private readonly Func<string, string, CancellationToken, Task<ScriptBuildResult>> _scriptRunner;
    private readonly object _gate = new();
    private readonly Dictionary<string, BuildJobStatusDto> _jobs = new(StringComparer.Ordinal);
    private string? _runningJobId;
    private string? _lastJobId;
    private CancellationTokenSource? _runningCts;
    private int _jobCounter;

    public BuildJobService(
        IProjectBuildService builds,
        EditorSceneSession session,
        EventBus eventBus,
        Func<string, string, CancellationToken, Task<ScriptBuildResult>>? scriptRunner = null)
    {
        _builds = builds ?? throw new ArgumentNullException(nameof(builds));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _scriptRunner = scriptRunner ?? GameplayScriptService.BuildGameplayProject;
    }

    /// <summary>
    /// Validates and captures the request synchronously (project state is read
    /// on the dispatching thread, never from the job), then detaches the build
    /// onto the threadpool and returns the job id immediately.
    /// </summary>
    public BuildJobStartedDto Start(string? kind, string? target)
    {
        var kindValue = kind?.Trim().ToLowerInvariant();
        if (kindValue is not (KindPackage or KindScripts or KindContent))
        {
            throw new ArgumentException(
                $"'kind' must be '{KindPackage}', '{KindScripts}' or '{KindContent}'.", nameof(kind));
        }

        string? targetValue = null;
        if (kindValue == KindPackage)
        {
            targetValue = string.IsNullOrWhiteSpace(target) ? BuildTargets.DesktopGl : target.Trim();
            if (BuildTargets.Find(targetValue) is null)
            {
                throw new ArgumentException($"Unknown build target '{targetValue}'.", nameof(target));
            }
        }
        else if (!string.IsNullOrWhiteSpace(target))
        {
            throw new ArgumentException(
                $"A build target is only accepted for the '{KindPackage}' kind.", nameof(target));
        }

        // The session throws a readable message when no project is open; that
        // becomes the dispatcher's structured failure before any job exists.
        var projectRoot = _session.RequireProjectRootPath();
        var projectName = _session.RequireProjectName();
        var projectPlatforms = _session.RequireProjectManifest().TargetPlatforms;

        CancellationTokenSource cts = new();
        string jobId;
        lock (_gate)
        {
            if (_runningJobId is not null)
            {
                cts.Dispose();
                throw new CommandBlockedException(
                    $"Build job '{_runningJobId}' is already running; wait for it to finish or cancel it.");
            }

            jobId = $"build-{++_jobCounter:D4}";
            _runningJobId = jobId;
            _lastJobId = jobId;
            _runningCts = cts;
            _jobs[jobId] = new BuildJobStatusDto(
                jobId, kindValue!, StateQueued, StageQueued, targetValue,
                Success: null, Message: null, ExecutablePath: null,
                OutputDirectory: null, AssemblyPath: null, OutputLog: null);
        }

        Publish(EditorEventTypes.BuildJobUpdated, _jobs[jobId]);

        _ = Task.Run(() => RunJobAsync(jobId, kindValue!, targetValue, projectRoot, projectName, projectPlatforms, cts));
        return new BuildJobStartedDto(jobId, kindValue!, targetValue);
    }

    /// <summary>
    /// State of one job by id, or of the most recent job when <paramref name="jobId"/>
    /// is empty. Returns null for an unknown id so the command can fail structured.
    /// </summary>
    public BuildJobStatusDto? Status(string? jobId)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(jobId))
            {
                return _jobs.TryGetValue(jobId.Trim(), out var job) ? job : null;
            }

            return _lastJobId is not null && _jobs.TryGetValue(_lastJobId, out var latest) ? latest : null;
        }
    }

    /// <summary>
    /// Cancels the running job. The publish runner kills its dotnet process tree
    /// and the script build observes the token, so cancellation is clean for
    /// both kinds. Returns false with a readable message when there is nothing
    /// to cancel; the completion itself still arrives through the event bus.
    /// </summary>
    public bool TryCancel(string? jobId, out string message)
    {
        lock (_gate)
        {
            if (_runningJobId is null)
            {
                message = "No build job is running.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(jobId) &&
                !string.Equals(jobId.Trim(), _runningJobId, StringComparison.Ordinal))
            {
                message = $"Build job '{jobId.Trim()}' is not the running job '{_runningJobId}'.";
                return false;
            }

            message = _runningJobId;
            _runningCts?.Cancel();
            return true;
        }
    }

    private async Task RunJobAsync(
        string jobId,
        string kind,
        string? target,
        string projectRoot,
        string projectName,
        IReadOnlyList<string> projectPlatforms,
        CancellationTokenSource cts)
    {
        var cancellationToken = cts.Token;
        SetRunning(jobId);
        try
        {
            BuildJobStatusDto status;
            if (kind == KindPackage)
            {
                var result = await _builds
                    .BuildAsync(
                        projectRoot,
                        projectName,
                        projectPlatforms,
                        target!,
                        cancellationToken,
                        stage => Publish(EditorEventTypes.BuildJobUpdated, WithStage(jobId, kind, target, stage)))
                    .ConfigureAwait(false);

                status = new BuildJobStatusDto(
                    jobId,
                    kind,
                    result.Success ? StateCompleted : StateFailed,
                    StageDone,
                    target,
                    result.Success,
                    result.Message,
                    result.Success ? result.ExecutablePath : null,
                    result.OutputDirectory,
                    AssemblyPath: null,
                    result.OutputLog);
            }
            else if (kind == KindContent)
            {
                // Content-only pass: the same discovery + DynamicBuilder
                // invocation the packaging flow's "content" stage runs, without
                // the dotnet publish. Per-asset progress is captured by the job
                // logger (the canonical service only logs start/complete), and
                // mirrored onto the engine log so the LogBridge surfaces it.
                Publish(EditorEventTypes.BuildJobUpdated, WithStage(jobId, kind, target, StageContent));

                var log = new JobLog();
                log.Add("starting asset pipeline…");

                var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(projectRoot));
                var builder = new DynamicBuilder { Logger = new ContentJobLogger(log.Add) };

                await Task.Run(
                    () => builder.Run(EditorContentBuildService.BuildArguments(projectRoot, manifest)),
                    cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                var failedCount = builder.FailedToBuild;
                log.Add(failedCount > 0
                    ? $"asset pipeline finished with {failedCount} failed content item(s)."
                    : "asset pipeline finished.");

                status = new BuildJobStatusDto(
                    jobId,
                    kind,
                    failedCount > 0 ? StateFailed : StateCompleted,
                    StageDone,
                    target,
                    failedCount == 0,
                    failedCount > 0
                        ? $"Asset pipeline failed: {failedCount} content item(s) could not be built."
                        : "Asset pipeline finished.",
                    ExecutablePath: null,
                    OutputDirectory: null,
                    AssemblyPath: null,
                    Tail(log.ToString()));
            }
            else
            {
                Publish(EditorEventTypes.BuildJobUpdated, WithStage(jobId, kind, target, "compile"));
                var build = await _scriptRunner(projectRoot, projectName, cancellationToken).ConfigureAwait(false);
                var cancelled = !build.Success && cancellationToken.IsCancellationRequested;
                status = new BuildJobStatusDto(
                    jobId,
                    kind,
                    build.Success ? StateCompleted : cancelled ? StateCancelled : StateFailed,
                    StageDone,
                    target,
                    build.Success,
                    build.Success
                        ? "Gameplay scripts built."
                        : "Gameplay script build failed; the previously loaded script assembly stays active.",
                    ExecutablePath: null,
                    OutputDirectory: null,
                    build.Success ? build.AssemblyPath : null,
                    Tail(build.OutputLog));
            }

            Finish(jobId, status);
        }
        catch (OperationCanceledException)
        {
            Finish(jobId, Cancelled(jobId, kind, target, $"Build job '{jobId}' was cancelled."));
        }
        catch (Exception ex)
        {
            Finish(jobId, new BuildJobStatusDto(
                jobId, kind, StateFailed, StageDone, target, false,
                $"Build job failed: {ex.Message}",
                ExecutablePath: null, OutputDirectory: null, AssemblyPath: null, OutputLog: null));
        }
    }

    private void SetRunning(string jobId)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(jobId, out var job))
            {
                _jobs[jobId] = job with { State = StateRunning };
            }
        }
    }

    private void Finish(string jobId, BuildJobStatusDto status)
    {
        lock (_gate)
        {
            _jobs[jobId] = status;
            if (string.Equals(_runningJobId, jobId, StringComparison.Ordinal))
            {
                _runningJobId = null;
                _runningCts = null;
            }
        }

        Publish(EditorEventTypes.BuildJobCompleted, status);
    }

    private BuildJobStatusDto Cancelled(string jobId, string kind, string? target, string message)
        => new(
            jobId, kind, StateCancelled, StageDone, target, false, message,
            ExecutablePath: null, OutputDirectory: null, AssemblyPath: null, OutputLog: null);

    private static BuildJobStatusDto WithStage(string jobId, string kind, string? target, string stage)
        => new(
            jobId, kind, StateRunning, stage, target, null, null,
            ExecutablePath: null, OutputDirectory: null, AssemblyPath: null, OutputLog: null);

    /// <summary>Both job events carry the full status payload so subscribers
    /// never need a follow-up <c>build.jobs.status</c> round-trip.</summary>
    private void Publish(string eventType, BuildJobStatusDto status)
    {
        var payload = JsonSerializer.SerializeToElement(new
        {
            jobId = status.JobId,
            kind = status.Kind,
            state = status.State,
            stage = status.Stage,
            target = status.Target,
            success = status.Success,
            message = status.Message,
            executablePath = status.ExecutablePath,
            outputDirectory = status.OutputDirectory,
            assemblyPath = status.AssemblyPath,
            outputLog = status.OutputLog,
        });
        _eventBus.Publish(new EditorEvent(eventType, payload, "build.jobs"));
    }

    private static string Tail(string value)
        => value.Length <= OutputLogLimit ? value : value[^OutputLogLimit..];

    /// <summary>
    /// Thread-safe line sink for the content job's <see cref="BuildJobStatusDto.OutputLog"/>.
    /// Every line is also mirrored onto the engine log (source <c>build.jobs</c>,
    /// category <c>Content</c>) so the <c>LogBridge</c> surfaces live progress in
    /// the editor while the job runs.
    /// </summary>
    private sealed class JobLog
    {
        private readonly StringBuilder _builder = new();
        private readonly object _gate = new();

        public void Add(string line)
        {
            Log.Info($"[Build Jobs] {line}", source: "build.jobs", category: "Content");
            lock (_gate)
            {
                if (_builder.Length > 0)
                {
                    _builder.AppendLine();
                }

                _builder.Append(line);
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return _builder.ToString();
            }
        }
    }

    /// <summary>
    /// Content-build logger for the <c>content</c> job kind. The canonical
    /// <c>EngineContentLogger</c> only forwards pipeline messages verbatim; this
    /// one adds the per-asset lines ("asset 'x' converted to .xnb") the job log
    /// needs, captured from <see cref="ContentBuildLogger.PushFile"/>/
    /// <see cref="ContentBuildLogger.PopFile"/>, and still forwards raw pipeline
    /// messages ("Skipping …", errors) as-is.
    /// </summary>
    private sealed class ContentJobLogger : ContentBuildLogger
    {
        private readonly Action<string> _sink;
        private string? _currentFile;

        public ContentJobLogger(Action<string> sink)
        {
            _sink = sink;
        }

        public override void Log(LogLevel level, string message)
            => _sink(message);

        public override void PushFile(string filename)
        {
            _currentFile = filename;
            _sink($"asset '{filename}' building…");
            base.PushFile(filename);
        }

        public override void PopFile()
        {
            if (_currentFile is not null)
            {
                _sink($"asset '{_currentFile}' converted to .xnb");
                _currentFile = null;
            }

            base.PopFile();
        }
    }
}
