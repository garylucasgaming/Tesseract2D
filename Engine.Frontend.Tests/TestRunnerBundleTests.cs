using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contracts for the Test Runner tool panel (debug tools plan, Tool 3).
/// These read the repository JSX/manifest/PowerShell/C# sources directly (like
/// the other tool contract tests); they lock the spawn-and-poll command-bridge
/// contract that the backend's testrunner.* commands provide, and keep the
/// `dotnet test` invocation shared between scripts/build.ps1, scripts/run-tests.ps1
/// and the backend service from drifting.
/// </summary>
public sealed class TestRunnerBundleTests
{
    [Fact]
    public void ManifestDeclaresTheTestRunnerCommandSurface()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "test-runner", "tool.json"));

        Assert.Equal("test-runner", manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal(
            new[] { "testrunner.list", "testrunner.setEnabled", "testrunner.run", "testrunner.status" },
            manifest.Commands);
        Assert.Contains("diagnostics:read", manifest.Permissions);
        Assert.Contains("diagnostics:write", manifest.Permissions);
    }

    [Fact]
    public void ManifestCommandsAreRegisteredInTheBackendCatalog()
    {
        // Same gate as BuiltInToolManifestTests.BuiltInsDeclareOnlyCommandsPresentInCommandDescribe,
        // scoped to this tool: each declared command must exist on the bridge.
        using var host = new Engine.Frontend.Host.EditorBackendHost(SettingsPath());

        foreach (var command in new[] { "testrunner.list", "testrunner.setEnabled", "testrunner.run", "testrunner.status" })
        {
            Assert.Contains(command, host.RegisteredCommandIds);
        }
    }

    [Fact]
    public void ToolHostMapsTheTestRunnerToolToItsReactBody()
    {
        var hostSource = ReadComponent("ToolHost.jsx");

        Assert.Contains("import TestRunnerTool from './TestRunnerTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("'test-runner': TestRunnerTool", hostSource, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelPollsTheStatusCommandInsteadOfBlockingOnRuns()
    {
        // Spawn-and-poll: testrunner.run returns right after the backend
        // spawns the process; the panel polls testrunner.status until the
        // snapshot's phase leaves "running".
        var source = ReadComponent("TestRunnerTool.jsx");

        Assert.Contains("sendCommand('testrunner.status', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('testrunner.run', { project: projectId })", source, StringComparison.Ordinal);
        Assert.Contains("setInterval", source, StringComparison.Ordinal);
        Assert.DoesNotContain("subscribe(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelListsProjectsAndGatesRunsOnTheEngineToggle()
    {
        var source = ReadComponent("TestRunnerTool.jsx");

        Assert.Contains("sendCommand('testrunner.list', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('testrunner.setEnabled', { enabled })", source, StringComparison.Ordinal);
        Assert.Contains("test-runner-projects", source, StringComparison.Ordinal);
        Assert.Contains("test-runner-failures", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedDotnetTestInvocationStaysInSyncBetweenScriptAndBackend()
    {
        // The exact flags live in scripts/run-tests.ps1 (extracted from
        // scripts/build.ps1, debug tools plan, Tool 3); the backend service
        // must build the same invocation for its per-project spawns.
        var runTests = File.ReadAllText(Path.Combine(RepositoryRoot, "scripts", "run-tests.ps1"));
        Assert.Contains("--results-directory $testResultsDirectory", runTests, StringComparison.Ordinal);
        Assert.Contains("--logger \"trx;LogFileName=$trxFileName\"", runTests, StringComparison.Ordinal);
        Assert.Contains("-c $Configuration", runTests, StringComparison.Ordinal);
        Assert.Contains("--nologo", runTests, StringComparison.Ordinal);
        Assert.Contains("exit $LASTEXITCODE", runTests, StringComparison.Ordinal);

        // build.ps1 must delegate per project and no longer run dotnet test itself.
        var buildScript = File.ReadAllText(Path.Combine(RepositoryRoot, "scripts", "build.ps1"));
        Assert.Contains("& $testScript -Configuration $Configuration -Project 'Engine.Tests/Engine.Tests.csproj'", buildScript, StringComparison.Ordinal);
        Assert.Contains("& $testScript -Configuration $Configuration -Project 'Engine.Frontend.Tests/Engine.Frontend.Tests.csproj'", buildScript, StringComparison.Ordinal);
        Assert.Contains("& $testScript -Configuration $Configuration -Project 'Editor.Backend.Tests/Editor.Backend.Tests.csproj'", buildScript, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet test", buildScript, StringComparison.Ordinal);

        // The backend's argument template mirrors the script's flags: per
        // project (never the .sln), TRX logger, artifacts/test-results.
        // C# string-literal escapes are normalized so the template compares
        // against the runtime argument shape.
        var service = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Diagnostics", "TestRunnerService.cs"));
        var serviceNormalized = service.Replace("\\\"", "\"", StringComparison.Ordinal);
        Assert.Contains(
            "test \"{0}\" -c {1} --nologo --results-directory \"{2}\" --logger \"trx;LogFileName={3}\"",
            serviceNormalized,
            StringComparison.Ordinal);
        Assert.Contains("\"artifacts\", \"test-results\"", service, StringComparison.Ordinal);
    }

    [Fact]
    public void BackendCatalogMatchesTheProjectsBuildPs1Runs()
    {
        // TestRunnerCatalog is the tool's copy of the three test projects;
        // build.ps1's run-tests.ps1 invocations are the authority.
        var buildScript = File.ReadAllText(Path.Combine(RepositoryRoot, "scripts", "build.ps1"));
        var service = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Diagnostics", "TestRunnerService.cs"));

        foreach (var project in new[] { "Engine.Tests", "Engine.Frontend.Tests", "Editor.Backend.Tests" })
        {
            var projectArgument = $"{project}/{project}.csproj";
            Assert.Contains(projectArgument, buildScript, StringComparison.Ordinal);
            Assert.Contains($"new TestRunnerProject(\"{project}\", \"{projectArgument}\")", service, StringComparison.Ordinal);
        }
    }

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

    private static string SettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-test-runner-bundle-{Guid.NewGuid():N}.json");

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
