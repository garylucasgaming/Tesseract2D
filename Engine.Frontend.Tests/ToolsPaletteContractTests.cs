using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contract for the ALL TOOLS palette popover: search, category grouping,
/// open-dot rows, keyboard handling, and the fact that every registered tool
/// (Preferences and Build included) is listed there.
/// </summary>
public class ToolsPaletteContractTests
{
    [Fact]
    public void PaletteSearchInputIsPresentAndAutoFocused()
    {
        var source = ReadPalette();

        Assert.Contains("className=\"tools-palette-search\"", source, StringComparison.Ordinal);
        Assert.Contains("inputRef.current?.focus();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PaletteKeyboardContract()
    {
        var source = ReadPalette();

        Assert.Contains("event.key === 'ArrowDown'", source, StringComparison.Ordinal);
        Assert.Contains("event.key === 'ArrowUp'", source, StringComparison.Ordinal);
        Assert.Contains("event.key === 'Enter'", source, StringComparison.Ordinal);
        Assert.Contains("event.key === 'Escape'", source, StringComparison.Ordinal);
        // Enter toggles the highlighted tool, not just opens it.
        Assert.Contains("function toggleTool(tool) {", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PaletteGroupsToolsByFixedCategoryOrder()
    {
        var source = ReadPalette();

        Assert.Contains(
            "const CATEGORY_ORDER = ['Content', 'Graph', 'Systems', 'Debugging', 'Utilities', 'General'];",
            source,
            StringComparison.Ordinal);
        Assert.Contains("categoryOf(tool)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PaletteRowsShowAnOpenDot()
    {
        var source = ReadPalette();

        Assert.Contains(
            "{tool.isOpen && <span className=\"tools-open-dot\" aria-hidden=\"true\" />}",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PaletteListsEveryRegisteredToolIncludingExcludedOnes()
    {
        var source = ReadPalette();
        var shell = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx"));

        // Preferences and Build stay off the pinned strip but remain in the
        // palette: the palette receives the full tools.list without filtering.
        Assert.DoesNotContain("TOOLS_STRIP_EXCLUDED", source, StringComparison.Ordinal);
        Assert.Contains("allTools={tools}", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellOccludesTheNativeViewportWhileThePaletteIsOpen()
    {
        var shell = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx"));

        // The viewport is a native owned window over the slot, so the palette
        // cannot overlay it with CSS; the shell must hide the HWND instead.
        Assert.Contains("sendMessage({ type: 'viewport-occlusion', occluded: paletteOpen });", shell, StringComparison.Ordinal);
        Assert.Contains("if (paletteOpen) sendMessage({ type: 'viewport-occlusion', occluded: false });", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void PaletteRowsSupportPinFromContextMenu()
    {
        var source = ReadPalette();

        Assert.Contains("onContextMenu={(event) => {", source, StringComparison.Ordinal);
        Assert.Contains("onPin(pinMenu.id);", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PaletteEmptyStateAndFooterHint()
    {
        var source = ReadPalette();

        Assert.Contains("{`No tools match \"${query}\"`}", source, StringComparison.Ordinal);
        Assert.Contains("Enter open · Esc close", source, StringComparison.Ordinal);
    }

    private static string ReadPalette()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolsPalette.jsx"));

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
