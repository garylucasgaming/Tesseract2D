using System.Collections.Concurrent;
using System.Text.Json;
using Editor.Backend.Builds;
using Editor.Backend.Commands;
using Editor.Backend.Content;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Scripts;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Async build-job contract (build.jobs.*): start returns a job id and runs the
/// shared packaging/script build on a background task, progress arrives in a
/// deterministic event order, one job runs at a time (second start fails
/// structured busy), status resolves by id or latest, cancel completes the
/// running job, and spawn failures surface a readable message — all through
/// fake runners, no real builds.
/// </summary>
public sealed class BuildJobServiceTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;
    private readonly FakePackageBuildService _packageBuilds = new();
    private readonly ConcurrentQueue<(string Type, JsonElement Payload)> _events = new();
    private TaskCompletionSource<JsonElement> _completed = NewCompletionSource();

    public BuildJobServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-build-jobs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();
        SaveTestManifest();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _eventBus.Subscribe(@event =>
        {
            _events.Enqueue((@event.Type, @event.Payload.Clone()));
            if (@event.Type == EditorEventTypes.BuildJobCompleted)
            {
                _completed.TrySetResult(@event.Payload.Clone());
            }
        });

        _catalog = new CommandCatalog();
        BuildJobCommands.Register(_catalog, _session, _packageBuilds, _eventBus);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        _session.Clear();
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
    public async Task StartRunsThePackageBuildThroughTheSharedServiceAndPublishesEventOrder()
    {
        var started = await Dispatch("build.jobs.start", new { kind = "package" });

        Assert.True(started.Success, started.Message ?? "start failed");
        var jobId = started.Output.GetProperty("jobId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(jobId));
        Assert.Equal("package", started.Output.GetProperty("kind").GetString());
        Assert.Equal("desktopgl", started.Output.GetProperty("target").GetString());

        var finished = await _completed.Task;
        Assert.Equal(jobId, finished.GetProperty("jobId").GetString());
        Assert.True(finished.GetProperty("success").GetBoolean());
        Assert.Equal(1, _packageBuilds.Calls);

        var stages = _events
            .Where(@event => @event.Payload.GetProperty("jobId").GetString() == jobId)
            .Select(@event => $"{@event.Type}:{@event.Payload.GetProperty("stage").GetString()}")
            .ToArray();
        Assert.Equal(
            new[]
            {
                $"{EditorEventTypes.BuildJobUpdated}:queued",
                $"{EditorEventTypes.BuildJobUpdated}:content",
                $"{EditorEventTypes.BuildJobUpdated}:publish",
                $"{EditorEventTypes.BuildJobCompleted}:done",
            },
            stages);

        var status = await StatusJob(jobId);
        Assert.Equal("completed", status.GetProperty("state").GetString());
        Assert.True(status.GetProperty("success").GetBoolean());
        Assert.Equal(
            Path.Combine(Path.GetTempPath(), "build-jobs-out", "Demo.Desktop.exe"),
            status.GetProperty("executablePath").GetString());
    }

    [Fact]
    public async Task SecondStartWhileRunningFailsBusyAndNextStartSucceeds()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _packageBuilds.OnBuild = async cancellationToken =>
        {
            await gate.Task.WaitAsync(cancellationToken);
            return SuccessDto();
        };

        var first = await Dispatch("build.jobs.start", new { kind = "package" });
        Assert.True(first.Success, first.Message ?? "first start failed");

        var second = await Dispatch("build.jobs.start", new { kind = "package" });

        Assert.False(second.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, second.Error);
        Assert.Contains("already running", second.Message, StringComparison.Ordinal);

        gate.TrySetResult();
        await _completed.Task;
        Assert.Equal(1, _packageBuilds.Calls);
        _completed = NewCompletionSource();

        var third = await Dispatch("build.jobs.start", new { kind = "package" });
        Assert.True(third.Success, third.Message ?? "third start failed");

        var finished = await _completed.Task;
        Assert.Equal(2, _packageBuilds.Calls);
        Assert.Equal(third.Output.GetProperty("jobId").GetString(), finished.GetProperty("jobId").GetString());
        Assert.True(finished.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task StatusOfUnknownJobIdFailsStructured()
    {
        var result = await Dispatch("build.jobs.status", new { jobId = "nope" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Contains("Unknown build job id 'nope'", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusWithoutJobIdReturnsNothingThenTheLatestJob()
    {
        var empty = await StatusJob(null);
        Assert.Equal(JsonValueKind.Null, empty.ValueKind);

        var started = await Dispatch("build.jobs.start", new { kind = "package" });
        var jobId = started.Output.GetProperty("jobId").GetString()!;
        await _completed.Task;

        var latest = await StatusJob(null);
        Assert.Equal(jobId, latest.GetProperty("jobId").GetString());

        var byId = await StatusJob(jobId);
        Assert.Equal("completed", byId.GetProperty("state").GetString());
    }

    [Fact]
    public async Task CancelCompletesTheRunningJobWithACancelledState()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _packageBuilds.OnBuild = async cancellationToken =>
        {
            // Finish only when cancelled, proving the token reaches the runner.
            await gate.Task.WaitAsync(cancellationToken);
            return SuccessDto();
        };

        var started = await Dispatch("build.jobs.start", new { kind = "package" });
        var jobId = started.Output.GetProperty("jobId").GetString()!;

        var cancelled = await Dispatch("build.jobs.cancel", new { });
        Assert.True(cancelled.Success, cancelled.Message ?? "cancel failed");
        Assert.Equal(jobId, cancelled.Output.GetProperty("jobId").GetString());
        Assert.True(cancelled.Output.GetProperty("cancelling").GetBoolean());

        var finished = await _completed.Task;
        Assert.Equal("cancelled", finished.GetProperty("state").GetString());
        Assert.False(finished.GetProperty("success").GetBoolean());
        Assert.Contains("cancelled", finished.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelWithoutARunningJobFailsStructured()
    {
        var result = await Dispatch("build.jobs.cancel", new { });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Contains("No build job is running", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartWithoutAnOpenProjectFailsStructuredBeforeAnyJobExists()
    {
        var settings = new UserSettingsService(Path.Combine(_root, "no-project.json"));
        var bareSession = new EditorSceneSession(settings);
        var packageBuilds = new FakePackageBuildService();
        var catalog = new CommandCatalog();
        BuildJobCommands.Register(catalog, bareSession, packageBuilds, _eventBus);
        var dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "build.jobs.start",
            JsonSerializer.SerializeToElement(new { kind = "package" })));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Contains("No project is open", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, packageBuilds.Calls);

        var status = await dispatcher.DispatchAsync(new CommandRequest(
            "build.jobs.status",
            JsonSerializer.SerializeToElement(new { })));
        Assert.True(status.Success, status.Message ?? "status failed");
        Assert.Equal(JsonValueKind.Null, status.Output.GetProperty("job").ValueKind);
    }

    [Fact]
    public async Task StartValidatesKindAndTarget()
    {
        var unknownKind = await Dispatch("build.jobs.start", new { kind = "bogus" });
        Assert.False(unknownKind.Success);
        Assert.Equal(CommandErrors.CommandFailed, unknownKind.Error);
        Assert.Contains("'kind' must be 'package', 'scripts' or 'content'", unknownKind.Message, StringComparison.Ordinal);

        var scripts = await Dispatch("build.jobs.start", new { kind = "scripts", target = "desktopgl" });
        Assert.False(scripts.Success);
        Assert.Contains("only accepted for the 'package' kind", scripts.Message, StringComparison.Ordinal);

        var unknownTarget = await Dispatch("build.jobs.start", new { kind = "package", target = "Node" });
        Assert.False(unknownTarget.Success);
        Assert.Contains("Unknown build target 'Node'", unknownTarget.Message, StringComparison.Ordinal);

        // android/web are now canonical targets and pass start validation.
        var webTarget = await Dispatch("build.jobs.start", new { kind = "package", target = "web" });
        Assert.True(webTarget.Success, webTarget.Message ?? "start failed");
        var finished = await _completed.Task;
        Assert.Equal("web", finished.GetProperty("target").GetString());
    }

    [Fact]
    public async Task ScriptsJobCompilesWithoutLoadingTheAssembly()
    {
        var assemblyPath = Path.Combine(_root, "Source", "Demo.Gameplay", "bin", "Demo.Gameplay.dll");
        var scriptRunner = new FakeScriptRunner(
            () => new ScriptBuildResult(true, "Build succeeded.", assemblyPath));

        var catalog = new CommandCatalog();
        BuildJobCommands.Register(
            catalog, _session, _packageBuilds, _eventBus,
            new BuildJobService(_packageBuilds, _session, _eventBus, scriptRunner.RunAsync));
        var dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);

        var started = await dispatcher.DispatchAsync(new CommandRequest(
            "build.jobs.start",
            JsonSerializer.SerializeToElement(new { kind = "scripts" })));
        Assert.True(started.Success, started.Message ?? "start failed");

        var finished = await _completed.Task;

        Assert.Equal("scripts", finished.GetProperty("kind").GetString());
        Assert.True(finished.GetProperty("success").GetBoolean());
        Assert.Equal("completed", finished.GetProperty("state").GetString());
        Assert.Equal(assemblyPath, finished.GetProperty("assemblyPath").GetString());
        Assert.Null(finished.GetProperty("executablePath").GetString());
        Assert.Equal(0, _packageBuilds.Calls);
    }

    [Fact]
    public async Task ScriptsJobFailureReportsStateFailedWithCompilerMessage()
    {
        var scriptRunner = new FakeScriptRunner(
            () => new ScriptBuildResult(false, "error CS0103: name does not exist", string.Empty));

        var catalog = new CommandCatalog();
        BuildJobCommands.Register(
            catalog, _session, _packageBuilds, _eventBus,
            new BuildJobService(_packageBuilds, _session, _eventBus, scriptRunner.RunAsync));
        var dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);

        await dispatcher.DispatchAsync(new CommandRequest(
            "build.jobs.start",
            JsonSerializer.SerializeToElement(new { kind = "scripts" })));

        var finished = await _completed.Task;

        Assert.Equal("failed", finished.GetProperty("state").GetString());
        Assert.False(finished.GetProperty("success").GetBoolean());
        Assert.Contains(
            "previously loaded script assembly stays active",
            finished.GetProperty("message").GetString(),
            StringComparison.Ordinal);
        Assert.Contains("error CS0103", finished.GetProperty("outputLog").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelledScriptBuildReportsStateCancelled()
    {
        var scriptRunner = new FakeScriptRunner(
            () => new ScriptBuildResult(false, "The gameplay build was cancelled.", string.Empty));
        // Hold the job inside the runner so the cancel lands mid-build, like a
        // real dotnet build would observe its token.
        scriptRunner.EntryGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var catalog = new CommandCatalog();
        BuildJobCommands.Register(
            catalog, _session, _packageBuilds, _eventBus,
            new BuildJobService(_packageBuilds, _session, _eventBus, scriptRunner.RunAsync));
        var dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);

        var started = await dispatcher.DispatchAsync(new CommandRequest(
            "build.jobs.start",
            JsonSerializer.SerializeToElement(new { kind = "scripts" })));
        var jobId = started.Output.GetProperty("jobId").GetString()!;

        var cancelled = await dispatcher.DispatchAsync(new CommandRequest(
            "build.jobs.cancel",
            JsonSerializer.SerializeToElement(new { })));
        Assert.True(cancelled.Success, cancelled.Message ?? "cancel failed");

        // Release the runner only after the cancel was accepted, so the
        // cancellation token is observed mid-build like a real dotnet build.
        scriptRunner.Release();

        var finished = await _completed.Task;

        Assert.Equal(jobId, finished.GetProperty("jobId").GetString());
        Assert.Equal("cancelled", finished.GetProperty("state").GetString());
        Assert.True(scriptRunner.LastToken.IsCancellationRequested);
    }

    private async Task<JsonElement> StatusJob(string? jobId)
    {
        var result = await Dispatch(
            "build.jobs.status",
            jobId is null ? new { } : new { jobId });
        Assert.True(result.Success, result.Message ?? "status failed");
        return result.Output.GetProperty("job");
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static TaskCompletionSource<JsonElement> NewCompletionSource()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" });

    private void SaveTestManifest()
    {
        ProjectManifestSerializer.Save(
            ProjectLayout.GetManifestPath(_root),
            new ProjectManifest
            {
                ProjectName = "Demo",
                TargetPlatforms = new List<string> { "Desktop" },
            });
    }

    private void SaveTestScene()
    {        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("ARoot", 0f, 0f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }

    private static ProjectBuildResultDto SuccessDto()
        => new(
            "desktopgl",
            "DesktopGL",
            true,
            Path.Combine(Path.GetTempPath(), "build-jobs-out"),
            Path.Combine(Path.GetTempPath(), "build-jobs-out", "Demo.Desktop.exe"),
            "Built DesktopGL package.",
            string.Empty);

    private sealed class FakePackageBuildService : IProjectBuildService
    {
        public int Calls { get; private set; }

        public Func<CancellationToken, Task<ProjectBuildResultDto>>? OnBuild { get; set; }

        public BuildTargetListDto ListTargets(IReadOnlyList<string> projectPlatforms)
            => new(Array.Empty<BuildTargetStatusDto>());

        public BuildTargetListDto ListTargets()
            => new(Array.Empty<BuildTargetStatusDto>());

        public async Task<ProjectBuildResultDto> BuildAsync(
            string projectRoot,
            string projectName,
            IReadOnlyList<string> projectPlatforms,
            string targetId,
            CancellationToken cancellationToken = default,
            Action<string>? progress = null)
        {
            Calls++;
            progress?.Invoke("content");
            await Task.Yield();
            progress?.Invoke("publish");

            return await (OnBuild?.Invoke(cancellationToken) ?? Task.FromResult(SuccessDto()));
        }
    }

    private sealed class FakeScriptRunner
    {
        private TaskCompletionSource? _entryGate;

        public FakeScriptRunner(Func<ScriptBuildResult> result) => Result = result;

        public Func<ScriptBuildResult> Result { get; }

        public CancellationToken LastToken { get; private set; }

        /// <summary>When armed, the runner waits here so a test can cancel the
        /// job while it is provably still running.</summary>
        public TaskCompletionSource? EntryGate
        {
            get => _entryGate;
            set => _entryGate = value;
        }

        public void Release() => _entryGate?.TrySetResult();

        public async Task<ScriptBuildResult> RunAsync(
            string projectRoot,
            string projectName,
            CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            if (_entryGate is not null)
            {
                await _entryGate.Task.WaitAsync(cancellationToken);
            }

            return Result();
        }
    }
}
