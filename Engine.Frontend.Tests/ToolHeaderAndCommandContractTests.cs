using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contracts for the React tool-window QoL pass. These guard the eight
/// real ToolHost bodies against a second decorative header, the preserved
/// controls that used to live in those headers, and the three command/class
/// behaviours that must ship with the deduplicated UI.
/// </summary>
public sealed class ToolHeaderAndCommandContractTests
{
    private static readonly (string Id, string Component, string File)[] RealToolBodies =
    {
        ("assets", "AssetsBrowserTool", "AssetsBrowserTool.jsx"),
        ("ai-setup", "AiSetupTool", "AiSetupTool.jsx"),
        ("build", "BuildTool", "BuildTool.jsx"),
        ("chiptune", "ChiptuneTool", "ChiptuneTool.jsx"),
        ("console", "ConsoleTool", "ConsoleTool.jsx"),
        ("curve-editor", "CurveEditorTool", "CurveEditorTool.jsx"),
        ("scene-graph", "SceneGraphTool", "SceneGraphTool.jsx"),
        ("timeline-editor", "TimelineEditorTool", "TimelineEditorTool.jsx"),
        ("noise-editor", "NoiseEditorTool", "NoiseEditorTool.jsx"),
        ("dialogue-editor", "DialogueEditorTool", "DialogueEditorTool.jsx"),
        ("animation-tree", "AnimationTreeTool", "AnimationTreeTool.jsx"),
        ("database", "DatabaseTool", "DatabaseTool.jsx"),
        ("hierarchy", "HierarchyTool", "HierarchyTool.jsx"),
        ("input-actions", "InputActionsTool", "InputActionsTool.jsx"),
        ("inspector", "InspectorTool", "InspectorTool.jsx"),
        ("managers-systems", "ManagersSystemsTool", "ManagersSystemsTool.jsx"),
        ("mixer", "MixerTool", "MixerTool.jsx"),
        ("preferences", "PreferencesTool", "PreferencesTool.jsx"),
        ("project-settings", "ProjectSettingsTool", "ProjectSettingsTool.jsx"),
        ("profiler", "ProfilerTool", "ProfilerTool.jsx"),
        ("test-runner", "TestRunnerTool", "TestRunnerTool.jsx"),
        ("scripts", "ScriptsTool", "ScriptsTool.jsx"),
        ("juicefx", "ShaderFxTool", "ShaderFxTool.jsx"),
        ("sprite-editor", "SpriteEditorTool", "SpriteEditorTool.jsx"),
        ("pixel-art", "PixelArtTool", "PixelArtTool.jsx"),
        ("particles", "ParticleTool", "ParticleTool.jsx"),
        ("tilemap", "TilemapTool", "TilemapTool.jsx"),
        ("tool-wizard", "CreateToolWizard", "CreateToolWizard.jsx"),
        // Networking tools (beta 3): in-editor host/connect sandbox and the
        // multiplayer settings panel.
        ("multiplayer-test", "MultiplayerTestTool", "MultiplayerTestTool.jsx"),
        ("multiplayer-settings", "MultiplayerSettingsTool", "MultiplayerSettingsTool.jsx"),
    };

    [Fact]
    public void AllRealToolBodiesDropTheSecondaryInlinePanelHeader()
    {
        var host = ReadComponent("ToolHost.jsx");
        var map = SliceBetween(host, "const REAL_TOOL_BODIES = {", "};");

        Assert.Equal(
            RealToolBodies.Length,
            Regex.Matches(map, @"^\s*(?:'[^']+'|[A-Za-z-]+):", RegexOptions.Multiline).Count);

        foreach (var (_, component, file) in RealToolBodies)
        {
            Assert.Contains($": {component}", map, StringComparison.Ordinal);
            Assert.Contains($"import {component} from './{file}'", host, StringComparison.Ordinal);

            var source = ReadComponent(file);
            Assert.DoesNotContain("panel-header inline", source, StringComparison.Ordinal);
            Assert.DoesNotContain("panel-kicker", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ToolHostKeepsTheSinglePrimaryToolWindowHeader()
    {
        var host = SliceBetween(
            ReadComponent("ToolHost.jsx"),
            "<header className=\"tool-header panel-edge\" onPointerDown={raiseWindow}>",
            "</header>");

        Assert.Contains("<span className=\"micro-label cyan\">TOOL WINDOW</span>", host, StringComparison.Ordinal);
        Assert.Contains("<h2>{manifest?.title || toolId || 'Unknown tool'}</h2>", host, StringComparison.Ordinal);
    }

    [Fact]
    public void ControlsFromRemovedHeadersStayInTheToolBodies()
    {
        var database = ReadComponent("DatabaseTool.jsx");
        Assert.Contains("aria-label=\"Select database\"", database, StringComparison.Ordinal);
        Assert.Contains("database-current", database, StringComparison.Ordinal);
        Assert.Contains("detail?.name || selectedName || 'NO DATABASE'", database, StringComparison.Ordinal);

        var console = ReadComponent("ConsoleTool.jsx");
        Assert.Contains("console-count", console, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"polite\"", console, StringComparison.Ordinal);
        Assert.Contains("{visibleLines.length} / {lines.length} · MAX {MAX_LINES}", console, StringComparison.Ordinal);

        AssertStatusKept("AssetsBrowserTool.jsx", "busy ? 'LOADING' : 'LIVE'");
        AssertStatusKept("HierarchyTool.jsx", "refreshing ? 'REFRESHING' : 'LIVE'");
        AssertStatusKept("InspectorTool.jsx", "saving ? 'SAVING' : busy ? 'LOADING' : 'LIVE'");
        AssertStatusKept("TilemapTool.jsx", "busy ? 'LOADING' : picker ? 'LIVE' : 'EMPTY'");
    }

    [Fact]
    public void ConsoleMessageSpanUsesNormalizedSeverityClass()
    {
        var source = ReadComponent("ConsoleTool.jsx");
        var normalizeLevel = SliceBetween(source, "function normalizeLevel", "function matchesFilter");
        Assert.Contains("if (value === 'warn' || value === 'warning') return 'Warning';", normalizeLevel, StringComparison.Ordinal);

        var messageIndex = source.IndexOf("{entry.message || ''}", StringComparison.Ordinal);
        Assert.True(messageIndex >= 0, "Missing console message text span.");
        var spanStart = source.LastIndexOf("<span", messageIndex, StringComparison.Ordinal);
        var spanEnd = source.IndexOf("</span>", messageIndex, StringComparison.Ordinal);
        Assert.True(spanStart >= 0 && spanEnd > spanStart, "Unclosed console message text span.");
        var messageSpan = source.Substring(spanStart, spanEnd + "</span>".Length - spanStart);

        Assert.Contains("className={`console-message ${normalizeLevel(entry.severity).toLowerCase()}`}", messageSpan, StringComparison.Ordinal);
        Assert.Contains("{entry.message || ''}", messageSpan, StringComparison.Ordinal);
    }

    [Fact]
    public void ConsoleMessageSeverityRulesKeepTimestampMutedAndSourceDistinct()
    {
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));

        foreach (var level in new[] { "info", "warning", "error", "print" })
        {
            Assert.Matches($@"\.console-message\.{level}\s*\{{[^}}]*color\s*:", css);
        }

        Assert.Matches(@"\.console-time\s*\{[^}]*color:\s*var\(--t2d-text-muted\)", css);
        Assert.Matches(@"\.console-source\s*\{[^}]*color:\s*var\(--t2d-violet\)", css);
    }

    [Fact]
    public void OpenContainingFolderButtonIsRemovedInFavorOfContextItems()
    {
        // A22 approved scope: the toolbar reveal button was removed; the context
        // menu owns reveal ("Open folder location" for the containing folder and
        // "Reveal in Explorer" for the entry itself).
        var source = ReadComponent("AssetsBrowserTool.jsx");

        Assert.DoesNotContain("open-containing-folder", source, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"Open containing folder\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Open folder location\"", source, StringComparison.Ordinal);
        Assert.Contains("'files.reveal'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void EnablingPaintSetsTilePaintViewportModeBeforeMapPaintMode()
    {
        var modeBody = SliceBetween(
            ReadComponent("TilemapTool.jsx"),
            "const togglePaintMode =",
            "const maps =");

        var viewportIndex = modeBody.IndexOf("viewport.mode.set", StringComparison.Ordinal);
        var mapIndex = modeBody.IndexOf("map.paint.mode.set", StringComparison.Ordinal);
        Assert.True(viewportIndex >= 0, "Missing viewport.mode.set in paint toggle.");
        Assert.True(mapIndex > viewportIndex, "Viewport mode must be set before enabling map paint mode.");
        Assert.Contains("await sendCommand('viewport.mode.set', { mode: 'TilePaint' })", modeBody, StringComparison.Ordinal);
        Assert.Contains("await sendCommand('map.paint.mode.set', { enabled: !paintMode })", modeBody, StringComparison.Ordinal);
        Assert.Contains("readPicker(dto);", modeBody, StringComparison.Ordinal);
        Assert.Contains("'Failed to change paint mode.'", modeBody, StringComparison.Ordinal);
    }

    [Fact]
    public void DisablingPaintNeverChangesViewportMode()
    {
        var modeBody = SliceBetween(
            ReadComponent("TilemapTool.jsx"),
            "const togglePaintMode =",
            "const maps =");

        var enableBranch = SliceBracedBlock(modeBody, "if (!paintMode)");
        Assert.Contains("await sendCommand('viewport.mode.set', { mode: 'TilePaint' })", enableBranch, StringComparison.Ordinal);
        Assert.DoesNotContain("map.paint.mode.set", enableBranch, StringComparison.Ordinal);
        Assert.True(
            Regex.Matches(modeBody, @"viewport\.mode\.set").Count == 1,
            "Viewport mode must only be set on the enabling branch.");
        Assert.Contains("sendCommand('map.paint.mode.set', { enabled: !paintMode })", modeBody, StringComparison.Ordinal);
    }

    private static void AssertStatusKept(string file, string status)
    {
        Assert.Contains(status, ReadComponent(file), StringComparison.Ordinal);
        Assert.Contains("console-filter", ReadComponent(file), StringComparison.Ordinal);
    }

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

    private static string SliceBetween(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Missing '{start}'.");
        var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to > from, $"Missing '{end}'.");
        return source.Substring(from, to - from);
    }

    private static string SliceBracedBlock(string source, string marker)
    {
        var markerIndex = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0, $"Missing '{marker}'.");
        var open = source.IndexOf('{', markerIndex + marker.Length);
        Assert.True(open >= 0, $"Missing '{{' after '{marker}'.");

        var depth = 0;
        for (var index = open; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            else if (source[index] == '}' && --depth == 0)
            {
                return source.Substring(open + 1, index - open - 1);
            }
        }

        Assert.Fail($"Unclosed '{{' after '{marker}'.");
        return string.Empty;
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
