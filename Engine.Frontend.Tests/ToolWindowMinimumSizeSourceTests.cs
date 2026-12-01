using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contract for the native minimum-size handoff. The Photino window cannot be
/// constructed in a headless test, so this guards the exact DTO fields and factory
/// assignment that the tool-window floor depends on.
/// </summary>
public class ToolWindowMinimumSizeSourceTests
{
    [Fact]
    public void ToolWindowDtoCarriesManifestMinimumSize()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Editor.Backend",
            "Tools",
            "ToolWindowDto.cs"));

        Assert.Contains("public int MinWidth { get; init; }", source, StringComparison.Ordinal);
        Assert.Contains("public int MinHeight { get; init; }", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PhotinoFactoryAppliesToolWindowMinimumSize()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "Shell",
            "PhotinoToolWindowFactory.cs"));

        Assert.Contains("window.MinWidth > 0 && window.MinHeight > 0", source, StringComparison.Ordinal);
        Assert.Contains(
            "nativeWindow.MinSize = new Point(window.MinWidth, window.MinHeight)",
            source,
            StringComparison.Ordinal);
    }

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
