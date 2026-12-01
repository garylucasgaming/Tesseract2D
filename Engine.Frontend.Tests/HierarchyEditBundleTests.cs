using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React hierarchy artifact. The edit controls live inside the
/// hierarchy tool only and communicate exclusively through public backend commands.
/// </summary>
public class HierarchyEditBundleTests
{
    private static readonly string[] ScopedSelectors =
    {
        ".hierarchy-tool",
        ".hierarchy-edit-controls",
        ".hierarchy-add-controls",
    };

    private static readonly string[] ClassTokens =
    {
        "hierarchy-add-controls",
        "hierarchy-control-label",
        "hierarchy-edit-error",
    };

    private static readonly string[] CommandIds =
    {
        "entity.add",
        "entity.rename",
        "entity.reparent",
        "entity.delete",
    };

    private static readonly string[] AccessibleLabels =
    {
        "New entity name",
        "Add Entity",
        "Delete",
    };

    private static readonly string[] TreeSelectors =
    {
        ".hierarchy-tree",
        ".tree-row",
        ".tree-chevron",
        ".tree-children",
        ".hierarchy-context-menu",
        ".hierarchy-drop-target",
    };

    private static readonly string[] TreeSourceTokens =
    {
        "draggable",
        "onDragStart",
        "onDragOver",
        "onDrop",
        "collectDescendantIds",
        "onContextMenu",
        "expanded",
        "aria-expanded",
        "Create Empty",
        "Reparent to Root",
        "Clear Selection",
    };

    [Fact]
    public void ShippedBundleContainsScopedHierarchyEditControls()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }

        foreach (var token in ClassTokens)
        {
            Assert.Contains(token, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleWiresAllFourEntityCommands()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        foreach (var commandId in CommandIds)
        {
            Assert.Contains($"\"{commandId}\"", bundle, StringComparison.Ordinal);
        }

        Assert.Contains("hierarchy.refresh", bundle, StringComparison.Ordinal);
        Assert.Contains("selection.set", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleRendersAccessibleHierarchyEditLabels()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("aria-label", bundle, StringComparison.Ordinal);
        Assert.Contains("role:\"alert\"", bundle, StringComparison.Ordinal);
        foreach (var label in AccessibleLabels)
        {
            Assert.Contains(label, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HierarchySourceSendsCommandsWithoutMutatingLiveObjects()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "HierarchyTool.jsx"));

        Assert.Contains("hierarchy-tool", source, StringComparison.Ordinal);
        foreach (var commandId in CommandIds)
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        Assert.Contains("sendCommand", source, StringComparison.Ordinal);
        Assert.Contains("hierarchy-error", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new GameObject", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Engine.Core.ECS", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SetParent", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SceneSerializer", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SceneHierarchyTreeView", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchyBundleDeclaresScopedEditViews()
    {
        var viewsPath = Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "tools",
            "builtins",
            "hierarchy",
            "views.json");

        Assert.True(File.Exists(viewsPath), $"Missing hierarchy view config: {viewsPath}");
        var views = File.ReadAllText(viewsPath);
        Assert.Contains("\"kind\"", views, StringComparison.Ordinal);
        Assert.Contains("\"source\"", views, StringComparison.Ordinal);
        Assert.Contains("\"refreshOn\"", views, StringComparison.Ordinal);
        foreach (var commandId in CommandIds)
        {
            Assert.Contains(commandId, views, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HierarchySourceRendersNestedExpandableDraggableTree()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "HierarchyTool.jsx"));

        foreach (var token in TreeSourceTokens)
        {
            Assert.Contains(token, source, StringComparison.Ordinal);
        }

        Assert.Contains("childrenByParent", source, StringComparison.Ordinal);
        Assert.Contains("parentId", source, StringComparison.Ordinal);
        Assert.Contains("descendantIds.has", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchySourceGuardsDragDropAgainstSelfAndDescendantTargets()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "HierarchyTool.jsx"));

        Assert.Contains("const canDrop =", source, StringComparison.Ordinal);
        Assert.Contains("draggedId", source, StringComparison.Ordinal);
        Assert.Contains("entity.reparent", source, StringComparison.Ordinal);
        Assert.Contains("parentId: dragTargetId", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchySourceRemovesSelectedRenameParentPanel()
    {
        var source = ReadHierarchySource();

        Assert.DoesNotContain("hierarchy-selected-controls", source, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"New parent\"", NormalizeQuotes(source), StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"Reparent\"", NormalizeQuotes(source), StringComparison.Ordinal);
        Assert.Contains("entity.rename", source, StringComparison.Ordinal);
        Assert.Contains("entity.reparent", source, StringComparison.Ordinal);
        Assert.Contains("Create Empty", source, StringComparison.Ordinal);
        Assert.Contains("Delete", source, StringComparison.Ordinal);
        Assert.Contains("Clear Selection", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchySourceRendersFullWidthTreeWithoutComponentSummary()
    {
        var source = ReadHierarchySource();
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "styles.css"));

        Assert.DoesNotContain("tree-components", source, StringComparison.Ordinal);
        Assert.DoesNotContain("hierarchy-summary", source, StringComparison.Ordinal);
        Assert.Contains("min-width: 0", FindCssRule(css, ".hierarchy-tool .tree-row"), StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchySourceSupportsRootDropAndDoubleClickRename()
    {
        var source = ReadHierarchySource();

        Assert.Contains("onDoubleClick", source, StringComparison.Ordinal);
        Assert.Contains("renamingId", source, StringComparison.Ordinal);
        Assert.Contains("parentId: null", source, StringComparison.Ordinal);
        Assert.Contains("onDragOver", source, StringComparison.Ordinal);
        Assert.Contains("onDrop", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchyDropBetweenRowsDispatchesEntityReorder()
    {
        var source = ReadHierarchySource();
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("const [dropHint, setDropHint]", source, StringComparison.Ordinal);
        Assert.Contains("getBoundingClientRect", source, StringComparison.Ordinal);
        Assert.Contains("clientY", source, StringComparison.Ordinal);
        Assert.Contains("hierarchy-drop-before", source, StringComparison.Ordinal);
        Assert.Contains("hierarchy-drop-after", source, StringComparison.Ordinal);

        var reorder = FindBlock(source, "const reorderEntity =", "const writeIcon =");
        Assert.Contains("entity.reorder", reorder, StringComparison.Ordinal);
        Assert.Contains("{ id, targetId, position }", reorder, StringComparison.Ordinal);

        var ownEventSources = FindBlock(source, "const OWN_EVENT_SOURCES = new Set([", "]);");
        Assert.Contains("\"entity.reorder\"", NormalizeQuotes(ownEventSources), StringComparison.Ordinal);

        Assert.Contains("\"entity.reorder\"", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchyDropOnRowStillReparents()
    {
        var source = ReadHierarchySource();
        var handleDrop = FindBlock(source, "const handleDrop =", "const handleTreeDragOver");

        Assert.Contains("entity.reparent", handleDrop, StringComparison.Ordinal);
        Assert.Contains("parentId: dragTargetId", handleDrop, StringComparison.Ordinal);
        Assert.Contains("event.stopPropagation()", handleDrop, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchyDropHintCssDeclaresInsertionLine()
    {
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "styles.css"));
        var bundle = ReadGeneratedBundle();

        var rule = FindCssRule(css, ".hierarchy-drop-line");
        Assert.Contains("position: absolute", rule, StringComparison.Ordinal);
        Assert.Contains("height: 2px", rule, StringComparison.Ordinal);
        Assert.Contains("top: 0", FindCssRule(css, ".hierarchy-drop-line.before"), StringComparison.Ordinal);
        Assert.Contains("bottom: 0", FindCssRule(css, ".hierarchy-drop-line.after"), StringComparison.Ordinal);

        Assert.Contains(".hierarchy-drop-line{", bundle, StringComparison.Ordinal);
        Assert.Contains("height:2px", bundle, StringComparison.Ordinal);
        Assert.Contains(".hierarchy-drop-line.before{", bundle, StringComparison.Ordinal);
        Assert.Contains(".hierarchy-drop-line.after{", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsScopedHierarchyTreeAndContextMenu()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in TreeSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    private static string ReadHierarchySource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "HierarchyTool.jsx"));

    private static string FindBlock(string source, string startToken, string endToken)
    {
        var start = source.IndexOf(startToken, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing source block start: {startToken}.");
        var end = source.IndexOf(endToken, start + startToken.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing source block end: {endToken}.");
        return source.Substring(start, end - start);
    }

    private static string FindCssRule(string css, string selector)
    {
        var index = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(index >= 0, $"Missing CSS rule for {selector}.");
        var end = css.IndexOf('}', index);
        Assert.True(end > index, $"Unclosed CSS rule for {selector}.");
        return css.Substring(index, end - index);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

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
