using System.Text.Json;
using System.Text.Json.Nodes;
using Editor.Backend.Ai;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Xunit;

namespace Editor.Backend.Tests;

public class AiSetupServiceTests
{
    [Fact]
    public void RunSetupWithoutShippedCliOrPathToolReturnsFailureAndWritesNothing()
    {
        var root = CreateTempRoot();
        var service = CreateService(root, shippedCliPath: () => null, pathCliProbe: () => null);

        var result = service.RunSetup(root);

        Assert.False(result.Success);
        Assert.Equal(string.Empty, result.CliSource);
        Assert.Equal(string.Empty, result.CliInstalledPath);
        Assert.False(result.CliOnPath);
        Assert.Empty(result.FilesWritten);
        Assert.True(result.NextSteps.Contains("T2D.Cli", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(root, "opencode.json")));
        Assert.False(File.Exists(Path.Combine(root, ".mcp.json")));
        Assert.False(File.Exists(Path.Combine(root, "AGENTS.md")));
        Assert.False(File.Exists(Path.Combine(root, "t2d-command-manifest.json")));
    }

    [Fact]
    public void RunSetupWithShippedCliCopiesFilesAndWritesAllConfigs()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        var result = service.RunSetup(root, skipDoctor: true);

        Assert.True(result.Success);
        Assert.Equal("shipped", result.CliSource);
        Assert.False(result.CliOnPath);
        Assert.Equal(Path.Combine(root, "Tools", "t2d", "T2D.Cli.exe"), result.CliInstalledPath);
        Assert.True(File.Exists(result.CliInstalledPath));
        Assert.True(File.Exists(Path.Combine(root, "Tools", "t2d", "T2D.Cli.dll")));

        var expectedFiles = new[]
        {
            "Tools/t2d/T2D.Cli.exe",
            "Tools/t2d/T2D.Cli.dll",
            "opencode.json",
            ".mcp.json",
            "AGENTS.md",
            "t2d-command-manifest.json",
            "t2d-tools-guide.md",
        };
        // Copy order follows the shipped folder enumeration, which is unordered.
        Assert.Equal(
            expectedFiles.OrderBy(path => path, StringComparer.Ordinal),
            result.FilesWritten.OrderBy(path => path, StringComparer.Ordinal));

        var opencode = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "opencode.json")))!.AsObject();
        Assert.Equal("https://opencode.ai/config.json", (string?)opencode["$schema"]);
        var t2d = opencode["mcp"]!["servers"]!["t2d"]!.AsObject();
        Assert.Equal("local", (string?)t2d["type"]);
        var command = Assert.IsType<JsonArray>(t2d["command"]);
        Assert.Equal(result.CliInstalledPath, (string?)command[0]);
        Assert.Equal("serve-mcp", (string?)command[1]);

        var mcpJson = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".mcp.json")))!.AsObject();
        var mcpT2d = mcpJson["mcpServers"]!["t2d"]!.AsObject();
        Assert.Equal(result.CliInstalledPath, (string?)mcpT2d["command"]);
        Assert.Equal("serve-mcp", (string?)mcpT2d["args"]![0]);

        var agents = File.ReadAllText(Path.Combine(root, "AGENTS.md"));
        Assert.Contains(AiSetupService.StartMarker, agents, StringComparison.Ordinal);
        Assert.Contains(AiSetupService.EndMarker, agents, StringComparison.Ordinal);
        Assert.Contains("t2d-command-manifest.json", agents, StringComparison.Ordinal);
        Assert.Contains("t2d-tools-guide.md", agents, StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "t2d-command-manifest.json")));
        Assert.Equal("t2d-command-manifest/1", manifest.RootElement.GetProperty("schema").GetString());
        Assert.Equal(2, manifest.RootElement.GetProperty("commandCount").GetInt32());
        var command0 = manifest.RootElement.GetProperty("commands")[0];
        Assert.Equal("ai.setup", command0.GetProperty("id").GetString());
        Assert.Equal("Set Up AI Tools (MCP/CLI)", command0.GetProperty("title").GetString());
        Assert.False(command0.GetProperty("mutatesScene").GetBoolean());
        Assert.True(command0.GetProperty("inputSchema").TryGetProperty("type", out _));

        Assert.False(result.Doctor.Ran);
        Assert.Equal("Skipped (skipDoctor).", result.Doctor.Message);
    }

    [Fact]
    public void RunSetupMergesPreservingUnrelatedKeysAndServers()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        File.WriteAllText(
            Path.Combine(root, "opencode.json"),
            """{ "otherKey": { "nested": 42 }, "mcp": { "servers": { "other": { "type": "local", "command": [ "o.exe" ] } } } }""");
        File.WriteAllText(
            Path.Combine(root, ".mcp.json"),
            """{ "unrelated": true, "mcpServers": { "other": { "command": "o.exe", "args": [] } } }""");
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        var result = service.RunSetup(root, skipDoctor: true);

        Assert.True(result.Success);
        var opencode = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "opencode.json")))!.AsObject();
        Assert.Equal(42, (int?)opencode["otherKey"]!["nested"]);
        // The unrelated server survives and the t2d entry is added/refreshed.
        Assert.Equal("o.exe", (string?)opencode["mcp"]!["servers"]!["other"]!["command"]![0]);
        Assert.NotNull(opencode["mcp"]!["servers"]!["t2d"]);
        // A pre-existing file keeps its user-authored key set (no $schema injected).
        Assert.Null(opencode["$schema"]);

        var mcpJson = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".mcp.json")))!.AsObject();
        Assert.True((bool?)mcpJson["unrelated"]);
        Assert.NotNull(mcpJson["mcpServers"]!["other"]);
        Assert.NotNull(mcpJson["mcpServers"]!["t2d"]);
    }

    [Fact]
    public void RunSetupToleratesInstalledCliFilesThatAreInUse()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var service = CreateService(root, shippedCliPath: () => shippedExe);
        Assert.True(service.RunSetup(root, skipDoctor: true).Success);

        // Simulate a live `Tools/t2d/T2D.Cli.exe serve-mcp` process holding the
        // installed exe: the file cannot be overwritten, but re-running setup
        // must still succeed and leave the in-use file untouched.
        var installedExe = Path.Combine(root, "Tools", "t2d", "T2D.Cli.exe");
        File.WriteAllText(installedExe, "stale-build");
        using var locked = new FileStream(installedExe, FileMode.Open, FileAccess.Read, FileShare.Read);

        var rerun = service.RunSetup(root, skipDoctor: true);

        Assert.True(rerun.Success);
        Assert.Equal("stale-build", File.ReadAllText(installedExe));
        Assert.Contains("Tools/t2d/T2D.Cli.dll", rerun.FilesWritten, StringComparer.Ordinal);
        Assert.DoesNotContain("Tools/t2d/T2D.Cli.exe", rerun.FilesWritten, StringComparer.Ordinal);
    }

    [Fact]
    public void RunSetupWithUnparseableConfigFailsAndLeavesFileUntouched()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        const string garbage = "{ this is not json";
        File.WriteAllText(Path.Combine(root, "opencode.json"), garbage);
        File.WriteAllText(Path.Combine(root, ".mcp.json"), garbage);
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        var exception = Assert.Throws<InvalidOperationException>(() => service.RunSetup(root, skipDoctor: true));

        Assert.Contains("opencode.json", exception.Message, StringComparison.Ordinal);
        Assert.Equal(garbage, File.ReadAllText(Path.Combine(root, "opencode.json")));
        Assert.Equal(garbage, File.ReadAllText(Path.Combine(root, ".mcp.json")));
    }

    [Fact]
    public void RunSetupAgentsMarkdownFreshWriteCreatesMarkedSection()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        service.RunSetup(root, skipDoctor: true);

        var text = File.ReadAllText(Path.Combine(root, "AGENTS.md"));
        Assert.StartsWith("# AGENTS.md", text, StringComparison.Ordinal);
        Assert.True(HasWellFormedMarkers(text));
    }

    [Fact]
    public void RunSetupAgentsMarkdownRefreshReplacesOnlyMarkerSection()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        File.WriteAllText(
            Path.Combine(root, "AGENTS.md"),
            "BEFORE\n" + AiSetupService.StartMarker + "\nOLD CONTENT\n" + AiSetupService.EndMarker + "\nAFTER\n");
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        service.RunSetup(root, skipDoctor: true);

        var text = File.ReadAllText(Path.Combine(root, "AGENTS.md"));
        Assert.Contains("BEFORE\n", text, StringComparison.Ordinal);
        Assert.EndsWith("\nAFTER\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("OLD CONTENT", text, StringComparison.Ordinal);
        Assert.True(HasWellFormedMarkers(text));
        Assert.Equal(1, CountOccurrences(text, AiSetupService.StartMarker));
    }

    [Fact]
    public void RunSetupAgentsMarkdownWithoutMarkersAppendsSection()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        File.WriteAllText(Path.Combine(root, "AGENTS.md"), "Existing agents notes.\n");
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        service.RunSetup(root, skipDoctor: true);

        var text = File.ReadAllText(Path.Combine(root, "AGENTS.md"));
        Assert.StartsWith("Existing agents notes.\n", text, StringComparison.Ordinal);
        Assert.True(HasWellFormedMarkers(text));
    }

    [Fact]
    public void RunSetupWritesToolsGuideAtProjectRootAndOverwritesOnRerun()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var service = CreateService(root, shippedCliPath: () => shippedExe);

        service.RunSetup(root, skipDoctor: true);

        var guidePath = Path.Combine(root, "t2d-tools-guide.md");
        Assert.True(File.Exists(guidePath));
        Assert.StartsWith("# Tesseract2D per-format tool guide", File.ReadAllText(guidePath), StringComparison.Ordinal);
        Assert.Contains("## Curves", File.ReadAllText(guidePath), StringComparison.Ordinal);

        // AGENTS.md points at the guide.
        var agents = File.ReadAllText(Path.Combine(root, "AGENTS.md"));
        Assert.Contains(
            "Per-format authoring details (curves, graphs, noise, dialogue, shaderfx, timelines, databases, rulesets, songs) live in `t2d-tools-guide.md` at the project root.",
            agents,
            StringComparison.Ordinal);

        // Re-run overwrites the guide instead of appending or failing.
        File.WriteAllText(guidePath, "stale sentinel");
        var rerun = service.RunSetup(root, skipDoctor: true);
        Assert.True(rerun.Success);
        Assert.Contains("t2d-tools-guide.md", rerun.FilesWritten, StringComparer.Ordinal);
        Assert.DoesNotContain("stale sentinel", File.ReadAllText(guidePath), StringComparison.Ordinal);
        Assert.Contains("## Curves", File.ReadAllText(guidePath), StringComparison.Ordinal);
    }

    [Fact]
    public void RunSetupWithSkipDoctorNeverInvokesDoctorProbe()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var doctorCalls = 0;
        var service = CreateService(
            root,
            shippedCliPath: () => shippedExe,
            doctor: _ =>
            {
                doctorCalls++;
                return new AiSetupDoctor(true, true, "fake");
            });

        var result = service.RunSetup(root, skipDoctor: true);

        Assert.Equal(0, doctorCalls);
        Assert.False(result.Doctor.Ran);
    }

    [Fact]
    public void RunSetupDoctorFailureReportsHonestlyWithoutUndoingWrites()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var service = CreateService(
            root,
            shippedCliPath: () => shippedExe,
            doctor: _ => new AiSetupDoctor(true, false, "editor bridge unreachable"));

        var result = service.RunSetup(root, skipDoctor: false);

        Assert.True(result.Success);
        Assert.True(result.Doctor.Ran);
        Assert.False(result.Doctor.Ok);
        Assert.Equal("editor bridge unreachable", result.Doctor.Message);
        Assert.True(File.Exists(Path.Combine(root, "opencode.json")));
        Assert.True(File.Exists(Path.Combine(root, ".mcp.json")));
        Assert.True(File.Exists(Path.Combine(root, "t2d-command-manifest.json")));
    }

    [Fact]
    public async Task ProjectCreateWithAiSetupFlagRunsSetupAfterScaffolding()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter(),
            CreateService(root, shippedCliPath: () => shippedExe));

        var info = await service.CreateAsync(parent, "AiSetupProject", aiSetup: true);

        Assert.True(File.Exists(Path.Combine(info.RootPath, "Tools", "t2d", "T2D.Cli.exe")));
        Assert.True(File.Exists(Path.Combine(info.RootPath, "opencode.json")));
        Assert.True(File.Exists(Path.Combine(info.RootPath, ".mcp.json")));
        Assert.True(File.Exists(Path.Combine(info.RootPath, "t2d-command-manifest.json")));
        Assert.NotNull(info.AiSetup);
        Assert.True(info.AiSetup!.Success);
        Assert.False(string.IsNullOrWhiteSpace(info.AiSetup.Message));
        Assert.Contains("Tools/t2d/T2D.Cli.exe", info.AiSetup.FilesWritten, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ProjectCreateWithoutAiSetupFlagStaysBackwardCompatible()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter());

        var info = await service.CreateAsync(parent, "PlainProject");

        Assert.Null(info.AiSetup);
        Assert.False(File.Exists(Path.Combine(info.RootPath, "opencode.json")));
        Assert.False(Directory.Exists(Path.Combine(info.RootPath, "Tools")));
    }

    [Fact]
    public async Task ProjectCreateDispatchWithAiSetupSerializesSetupOutcome()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var catalog = new CommandCatalog();
        ProjectCommands.Register(catalog, new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter(),
            CreateService(root, shippedCliPath: () => shippedExe)));
        var (dispatcher, _, _) = CreateDispatcher(catalog);

        var created = await dispatcher.DispatchAsync(
            new CommandRequest(
                "project.create",
                JsonSerializer.SerializeToElement(
                    new { parentDirectory = parent, projectName = "AiSetupDispatch", aiSetup = true })));

        Assert.True(created.Success);
        var aiSetup = created.Output.GetProperty("aiSetup");
        Assert.True(aiSetup.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(aiSetup.GetProperty("message").GetString()));
        Assert.NotEmpty(aiSetup.GetProperty("filesWritten").EnumerateArray());
    }

    [Fact]
    public async Task ProjectCreateDispatchWithResolutionFailureReportsSoftFailure()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var catalog = new CommandCatalog();
        ProjectCommands.Register(catalog, new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter(),
            CreateService(root)));
        var (dispatcher, _, _) = CreateDispatcher(catalog);

        var created = await dispatcher.DispatchAsync(
            new CommandRequest(
                "project.create",
                JsonSerializer.SerializeToElement(
                    new { parentDirectory = parent, projectName = "AiSetupSoftFail", aiSetup = true })));

        Assert.True(created.Success);
        var aiSetup = created.Output.GetProperty("aiSetup");
        Assert.False(aiSetup.GetProperty("success").GetBoolean());
        Assert.Contains("T2D.Cli", aiSetup.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(aiSetup.GetProperty("filesWritten").EnumerateArray());
        // The project itself was still created.
        Assert.True(Directory.Exists(Path.Combine(parent, "AiSetupSoftFail")));
    }

    [Fact]
    public async Task ProjectCreateDispatchWithHardSetupFailureReportsSoftFailureAndStillSucceeds()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var catalog = new CommandCatalog();
        ProjectCommands.Register(catalog, new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter(),
            new FailingAiSetupService()));
        var (dispatcher, _, _) = CreateDispatcher(catalog);

        var created = await dispatcher.DispatchAsync(
            new CommandRequest(
                "project.create",
                JsonSerializer.SerializeToElement(
                    new { parentDirectory = parent, projectName = "AiSetupHardFail", aiSetup = true })));

        Assert.True(created.Success);
        var aiSetup = created.Output.GetProperty("aiSetup");
        Assert.False(aiSetup.GetProperty("success").GetBoolean());
        Assert.Equal("injected setup failure", aiSetup.GetProperty("message").GetString());
        Assert.Empty(aiSetup.GetProperty("filesWritten").EnumerateArray());
        Assert.True(File.Exists(ProjectLayout.GetManifestPath(Path.Combine(parent, "AiSetupHardFail"))));
    }

    [Fact]
    public async Task ProjectCreateDispatchWithoutAiSetupFlagOmitsAiSetupKey()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var catalog = new CommandCatalog();
        var projects = new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter());
        ProjectCommands.Register(catalog, projects);
        var (dispatcher, _, _) = CreateDispatcher(catalog);

        var created = await dispatcher.DispatchAsync(
            new CommandRequest(
                "project.create",
                JsonSerializer.SerializeToElement(
                    new { parentDirectory = parent, projectName = "NoAiSetupFlag" })));

        Assert.True(created.Success);
        Assert.False(created.Output.TryGetProperty("aiSetup", out _));

        // project.open keeps its exact previous shape too.
        var opened = await dispatcher.DispatchAsync(
            new CommandRequest(
                "project.open",
                JsonSerializer.SerializeToElement(new { rootPath = Path.Combine(parent, "NoAiSetupFlag") })));
        Assert.True(opened.Success);
        Assert.False(opened.Output.TryGetProperty("aiSetup", out _));
    }

    [Fact]
    public async Task AiSetupCommandDispatchesAndAppearsInCatalog()
    {
        var root = CreateTempRoot();
        var shippedExe = CreateFakeShippedCli(root);
        var service = CreateService(root, shippedCliPath: () => shippedExe);
        string? projectRoot = root;
        var catalog = new CommandCatalog();
        AiSetupCommands.Register(catalog, service, () => projectRoot);
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var describe = await dispatcher.DispatchAsync(new CommandRequest("command.describe", JsonSerializer.SerializeToElement(new { })));
        Assert.True(describe.Success);
        var listed = describe.Output.EnumerateArray().Any(entry =>
            entry.GetProperty("id").GetString() == "ai.setup");
        Assert.True(listed);

        var setup = await dispatcher.DispatchAsync(
            new CommandRequest("ai.setup", JsonSerializer.SerializeToElement(new { skipDoctor = true })));
        Assert.True(setup.Success);
        Assert.True(setup.Output.GetProperty("success").GetBoolean());
        Assert.Equal("shipped", setup.Output.GetProperty("cliSource").GetString());
        Assert.False(dirtyState.IsDirty);
        Assert.False(undoStack.CanUndo);

        // No project open: clean failure, not a crash.
        projectRoot = null;
        var failed = await dispatcher.DispatchAsync(
            new CommandRequest("ai.setup", JsonSerializer.SerializeToElement(new { })));
        Assert.False(failed.Success);
        Assert.Equal("CommandFailed", failed.Error);
    }

    private static AiSetupService CreateService(
        string root,
        Func<string?>? shippedCliPath = null,
        Func<string?>? pathCliProbe = null,
        Func<string, AiSetupDoctor>? doctor = null)
    {
        // Default seams: no shipped folder, no PATH tool, a fake doctor — the
        // tests must never depend on machine state or real child processes.
        shippedCliPath ??= () => null;
        pathCliProbe ??= () => null;
        doctor ??= _ => new AiSetupDoctor(true, true, "fake doctor");
        var metadata = new CommandMetadata(
            Id: "ai.setup",
            Title: "Set Up AI Tools (MCP/CLI)",
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { "project:manage" },
            Undoable: false,
            MutatesScene: false);
        return new AiSetupService(
            shippedCliPath: shippedCliPath,
            pathCliProbe: pathCliProbe,
            doctor: doctor,
            catalogSnapshot: () => new[] { metadata, metadata });
    }

    private static string CreateFakeShippedCli(string root)
    {
        var shipped = Path.Combine(root, "shipped-cli");
        Directory.CreateDirectory(shipped);
        var exe = Path.Combine(shipped, "T2D.Cli.exe");
        File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A, 0x00, 0x01 });
        File.WriteAllText(Path.Combine(shipped, "T2D.Cli.dll"), "dummy");
        return exe;
    }

    private static bool HasWellFormedMarkers(string text)
    {
        var start = text.IndexOf(AiSetupService.StartMarker, StringComparison.Ordinal);
        var end = text.IndexOf(AiSetupService.EndMarker, StringComparison.Ordinal);
        return start >= 0 && end > start
            && text.IndexOf(AiSetupService.StartMarker, start + 1, StringComparison.Ordinal) < 0;
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static (CommandDispatcher Dispatcher, DirtyState DirtyState, UndoStack UndoStack) CreateDispatcher(CommandCatalog catalog)
    {
        var eventBus = new EventBus();
        var dirtyState = new DirtyState(eventBus);
        var undoStack = new UndoStack();
        return (new CommandDispatcher(catalog, eventBus, dirtyState, undoStack), dirtyState, undoStack);
    }

    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "t2d-ai-setup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed class FakeRecycleBinDeleter : IRecycleBinDeleter
    {
        public void DeleteFile(string path) { }

        public void DeleteDirectory(string path) { }
    }

    /// <summary>Stands in for a hard setup failure (exception) inside the service.</summary>
    private sealed class FailingAiSetupService : AiSetupService
    {
        public FailingAiSetupService()
            : base(
                shippedCliPath: () => null,
                pathCliProbe: () => null,
                doctor: _ => new AiSetupDoctor(false, false, string.Empty),
                catalogSnapshot: () => Array.Empty<CommandMetadata>())
        {
        }

        public override AiSetupResult RunSetup(string projectRoot, bool skipDoctor = false)
            => throw new InvalidOperationException("injected setup failure");
    }
}
