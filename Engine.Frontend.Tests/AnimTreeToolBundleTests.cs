using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the AnimationTree tool: its ToolHost body registration, the
/// <c>animtree.*</c> commands it dispatches (plus the shared sheet/schema
/// commands its inspectors reuse), the frontend film-strip math, and the
/// manifest/README contracts.
/// </summary>
public class AnimTreeToolBundleTests
{
    private static readonly string[] AnimTreeCommands =
    {
        "animtree.list",
        "animtree.get",
        "animtree.open",
        "animtree.save",
        "animtree.validate",
    };

    // Commands the tool source actually dispatches. The manifest also declares
    // `animtree.get` (like graph-editor does for graph.get) but open covers the
    // editing round trip.
    private static readonly string[] WiredAnimTreeCommands =
    {
        "animtree.list",
        "animtree.open",
        "animtree.save",
        "animtree.validate",
    };

    [Fact]
    public void ToolHostRegistersTheAnimationTreeBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("'animation-tree': AnimationTreeTool", host, StringComparison.Ordinal);
        Assert.Contains("import AnimationTreeTool from './AnimationTreeTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimationTreeSourceWiresAllAnimTreeCommands()
    {
        var source = ReadAnimationTreeSource();

        foreach (var commandId in WiredAnimTreeCommands)
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        // Saving is an asset write only: never MutatesScene, so the tool
        // ignores its own ProjectFilesChanged envelopes.
        Assert.Contains("SELF_SOURCES = new Set(['animtree.save'])", source, StringComparison.Ordinal);

        // The inspectors reuse the existing shared commands instead of a
        // dedicated backend command: sheet keys/previews for the film strips,
        // and the Inspector's component-type/property schema for conditions.
        Assert.Contains("'spritesheet.keys'", source, StringComparison.Ordinal);
        Assert.Contains("'spritesheet.get'", source, StringComparison.Ordinal);
        Assert.Contains("'component.types.list'", source, StringComparison.Ordinal);
        Assert.Contains("'property.describe'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimationTreeSourceMirrorsCanvasAndPortRules()
    {
        var source = ReadAnimationTreeSource();

        // Live mirror of Engine's NodeGraph.ArePortTypesCompatible so
        // incompatible links are rejected while dragging; 'event' cell ports
        // are visual only and never match a receiver port.
        Assert.Contains("function portTypesCompatible(", source, StringComparison.Ordinal);

        // Pan/zoom on the pointer, drag-connect between typed ports.
        Assert.Contains("onPointerMove={onPointerMove}", source, StringComparison.Ordinal);
        Assert.Contains("onWheel={onWheel}", source, StringComparison.Ordinal);
        Assert.Contains("startConnect", source, StringComparison.Ordinal);
        Assert.Contains("finishConnect", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimationTreeSourceComputesFilmStripsHeadlessly()
    {
        // Animated previews are frontend-computed: the same headless grid math
        // SpriteEditorTool implements, stepping frames on a frontend timer; the
        // backend only serves the sheet texture via spritesheet.get.
        var source = ReadAnimationTreeSource();
        var spriteEditor = ReadComponent("SpriteEditorTool.jsx");

        foreach (var marker in new[] { "function computeGrid(", "function cellRectangle(" })
        {
            Assert.Contains(marker, source, StringComparison.Ordinal);
            Assert.Contains(marker, spriteEditor, StringComparison.Ordinal);
        }

        Assert.Contains("function stepFrame(", source, StringComparison.Ordinal);
        Assert.Contains("textureDataUrl", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AnimationTreeManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "animation-tree", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "animation-tree", "README.md"));

        foreach (var commandId in AnimTreeCommands)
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
    public void AnimationTreeStateDescriptorsShipAsDeclarativeFiles()
    {
        var directory = Path.Combine(RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes");

        var state = File.ReadAllText(Path.Combine(directory, "anim.state.nodetype.yaml"));
        Assert.Contains("Id: anim.state", state, StringComparison.Ordinal);
        Assert.Contains("Type: flow", state, StringComparison.Ordinal);

        var animation = File.ReadAllText(Path.Combine(directory, "anim.animation.nodetype.yaml"));
        Assert.Contains("Id: anim.animation", animation, StringComparison.Ordinal);
        Assert.Contains("Type: flow", animation, StringComparison.Ordinal);
        Assert.Contains("exposeCellPorts", animation, StringComparison.Ordinal);

        var entry = File.ReadAllText(Path.Combine(directory, "anim.entry.nodetype.yaml"));
        Assert.Contains("Id: anim.entry", entry, StringComparison.Ordinal);

        var anyState = File.ReadAllText(Path.Combine(directory, "anim.any.nodetype.yaml"));
        Assert.Contains("Id: anim.any", anyState, StringComparison.Ordinal);
        Assert.Contains("Type: flow", anyState, StringComparison.Ordinal);
    }

    private static string ReadAnimationTreeSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "AnimationTreeTool.jsx"));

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
