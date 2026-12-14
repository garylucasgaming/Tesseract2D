using System.Text.Json;
using Editor.Backend.Builds;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Logging;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Tests for the <c>build.jobs.*</c> command surface: the input schemas carry
/// full property shapes (M7), and the <c>content</c> job kind (N1) runs the
/// content-pipeline pass headlessly against a scratch project, reporting
/// progress lines in the job log and the log bridge.
/// </summary>
public sealed class BuildJobCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";

    private readonly string _root;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly EventBus _eventBus;
    private readonly BuildJobService _jobs;

    public BuildJobCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-build-jobs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        WriteScratchProject(_root);

        var settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _session = new EditorSceneSession(settings);
        _session.OpenProject(ProjectInfo(_root));
        _eventBus = new EventBus();
        _jobs = new BuildJobService(new ProjectBuildService(), _session, _eventBus);
        _catalog = new CommandCatalog();
        BuildJobCommands.Register(_catalog, _session, new ProjectBuildService(), _eventBus, _jobs);
    }

    public void Dispose()
    {
        _session.Clear();
        TryDelete(_root);
    }

    // -- M7: schema property shapes -------------------------------------------

    [Fact]
    public async Task StartSchemaCarriesKindEnumIncludingContentAndTarget()
    {
        var schema = await DescribeAsync("build.jobs.start");

        var properties = schema.GetProperty("properties");
        var kind = properties.GetProperty("kind");
        Assert.Equal("string", kind.GetProperty("type").GetString());
        Assert.Equal(
            new[] { BuildJobService.KindPackage, BuildJobService.KindScripts, BuildJobService.KindContent },
            kind.GetProperty("enum").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.Equal("string", properties.GetProperty("target").GetProperty("type").GetString());
        Assert.Contains("kind", schema.GetProperty("required").EnumerateArray()
            .Select(item => item.GetString()));
    }

    [Fact]
    public async Task StatusAndCancelSchemasCarryOptionalJobIdProperty()
    {
        foreach (var id in new[] { "build.jobs.status", "build.jobs.cancel" })
        {
            var properties = (await DescribeAsync(id)).GetProperty("properties");
            Assert.Equal("string", properties.GetProperty("jobId").GetProperty("type").GetString());
        }
    }

    // -- N1: content kind validation and dispatch ------------------------------

    [Fact]
    public void StartRejectsUnknownKind()
        => Assert.Throws<ArgumentException>(() => _jobs.Start("bogus", null));

    [Fact]
    public void StartRejectsUnknownPackageTarget()
        => Assert.Throws<ArgumentException>(() => _jobs.Start("package", "bogus-target"));

    [Fact]
    public void StartRejectsTargetForContentKind()
        => Assert.Throws<ArgumentException>(() => _jobs.Start("content", "desktop"));

    [Fact]
    public async Task DispatchRejectsUnknownKindWithReadableMessage()
    {
        var dispatcher = CreateDispatcher();
        var result = await dispatcher.DispatchAsync(
            new CommandRequest("build.jobs.start", JsonSerializer.SerializeToElement(new { kind = "bogus" })));

        Assert.False(result.Success);
        Assert.Contains("must be 'package', 'scripts' or 'content'", result.Message ?? result.Error);
    }

    [Fact]
    public async Task DispatchedContentJobRunsHeadlesslyToCompletion()
    {
        var dispatcher = CreateDispatcher();
        var result = await dispatcher.DispatchAsync(
            new CommandRequest("build.jobs.start", JsonSerializer.SerializeToElement(new { kind = "content" })));

        Assert.True(result.Success, ReadError(result));
        Assert.Equal(BuildJobService.KindContent, result.Output.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrWhiteSpace(result.Output.GetProperty("jobId").GetString()));
        Assert.Equal(JsonValueKind.Null, result.Output.GetProperty("target").ValueKind);

        var status = await WaitForTerminalState();
        Assert.Equal(BuildJobService.StateCompleted, status.State);
        Assert.True(status.Success, status.Message);
        Assert.StartsWith("starting asset pipeline", status.OutputLog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContentJobReportsPerAssetLinesAndMirrorsToLogBridge()
    {
        using var logBridge = new LogBridge(_eventBus);
        var bridgeLines = new List<string>();
        using var subscription = _eventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.LogEntryReceived)
            {
                bridgeLines.Add(editorEvent.Payload.GetProperty("message").GetString() ?? string.Empty);
            }
        });

        _jobs.Start(BuildJobService.KindContent, null);
        var status = await WaitForTerminalState();

        Assert.Equal(BuildJobService.StateCompleted, status.State);
        Assert.True(status.Success, status.Message);
        Assert.StartsWith("starting asset pipeline", status.OutputLog, StringComparison.Ordinal);
        Assert.Contains("converted to .xnb", status.OutputLog, StringComparison.Ordinal);
        Assert.Contains(
            bridgeLines,
            line => line.Contains("starting asset pipeline", StringComparison.Ordinal));
    }

    // -- helpers ---------------------------------------------------------------

    private CommandDispatcher CreateDispatcher()
        => new(_catalog, _eventBus, new DirtyState(_eventBus), new UndoStack());

    private async Task<JsonElement> DescribeAsync(string id)
    {
        var descriptions = await _catalog.DescribeAsync();
        return descriptions.Single(item => item.Id == id).InputSchema;
    }

    private async Task<BuildJobStatusDto> WaitForTerminalState(int timeoutSeconds = 180)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            var status = _jobs.Status(null);
            if (status is not null &&
                status.State is BuildJobService.StateCompleted or BuildJobService.StateFailed or BuildJobService.StateCancelled)
            {
                return status;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Build job did not reach a terminal state within {timeoutSeconds}s.");
    }

    private static string ReadError(CommandResult result)
        => result.Message ?? result.Error ?? "command failed without an error";

    private static ProjectInfoDto ProjectInfo(string root)
        => new(root, "BuildJobs", "1.0.0", "1", ScenePath, new[] { ScenePath }, new[] { "Desktop" });

    /// <summary>
    /// Minimal scratch project: manifest with defaults (assets root
    /// <c>Content/Assets</c>), a saved scene (the session opens it on project
    /// open), and one small <c>.fx</c> the pipeline compiles to
    /// <c>Sample.xnb</c> headlessly — no external tools beyond the effect
    /// compiler the JuiceFx tests already exercise.
    /// </summary>
    private static void WriteScratchProject(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Content", "Assets", "Effects"));
        File.WriteAllText(Path.Combine(root, "Content", "ProjectManifest.db"), "{}\n");
        File.WriteAllText(
            Path.Combine(root, "Content", "Assets", "Effects", "Sample.fx"),
            """
            #if OPENGL
            #define PS_SHADERMODEL ps_3_0
            #else
            #define PS_SHADERMODEL ps_4_0_level_9_1
            #endif
            float4 MainPS() : COLOR { return 0; }
            technique SpriteDrawing { pass P0 { PixelShader = compile PS_SHADERMODEL MainPS(); } };
            """);

        var context = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "BuildJobs",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("Root", 0f, 0f);
        var scenePath = Path.Combine(root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(scenePath)!);
        SceneSerializer.SaveScene(scene, scenePath);
    }

    private static void TryDelete(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
