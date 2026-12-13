using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contracts for the Runtime Console (debug tools plan, Tool 5). The
/// runtime command row lives inside the existing Console panel bundle, so the
/// console-parity tests keep owning the log readout; these lock the runtime
/// addition: the polled console.* command-bridge contract, the toggle gate,
/// and the session frame seam that reaches the live runtime GameHost.
/// </summary>
public sealed class RuntimeConsoleBundleTests
{
    [Fact]
    public void ConsoleManifestDeclaresTheRuntimeCommandSurface()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "console", "tool.json"));

        Assert.Equal("console", manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.Contains("log.replay", manifest.Commands);
        Assert.Contains("console.exec", manifest.Commands);
        Assert.Contains("console.setEnabled", manifest.Commands);
        Assert.Contains("console.status", manifest.Commands);
        Assert.Contains("diagnostics:read", manifest.Permissions);
        Assert.Contains("diagnostics:write", manifest.Permissions);
    }

    [Fact]
    public void ManifestCommandsAreRegisteredInTheBackendCatalog()
    {
        // Same gate as BuiltInToolManifestTests.BuiltInsDeclareOnlyCommandsPresentInCommandDescribe,
        // scoped to this tool: each declared command must exist on the bridge.
        using var host = new Engine.Frontend.Host.EditorBackendHost(SettingsPath());

        foreach (var command in new[] { "console.exec", "console.setEnabled", "console.status" })
        {
            Assert.Contains(command, host.RegisteredCommandIds);
        }
    }

    [Fact]
    public void PanelPollsStatusAndExecutesThroughTheBridge()
    {
        // Polled commands are the decided mechanism: the runtime row polls
        // console.status instead of subscribing to push events; execution is
        // a pull of console.exec with the typed command string.
        var source = ReadComponent("ConsoleTool.jsx");

        Assert.Contains("sendCommand('console.status', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('console.setEnabled', { enabled })", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('console.exec', { command: text })", source, StringComparison.Ordinal);
        Assert.Contains("setInterval", source, StringComparison.Ordinal);
        Assert.Contains("console-runtime-input", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelShowsAClearDisabledStateForToggleAndHostAvailability()
    {
        var source = ReadComponent("ConsoleTool.jsx");

        Assert.Contains("runtimeEnabled", source, StringComparison.Ordinal);
        Assert.Contains("runtimeHostAvailable", source, StringComparison.Ordinal);
        Assert.Contains("disabled={runtimeDisabled", source, StringComparison.Ordinal);
        Assert.Contains("Runtime console tool is off", source, StringComparison.Ordinal);
        Assert.Contains("No live runtime host", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BackendRoutesExecThroughTheSessionFrameSeamToTheLiveHost()
    {
        // The routing seam is the viewport frame source: the session resolves
        // one consistent host tuple; no second host lookup or cross-process
        // mechanism is invented. Execution is the host's own editor command
        // path (GameHost.TryExecuteCommand), gated on the RuntimeConsole
        // engine toggle like the profiler and test runner tools.
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Diagnostics", "RuntimeConsoleCommands.cs"));

        Assert.Contains("session.TryGetViewportFrame(out var frame)", source, StringComparison.Ordinal);
        Assert.Contains("frame.Host.TryExecuteCommand(command!)", source, StringComparison.Ordinal);
        Assert.Contains("DebugTools.IsEnabled(DebugTool.RuntimeConsole)", source, StringComparison.Ordinal);
        Assert.Contains("CommandBlockedException", source, StringComparison.Ordinal);
        Assert.Contains("TESSERACT2D_TOOL_RUNTIME_CONSOLE", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BackendHostRegistersTheRuntimeConsoleWithTheSceneSession()
    {
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "Host", "EditorBackendHost.cs"));

        Assert.Contains(
            "RuntimeConsoleCommands.Register(Catalog, SceneSession);",
            hostSource,
            StringComparison.Ordinal);
    }

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

    private static string SettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-runtime-console-bundle-{Guid.NewGuid():N}.json");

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
