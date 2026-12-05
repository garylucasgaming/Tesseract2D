using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the Alpha decision that Preferences and Build open from the EDITOR
/// actions strip only. They stay registered built-in tool windows, but the TOOLS
/// strip must not render a second chip for them.
/// </summary>
public class EditorShellToolsStripTests
{
    [Fact]
    public void ToolsStripSkipsPreferencesChip()
    {
        var source = ReadEditorShell();

        Assert.Contains(
            "const TOOLS_STRIP_EXCLUDED = new Set(['preferences', 'build']);",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "tools.filter((tool) => !TOOLS_STRIP_EXCLUDED.has(tool.id)).map((tool) => (",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void EditorActionsStripStillOpensPreferences()
    {
        var source = ReadEditorShell();

        Assert.Matches(
            @"data-testid=""preferences-open""[\s\S]*?onClick=\{\(\) => openTool\('preferences'\)\}",
            source);
    }

    [Fact]
    public void EditorActionsStripOpensBuildTool()
    {
        var source = ReadEditorShell();

        Assert.Matches(
            @"data-testid=""build-open""[\s\S]*?onClick=\{\(\) => openTool\('build'\)\}",
            source);
    }

    private static string ReadEditorShell()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx"));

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
