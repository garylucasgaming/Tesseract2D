using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the TimelineEditor tool: its ToolHost body registration, the three
/// <c>timeline.*</c> commands it dispatches, the inspector widget branch, and
/// the manifest/README contracts.
/// </summary>
public class TimelineBundleTests
{
    [Fact]
    public void ToolHostRegistersTheTimelineEditorBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("'timeline-editor': TimelineEditorTool", host, StringComparison.Ordinal);
        Assert.Contains("import TimelineEditorTool from './TimelineEditorTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void TimelineEditorSourceWiresAllThreeTimelineCommands()
    {
        var source = ReadTimelineEditorSource();

        foreach (var commandId in new[]
                 {
                     "timeline.list",
                     "timeline.get",
                     "timeline.save",
                 })
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        // Saving never mutates the scene: only asset files and ProjectFilesChanged.
        // hierarchy.refresh is filtered too: it emits SceneHierarchyChanged, so
        // treating it as a refresh signal would re-arm the tool's own read.
        Assert.Contains("SELF_SOURCES = new Set(['timeline.save', 'hierarchy.refresh'])", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TimelineEditorSourceRendersFlatSequentialSteps()
    {
        var source = ReadTimelineEditorSource();
        var styles = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));

        // A timeline is one flat ordered step list: loaded chains flatten in
        // order and save writes a single implicit 'main' chain. Steps render
        // top-down in execution order with numbered, draggable rows.
        Assert.Contains("function flattenChains(", source, StringComparison.Ordinal);
        Assert.Contains("name: 'main'", source, StringComparison.Ordinal);
        Assert.Contains("draggable", source, StringComparison.Ordinal);
        Assert.Contains("timeline-step-summary", source, StringComparison.Ordinal);
        Assert.Contains("is-selected", source, StringComparison.Ordinal);

        // The action bar pairs Add event / Add wait with one move set; the
        // scale slider is gone (fixed presentation, no px/s control).
        Assert.Contains("Add event", source, StringComparison.Ordinal);
        Assert.Contains("Add wait", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Add chain", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Move Up", source, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"range\"", source, StringComparison.Ordinal);

        // Text inputs carry an explicit type so the .tool-window input
        // styling convention applies to them.
        Assert.Contains("type=\"text\"", source, StringComparison.Ordinal);

        Assert.Contains(".timeline-editor .timeline-step", styles, StringComparison.Ordinal);
        Assert.Contains(".timeline-editor button,", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("#3fd0c9", source, StringComparison.Ordinal);

        // Event steps edit target/component/method; waits edit seconds.
        Assert.Contains("Target Object", source, StringComparison.Ordinal);
        Assert.Contains("Target Component", source, StringComparison.Ordinal);
        Assert.Contains("Target Method", source, StringComparison.Ordinal);
        Assert.Contains("Seconds", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TimelineEditorManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "timeline-editor", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "timeline-editor", "README.md"));

        foreach (var commandId in new[]
                 {
                     "timeline.list",
                     "timeline.get",
                     "timeline.save",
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
    public void InspectorTimelineWidgetBranchesRenderPickerAndToolLink()
    {
        var source = ReadComponent("InspectorTool.jsx");

        // The [Timeline] widget branch and the timeline-key picker list.
        Assert.Contains("field.widget === 'timeline'", source, StringComparison.Ordinal);
        Assert.Contains("'inspector-timeline-keys'", source, StringComparison.Ordinal);
        Assert.Contains("assetType: 'timeline'", source, StringComparison.Ordinal);
        Assert.Contains("tools.open', { id: 'timeline-editor' }", source, StringComparison.Ordinal);
    }

    private static string ReadTimelineEditorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "TimelineEditorTool.jsx"));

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
