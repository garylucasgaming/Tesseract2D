using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the pinned tools strip: Preferences and Build open from the EDITOR
/// actions strip only, and the strip renders only pinned tools (saved pins or
/// manifest pinOrder defaults) plus the ALL TOOLS palette chip.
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
            "!TOOLS_STRIP_EXCLUDED.has(tool.id)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "import ToolsStrip from './ToolsStrip.jsx';",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void StripRendersOnlyPinnedTools()
    {
        var source = ReadToolsStrip();

        Assert.Contains(
            "pinnedTools.map((tool) => (",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("TOOLS_STRIP_EXCLUDED", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AllToolsChipCarriesTheOpenCountBadge()
    {
        var source = ReadToolsStrip();

        Assert.Contains("className=\"tools-open-badge\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-expanded={Boolean(paletteOpen)}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PinnedChipRightClickOffersUnpin()
    {
        var source = ReadToolsStrip();

        Assert.Contains("onContextMenu={(event) => {", source, StringComparison.Ordinal);
        Assert.Contains("onUnpin(menu.id);", source, StringComparison.Ordinal);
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

    private static string ReadToolsStrip()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolsStrip.jsx"));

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
