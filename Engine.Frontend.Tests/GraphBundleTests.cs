using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the GraphEditor tool: its ToolHost body registration, the
/// <c>graph.*</c> commands it dispatches, the client-side port-type mirror,
/// and the manifest/README contracts.
/// </summary>
public class GraphBundleTests
{
    [Fact]
    public void ToolHostRegistersTheGraphEditorBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("'graph-editor': GraphEditorTool", host, StringComparison.Ordinal);
        Assert.Contains("import GraphEditorTool from './GraphEditorTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void GraphEditorSourceWiresAllGraphCommands()
    {
        var source = ReadGraphEditorSource();

        foreach (var commandId in new[]
                 {
                     "graph.list",
                     "graph.open",
                     "graph.save",
                     "graph.validate",
                     "graph.nodeTypes",
                 })
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        // Saving never mutates the scene: only asset files and ProjectFilesChanged.
        Assert.Contains("SELF_SOURCES = new Set(['graph.save'])", source, StringComparison.Ordinal);
    }

    [Fact]
    public void GraphEditorSourceMirrorsPortTypeRulesAndCanvasInteraction()
    {
        var source = ReadGraphEditorSource();

        // Live mirror of Engine's NodeGraph.ArePortTypesCompatible so
        // incompatible links are rejected while dragging.
        Assert.Contains("function portTypesCompatible(", source, StringComparison.Ordinal);
        Assert.Contains("data:*", source, StringComparison.Ordinal);

        // Pan/zoom on the pointer, drag-connect between typed ports.
        Assert.Contains("onPointerMove={onPointerMove}", source, StringComparison.Ordinal);
        Assert.Contains("onWheel={onWheel}", source, StringComparison.Ordinal);
        Assert.Contains("startConnect", source, StringComparison.Ordinal);
        Assert.Contains("finishConnect", source, StringComparison.Ordinal);
    }

    [Fact]
    public void GraphEditorManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "graph-editor", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "graph-editor", "README.md"));

        foreach (var commandId in new[]
                 {
                     "graph.list",
                     "graph.open",
                     "graph.save",
                     "graph.validate",
                     "graph.nodeTypes",
                 })
        {
            Assert.Contains($"\"{commandId}\"", manifest, StringComparison.Ordinal);
            Assert.Contains($"`{commandId}`", readme, StringComparison.Ordinal);
        }

        Assert.Contains("\"files:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"files:write\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"surface\": \"react\"", manifest, StringComparison.Ordinal);
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NodeTypesShipAsDeclarativeDescriptorFiles()
    {
        // Decision 1 of the node graph plan: descriptors are declarative YAML,
        // not codegen — the framework's samples are the reference pattern.
        var nodeTypesDirectory = Path.Combine(
            RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes");
        var echo = File.ReadAllText(Path.Combine(nodeTypesDirectory, "sample.echo.nodetype.yaml"));

        Assert.Contains("Id: sample.echo", echo, StringComparison.Ordinal);
        Assert.Contains("Type: flow", echo, StringComparison.Ordinal);
        Assert.Contains("data:number", echo, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(nodeTypesDirectory, "sample.number.nodetype.yaml")));
    }

    private static string ReadGraphEditorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "GraphEditorTool.jsx"));

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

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
