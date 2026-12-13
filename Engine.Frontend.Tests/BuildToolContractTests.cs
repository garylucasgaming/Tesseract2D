using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the Build tool wiring: the React body talks to the build-job flow
/// plus target/reveal commands, the tool host routes its id, and the shipped
/// manifest stays a built-in.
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
    public void BuildBodyListsTargetsAndRidesTheJobFlow()
    {
        var source = ReadFrontend("components", "BuildTool.jsx");

        Assert.Contains("sendCommand('build.targets.list')", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('build.jobs.start', { kind: 'package', target: selectedId })", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('build.jobs.status')", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('build.reveal', { target: result.targetId })", source, StringComparison.Ordinal);
        Assert.Contains("disabled={!canBuild}", source, StringComparison.Ordinal);
        // Progress/completion arrive through the backend job events, not polling.
        Assert.Contains("'BuildJobUpdated'", source, StringComparison.Ordinal);
        Assert.Contains("'BuildJobCompleted'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolHostRoutesBuildToTheReactBody()
    {
        var source = ReadFrontend("components", "ToolHost.jsx");

        Assert.Contains("import BuildTool from './BuildTool.jsx';", source, StringComparison.Ordinal);
        Assert.Contains("build: BuildTool,", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildIsABuiltInReactToolWithAllCommands()
    {
        Assert.Contains(BuiltInToolIds.Build, BuiltInToolIds.All);

        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "build", "tool.json"));

        Assert.Equal(BuiltInToolIds.Build, manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.Contains("build.targets.list", manifest.Commands);
        Assert.Contains("build.run", manifest.Commands);
        Assert.Contains("build.reveal", manifest.Commands);
        Assert.Contains("build.jobs.start", manifest.Commands);
        Assert.Contains("build.jobs.status", manifest.Commands);
        Assert.Contains("build.jobs.cancel", manifest.Commands);
        Assert.Contains("BuildJobUpdated", manifest.Events);
        Assert.Contains("BuildJobCompleted", manifest.Events);
    }

    [Fact]
    public async Task BuildCommandsAreRegisteredWithTheirPermissions()
    {
        using var host = new EditorBackendHost(Path.Combine(_root, "settings.json"));

        var described = await host.Catalog.DescribeAsync();
        var list = described.Single(item => item.Id == "build.targets.list");
        var run = described.Single(item => item.Id == "build.run");
        var reveal = described.Single(item => item.Id == "build.reveal");
        var start = described.Single(item => item.Id == "build.jobs.start");
        var status = described.Single(item => item.Id == "build.jobs.status");
        var cancel = described.Single(item => item.Id == "build.jobs.cancel");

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

        // The job surface mirrors build.run's gate: starting one package job is
        // an editor-mode, project:manage action; status is read-only; cancel is
        // project:manage and stays available while the simulation plays.
        Assert.Equal(new[] { "project:manage" }, start.Permissions);
        Assert.True(start.RequiresEditorMode);
        Assert.False(start.MutatesScene);
        Assert.False(start.Undoable);
        Assert.Empty(start.EmittedEvents);
        Assert.Equal(new[] { "project:read" }, status.Permissions);
        Assert.False(status.RequiresEditorMode);
        Assert.Empty(status.EmittedEvents);
        Assert.Equal(new[] { "project:manage" }, cancel.Permissions);
        Assert.False(cancel.RequiresEditorMode);
        Assert.Empty(cancel.EmittedEvents);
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
