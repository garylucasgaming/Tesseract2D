using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the pinned tools strip: Preferences, Build and AI Setup open from the
/// ALL TOOLS palette / pinned strip (not from dedicated EDITOR actions buttons),
/// and the strip renders only pinned tools (saved pins or manifest pinOrder
/// defaults) plus the ALL TOOLS palette chip.
/// </summary>
public class EditorShellToolsStripTests
{
    [Fact]
    public void AllToolsArePinnable()
    {
        var source = ReadEditorShell();

        Assert.DoesNotContain("TOOLS_STRIP_EXCLUDED", source, StringComparison.Ordinal);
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
    public void EditorActionsStripHasNoDedicatedToolButtons()
    {
        var source = ReadEditorShell();

        Assert.DoesNotContain("preferences-open", source, StringComparison.Ordinal);
        Assert.DoesNotContain("build-open", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ai-setup-open", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolHostStillMapsTheToolWindowBodies()
    {
        var host = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));

        Assert.Contains("preferences: PreferencesTool", host, StringComparison.Ordinal);
        Assert.Contains("build: BuildTool", host, StringComparison.Ordinal);
        Assert.Contains("'ai-setup': AiSetupTool", host, StringComparison.Ordinal);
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
