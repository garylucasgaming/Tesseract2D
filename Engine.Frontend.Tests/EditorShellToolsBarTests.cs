using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the persistent viewport tools bar: the React source contract and the
/// generated bundle that the Photino shell actually ships.
/// </summary>
public class EditorShellToolsBarTests
{
    private static readonly string[] ValidModes = { "Translate", "Scale", "Size", "TilePaint" };

    private static readonly string[] ExpectedPressedExpressions =
    {
        "aria-pressed={viewportMode === 'Translate'}",
        "aria-pressed={viewportMode === 'Scale'}",
        "aria-pressed={viewportMode === 'Size'}",
        "aria-pressed={viewportMode === 'TilePaint'}",
    };

    private static readonly string[] ShippedBundleTokens =
    {
        "Viewport tools",
        "Translate",
        "Scale",
        "Tile Paint",
        "ViewportModeChanged",
    };

    [Fact]
    public void ShellSourceMirrorsOnlyValidViewportModeEvents()
    {
        var source = ReadShellSource();

        Assert.Contains("const [viewportMode, setViewportMode] = useState('Translate')", source, StringComparison.Ordinal);
        Assert.Contains("envelope.name === 'ViewportModeChanged'", source, StringComparison.Ordinal);
        Assert.Contains("const mode = envelope.payload?.mode;", source, StringComparison.Ordinal);
        Assert.Contains("VIEWPORT_MODES.some((candidate) => candidate.mode === mode)", source, StringComparison.Ordinal);
        Assert.Contains("setViewportMode(mode);", source, StringComparison.Ordinal);
        foreach (var mode in ValidModes)
        {
            Assert.Contains($"mode: '{mode}'", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShellSourceSendsTheAuthoritativeViewportModeCommand()
    {
        var source = ReadShellSource();

        Assert.Contains("sendCommand('viewport.mode.set', { mode })", source, StringComparison.Ordinal);
        Assert.Contains("onSelect={selectViewportMode}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellSourceRendersFourAccessibleViewportModeButtons()
    {
        var source = ReadShellSource();

        Assert.Matches(@"<div className=""filebar panel-edge"">\s*<div className=""filebar-row", source);
        Assert.Contains("role=\"toolbar\" aria-label=\"Viewport tools\"", source, StringComparison.Ordinal);
        Assert.Contains("const tilemapOpen = tools.some((tool) => tool.id === 'tilemap' && tool.isOpen);", source, StringComparison.Ordinal);
        Assert.Contains("disabled={simulationMode === 'Playing' || (mode === 'TilePaint' && !tilemapOpen)}", source, StringComparison.Ordinal);
        foreach (var pressed in ExpectedPressedExpressions)
        {
            Assert.Contains(pressed, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShellCssReservesTwoFilebarRowsWithoutTouchingTheViewportSlot()
    {
        var css = ReadShellCss();

        Assert.Contains("grid-template-rows: var(--t2d-header-height) 77px minmax(0, 1fr) 28px;", css, StringComparison.Ordinal);
        Assert.Contains(".filebar-row {", css, StringComparison.Ordinal);
        Assert.Contains(".viewport-mode-button.active {", css, StringComparison.Ordinal);
        Assert.Contains(".viewport-slot {", css, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellSourceDerivesSimulationAvailabilityFromCurrentMode()
    {
        var source = ReadShellSource();

        Assert.Contains(
            "const { canPlay, canPause, canStop } = simulationAvailability(simulationMode);",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FrontendBuildRunsTheAutomatedRenderSmoke()
    {
        var packageJson = File.ReadAllText(
            Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "package.json"));
        var buildScript = Regex.Match(packageJson, "\"build\":\\s*\"([^\"]+)\"");

        Assert.True(buildScript.Success, "package.json must define a build script.");
        Assert.Contains("node tools/render-smoke.mjs", buildScript.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains("\"test:render\": \"node tools/render-smoke.mjs\"", packageJson, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsViewportToolsBarTokens()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var token in ShippedBundleTokens)
        {
            Assert.Contains(token, bundle, StringComparison.Ordinal);
        }
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string ReadShellSource()
        => File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx"));

    private static string ReadShellCss()
        => File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));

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
