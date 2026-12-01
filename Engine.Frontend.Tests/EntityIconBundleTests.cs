using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React hierarchy artifact for editor-only entity icons.
/// Icons are authored SVG or validated image data URLs, never Unicode glyphs.
/// </summary>
public class EntityIconBundleTests
{
    [Fact]
    public void HierarchySourceUsesAuthoredEntityIcons()
    {
        var source = ReadHierarchySource();

        Assert.Contains("function entityIcon(", source, StringComparison.Ordinal);
        foreach (var shape in new[] { "circle", "square", "rhombus", "triangle" })
        {
            Assert.Contains(shape, source, StringComparison.Ordinal);
        }

        Assert.Contains("aria-label=\"Icon shape\"", source, StringComparison.Ordinal);
        Assert.Contains("type=\"color\"", source, StringComparison.Ordinal);
        Assert.Contains("entity.icon.get", source, StringComparison.Ordinal);
        Assert.Contains("entity.icon.set", source, StringComparison.Ordinal);
        Assert.DoesNotContain("◆", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HierarchySourceReadsSceneWideIconMapWithRequestToken()
    {
        var source = ReadHierarchySource();

        Assert.Contains("iconRequestRef", source, StringComparison.Ordinal);
        Assert.Contains("dto.icons", source, StringComparison.Ordinal);
        Assert.Contains("dto.images", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsEntityIconControls()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains(".hierarchy-icon-picker", bundle, StringComparison.Ordinal);
        Assert.Contains("Use default icon", bundle, StringComparison.Ordinal);
        Assert.Contains("Editor/Icons", bundle, StringComparison.Ordinal);
    }

    private static string ReadHierarchySource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "HierarchyTool.jsx"));

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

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
