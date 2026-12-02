using System.Text.RegularExpressions;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source/bundle contracts for the Assets browser: scoped selectors, accessible
/// controls, the approved file command set (including the A24 preview command),
/// drag-and-drop import, and the preview honest limitations.
/// </summary>
public sealed class AssetsBrowserBundleTests
{
    private static readonly string[] ScopedSelectors =
    {
        ".assets-browser-tool .preview-pane",
        ".assets-browser-tool .assets-error",
        ".assets-browser-tool .assets-folder-tree",
        ".assets-browser-tool .assets-breadcrumbs",
        ".assets-browser-tool .asset-tree-row",
        ".assets-browser-tool .assets-context-menu",
    };

    private static readonly string[] AccessibleLabels =
    {
        "Assets browser",
        "Preview pane",
        "Assets folder tree",
        "Breadcrumbs",
        "Open",
        "New Folder",
        "Open folder location",
        "Rename",
        "Delete",
        "Reveal in Explorer",
        "Import hint",
    };

    private static readonly string[] ApprovedCommandIds =
    {
        "files.list",
        "files.createFolder",
        "files.createFile",
        "files.createScript",
        "files.delete",
        "files.import",
        "files.preview",
        "files.rename",
        "files.open",
        "files.reveal",
        "assets.pendingNavigate",
        "scene.activate",
    };

    private static readonly string[] SourceCommandIds =
    {
        "files.list",
        "files.createFolder",
        "files.createScript",
        "files.import",
        "files.preview",
        "files.delete",
        "files.rename",
        "files.open",
        "files.reveal",
        "assets.pendingNavigate",
        "scene.activate",
    };

    private static readonly string[] ForbiddenTokens =
    {
        "fetch(",
        "window.fs",
        "FileReader",
        "Editor.Backend",
    };

    [Fact]
    public void ShippedBundleContainsScopedAssetsBrowserSelectors()
    {
        var bundle = ReadGeneratedBundle();
        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessibleAssetsBrowserControls()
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
    public void ReactSourceUsesOnlyApprovedCommandsAndNoForbiddenAccess()
    {
        var source = ReadSource();
        var ids = Regex.Matches(source, @"'((?:files|scene|assets)\.[A-Za-z.]+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(SourceCommandIds.OrderBy(id => id, StringComparer.Ordinal), ids);
        foreach (var token in ForbiddenTokens)
        {
            Assert.DoesNotContain(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleUsesApprovedCommandsAndContainsHonestPreviewCopy()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var source = ReadSource();
        var commandIds = Regex.Matches(source, @"'((?:files|scene|assets)\.[A-Za-z.]+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(SourceCommandIds.OrderBy(id => id, StringComparer.Ordinal), commandIds);
        Assert.Contains("\"files.list\"", bundle, StringComparison.Ordinal);
        Assert.Contains("asset-preview-image", bundle, StringComparison.Ordinal);
        Assert.Contains("asset-preview-text", bundle, StringComparison.Ordinal);
        foreach (var token in ForbiddenTokens)
        {
            Assert.DoesNotContain(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AssetsSourceImplementsExplorerTreeBreadcrumbsAndContextActions()
    {
        var source = ReadSource();
        foreach (var selector in new[]
                 {
                     "assets-folder-tree",
                     "assets-breadcrumbs",
                     "asset-tree-row",
                     "assets-context-menu",
                 })
        {
            Assert.Contains(selector, source, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("asset-details-pane", source, StringComparison.Ordinal);
        Assert.Contains("onContextMenu", source, StringComparison.Ordinal);
        Assert.Contains("onDoubleClick", source, StringComparison.Ordinal);
        Assert.Contains(".scene", source, StringComparison.Ordinal);
        Assert.Contains("scene.activate", source, StringComparison.Ordinal);
        Assert.Contains("files.rename", source, StringComparison.Ordinal);
        Assert.Contains("files.delete", source, StringComparison.Ordinal);
        Assert.Contains("files.reveal", source, StringComparison.Ordinal);
        Assert.Contains("files.preview", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AssetsSourceRendersFilesInPrimaryTree()
    {
        var source = ReadSource();
        var start = source.IndexOf("const renderTreeRows", StringComparison.Ordinal);
        Assert.True(start >= 0, "Missing renderTreeRows block.");
        var end = source.IndexOf("}, [busy, dropHasFiles", start, StringComparison.Ordinal);
        Assert.True(end > start, "Unclosed renderTreeRows block.");
        var renderTreeRows = source.Substring(start, end - start);

        Assert.Contains("treeCache[parent]", renderTreeRows, StringComparison.Ordinal);
        Assert.Contains("entry.kind === 'folder'", renderTreeRows, StringComparison.Ordinal);
        Assert.Contains("onDoubleClick={() => openEntry(entry)}", renderTreeRows, StringComparison.Ordinal);
        Assert.DoesNotContain("asset-details-pane", source, StringComparison.Ordinal);
        Assert.DoesNotContain("asset-list", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AssetsSourceUsesAuthoredKindIcons()
    {
        var source = ReadSource();

        Assert.Contains("function assetIcon(", source, StringComparison.Ordinal);
        Assert.Contains("<svg", source, StringComparison.Ordinal);
        Assert.Contains("asset-tree-icon", source, StringComparison.Ordinal);
        foreach (var token in ForbiddenTokens)
        {
            Assert.DoesNotContain(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleExposesTheDragDropImportFlow()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var source = ReadSource();

        Assert.Contains("\"files.import\"", bundle, StringComparison.Ordinal);
        Assert.Contains("files.import", source, StringComparison.Ordinal);
        Assert.Contains("contentBase64", source, StringComparison.Ordinal);
        Assert.Contains("bufferToBase64", source, StringComparison.Ordinal);
        Assert.Contains("onDrop", source, StringComparison.Ordinal);
        Assert.Contains("onDragOver", source, StringComparison.Ordinal);
        Assert.Contains("dropHasFiles", source, StringComparison.Ordinal);
        Assert.Contains("MAX_IMPORT_BYTES", source, StringComparison.Ordinal);
        Assert.Contains("assets-context-menu", source, StringComparison.Ordinal);

        // The New File / C# template UI is removed in A19; import supersedes it.
        Assert.DoesNotContain("files.createTemplate", source, StringComparison.Ordinal);
        Assert.DoesNotContain("TEMPLATE_ITEMS", source, StringComparison.Ordinal);
        Assert.DoesNotContain(">New File<", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AssetsIdIsRoutedManifestedAndPermanentlyAddressable()
    {
        var hostSource = File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));
        Assert.Contains("import AssetsBrowserTool from './AssetsBrowserTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("assets: AssetsBrowserTool", hostSource, StringComparison.Ordinal);
        Assert.Contains("get('id')", hostSource, StringComparison.Ordinal);

        var toolDirectory = Path.Combine(BuiltInDirectory, "assets");
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(toolDirectory, "tool.json"));
        Assert.Equal("assets", manifest.Id);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal(ApprovedCommandIds.OrderBy(id => id, StringComparer.Ordinal), manifest.Commands.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.Contains("ProjectFilesChanged", manifest.Events);
        Assert.Contains("CommandFailed", manifest.Events);
        Assert.Contains("files:read", manifest.Permissions);
        Assert.Contains("files:write", manifest.Permissions);
        Assert.Contains("scene:write", manifest.Permissions);
        Assert.Equal("center", manifest.Dock);
        Assert.False(manifest.DefaultVisible);
        Assert.Equal("Window/Assets", manifest.Menu);

        var readme = File.ReadAllText(Path.Combine(toolDirectory, "README.md"));
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("files.list", readme, StringComparison.Ordinal);
        Assert.Contains("files.preview", readme, StringComparison.Ordinal);
        Assert.Contains("ProjectFilesChanged", readme, StringComparison.Ordinal);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AssetsManifestAndBackendHostDeclareTheApprovedFileCommandSet()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(
            BuiltInDirectory, "assets", "tool.json"));
        Assert.Equal(
            ApprovedCommandIds.OrderBy(id => id, StringComparer.Ordinal),
            manifest.Commands.OrderBy(id => id, StringComparer.Ordinal).ToArray());

        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "Host", "EditorBackendHost.cs"));
        Assert.Contains("ProjectFileCommands", hostSource, StringComparison.Ordinal);

        var fileCommandsSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Files", "ProjectFileCommands.cs"));
        foreach (var id in ApprovedCommandIds.Where(id => id.StartsWith("files.", StringComparison.Ordinal)))
        {
            Assert.Contains($"\"{id}\"", fileCommandsSource, StringComparison.Ordinal);
        }

        var sceneCommandsSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Scenes", "SceneCommands.cs"));
        Assert.Contains("\"scene.activate\"", sceneCommandsSource, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInToolIdsAndManifestTestsIncludeAssets()
    {
        var idsSource = File.ReadAllText(Path.Combine(RepositoryRoot, "Editor.Backend", "Tools", "BuiltInToolIds.cs"));
        Assert.Contains("public const string Assets = \"assets\";", idsSource, StringComparison.Ordinal);
        Assert.Contains("Assets,", idsSource, StringComparison.Ordinal);

        var manifestTests = File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend.Tests", "BuiltInToolManifestTests.cs"));
        Assert.Contains("\"assets\"", manifestTests, StringComparison.Ordinal);
        Assert.Contains("[InlineData(\"assets\")]", manifestTests, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleRevealsThroughContextItemsOnly()
    {
        // A22: the toolbar reveal button was removed; reveal flows through the
        // context menu (Open folder location / Reveal in Explorer).
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.DoesNotContain("open-containing-folder", bundle, StringComparison.Ordinal);
        Assert.Contains("Open folder location", bundle, StringComparison.Ordinal);
        Assert.Contains("Reveal in Explorer", bundle, StringComparison.Ordinal);
        Assert.Contains("\"files.reveal\"", bundle, StringComparison.Ordinal);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string ReadSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "AssetsBrowserTool.jsx"));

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

    private static string BuiltInDirectory => Path.Combine(RepositoryRoot, "Engine.Frontend", "tools", "builtins");
}
