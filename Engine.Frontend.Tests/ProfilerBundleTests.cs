using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contracts for the Profiler tool panel (debug tools plan, Tool 1).
/// These read the repository JSX/manifest sources directly (like the other
/// tool contract tests); they lock the polled command-bridge contract that the
/// backend's profiler.* commands provide.
/// </summary>
public sealed class ProfilerBundleTests
{
    [Fact]
    public void ManifestDeclaresTheProfilerCommandSurface()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "profiler", "tool.json"));

        Assert.Equal("profiler", manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal(
            new[] { "profiler.stats", "profiler.setEnabled", "profiler.reset" },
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

        foreach (var command in new[] { "profiler.stats", "profiler.setEnabled", "profiler.reset" })
        {
            Assert.Contains(command, host.RegisteredCommandIds);
        }
    }

    [Fact]
    public void ToolHostMapsTheProfilerToolToItsReactBody()
    {
        var hostSource = ReadComponent("ToolHost.jsx");

        Assert.Contains("import ProfilerTool from './ProfilerTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("profiler: ProfilerTool", hostSource, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelPollsTheStatsCommandInsteadOfSubscribingToEvents()
    {
        // Polled commands are the decided readout mechanism for profiler data.
        var source = ReadComponent("ProfilerTool.jsx");

        Assert.Contains("sendCommand('profiler.stats', {})", source, StringComparison.Ordinal);
        Assert.Contains("setInterval", source, StringComparison.Ordinal);
        Assert.DoesNotContain("subscribe(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelWiresToggleAndResetThroughTheBackendCommands()
    {
        var source = ReadComponent("ProfilerTool.jsx");

        Assert.Contains("sendCommand('profiler.setEnabled', { enabled })", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('profiler.reset', {})", source, StringComparison.Ordinal);
        Assert.Contains("profiler-frames", source, StringComparison.Ordinal);
        Assert.Contains("profiler-sections", source, StringComparison.Ordinal);
    }

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

    private static string SettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-profiler-bundle-{Guid.NewGuid():N}.json");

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
