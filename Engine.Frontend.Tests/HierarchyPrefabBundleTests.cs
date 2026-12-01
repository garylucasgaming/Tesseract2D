using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the hierarchy prefab actions: the "Make Prefab"/"Load Prefab" context
/// menu items, their dialog UI, and the three backend commands they dispatch.
/// </summary>
public class HierarchyPrefabBundleTests
{
    [Fact]
    public void HierarchySourceWiresAllThreePrefabCommands()
    {
        var source = ReadHierarchySource();

        Assert.Contains("prefab.list", source, StringComparison.Ordinal);
        Assert.Contains("prefab.create", source, StringComparison.Ordinal);
        Assert.Contains("prefab.instantiate", source, StringComparison.Ordinal);

        var ownEventSources = FindBlock(source, "const OWN_EVENT_SOURCES = new Set([", "]);");
        Assert.Contains("\"prefab.create\"", NormalizeQuotes(ownEventSources), StringComparison.Ordinal);
        Assert.Contains("\"prefab.instantiate\"", NormalizeQuotes(ownEventSources), StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchySourceRendersPrefabContextMenuActionsAndDialogs()
    {
        var source = ReadHierarchySource();

        Assert.Contains("Make Prefab…", source, StringComparison.Ordinal);
        Assert.Contains("Load Prefab…", source, StringComparison.Ordinal);
        Assert.Contains("hierarchy-modal-overlay", source, StringComparison.Ordinal);
        Assert.Contains("hierarchy-modal-list", source, StringComparison.Ordinal);
        Assert.Contains("hierarchy-prefab-item", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Prefab name\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Filter prefabs\"", source, StringComparison.Ordinal);
        Assert.Contains("role=\"dialog\"", source, StringComparison.Ordinal);
        Assert.Contains("parentId: selected", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsPrefabDialogAndCommandIds()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("\"prefab.list\"", bundle, StringComparison.Ordinal);
        Assert.Contains("\"prefab.create\"", bundle, StringComparison.Ordinal);
        Assert.Contains("\"prefab.instantiate\"", bundle, StringComparison.Ordinal);
        Assert.Contains("Make Prefab…", bundle, StringComparison.Ordinal);
        Assert.Contains("Load Prefab…", bundle, StringComparison.Ordinal);
        Assert.Contains(".hierarchy-modal-overlay", bundle, StringComparison.Ordinal);
        Assert.Contains(".hierarchy-modal-list", bundle, StringComparison.Ordinal);
        Assert.Contains(".hierarchy-prefab-item", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchyManifestDeclaresPrefabCommandsAndFilePermissions()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "tools",
            "builtins",
            "hierarchy",
            "tool.json"));

        Assert.Contains("\"prefab.list\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"prefab.create\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"prefab.instantiate\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"files:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"files:write\"", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void PrefabDialogCssDeclaresOverlayAndList()
    {
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "styles.css"));

        Assert.Contains(".hierarchy-modal-overlay {", css, StringComparison.Ordinal);
        Assert.Contains("z-index: 60", FindCssRule(css, ".hierarchy-modal-overlay"), StringComparison.Ordinal);
        Assert.Contains(".hierarchy-modal-list {", css, StringComparison.Ordinal);
        Assert.Contains("overflow-y: auto", FindCssRule(css, ".hierarchy-modal-list"), StringComparison.Ordinal);
        Assert.Contains(".hierarchy-prefab-item {", css, StringComparison.Ordinal);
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
