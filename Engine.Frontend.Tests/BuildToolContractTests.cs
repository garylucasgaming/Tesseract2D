using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the Build tool wiring: the React body talks to the three build
/// commands, the tool host routes its id, and the shipped manifest stays a
/// built-in.
/// </summary>
public class BuildToolContractTests : IDisposable
{
    private readonly string _root;

    public BuildToolContractTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-build-tool-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void BuildBodyCallsTargetDiscoveryAndRun()
    {
        var source = ReadFrontend("components", "BuildTool.jsx");

        Assert.Contains("sendCommand('build.targets.list')", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('build.run', { target: selectedId })", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('build.reveal', { target: result.targetId })", source, StringComparison.Ordinal);
        Assert.Contains("disabled={!canBuild}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolHostRoutesBuildToTheReactBody()
    {
        var source = ReadFrontend("components", "ToolHost.jsx");

        Assert.Contains("import BuildTool from './BuildTool.jsx';", source, StringComparison.Ordinal);
        Assert.Contains("build: BuildTool,", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildIsABuiltInReactToolWithBothCommands()
    {
        Assert.Contains(BuiltInToolIds.Build, BuiltInToolIds.All);

        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "build", "tool.json"));

        Assert.Equal(BuiltInToolIds.Build, manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.Contains("build.targets.list", manifest.Commands);
        Assert.Contains("build.run", manifest.Commands);
        Assert.Contains("build.reveal", manifest.Commands);
    }

    [Fact]
    public async Task BuildCommandsAreRegisteredWithTheirPermissions()
    {
        using var host = new EditorBackendHost(Path.Combine(_root, "settings.json"));

        var described = await host.Catalog.DescribeAsync();
        var list = described.Single(item => item.Id == "build.targets.list");
        var run = described.Single(item => item.Id == "build.run");
        var reveal = described.Single(item => item.Id == "build.reveal");

        Assert.Equal(new[] { "project:read" }, list.Permissions);
        Assert.Equal(new[] { "project:manage" }, run.Permissions);
        Assert.False(run.MutatesScene);
        Assert.False(run.Undoable);
        Assert.True(run.RequiresEditorMode);
        Assert.Empty(run.EmittedEvents);
        Assert.Equal(new[] { "project:read" }, reveal.Permissions);
        Assert.False(reveal.MutatesScene);
        Assert.False(reveal.Undoable);
        Assert.False(reveal.RequiresEditorMode);
        Assert.Empty(reveal.EmittedEvents);
    }

    private static string ReadFrontend(params string[] parts)
        => File.ReadAllText(Path.Combine(
            new[] { RepositoryRoot, "Engine.Frontend", "frontend", "src" }.Concat(parts).ToArray()));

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
