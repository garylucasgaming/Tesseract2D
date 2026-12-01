using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React console and the editor-only FPS readout. These tests
/// inspect the generated bundle and the source that produces it; the full R2
/// wrapping contract remains owned by ResizeCssTests.
/// </summary>
public sealed class ConsoleParityBundleTests
{
    private static readonly string[] ConsoleSelectors =
    {
        ".console-tool",
        ".console-tool .console-search",
        ".console-tool .console-levels",
        ".console-tool .console-level.active",
        ".console-tool .console-empty",
        ".console-lines",
        ".console-line",
        ".live-console .console-line",
    };

    private static readonly string[] ConsoleLabels =
    {
        "Search log",
        "Log level",
        "All",
        "Info",
        "Warning",
        "Error",
        "Print",
        "No matching log entries",
    };

    [Fact]
    public void ShippedBundleContainsScopedConsoleControls()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ConsoleSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessibleConsoleControls()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("aria-label", bundle, StringComparison.Ordinal);
        Assert.Contains("aria-pressed", bundle, StringComparison.Ordinal);
        foreach (var label in ConsoleLabels)
        {
            Assert.Contains(label, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ConsoleToolComposesCaseInsensitiveSearchWithLevelFilter()
    {
        var source = ReadComponentSource("ConsoleTool.jsx");

        Assert.Contains("const [query, setQuery] = useState('')", source, StringComparison.Ordinal);
        Assert.Contains("const [level, setLevel] = useState('All')", source, StringComparison.Ordinal);
        Assert.Contains("['All', 'Info', 'Warning', 'Error', 'Print']", source, StringComparison.Ordinal);
        Assert.Contains("entry.message", source, StringComparison.Ordinal);
        Assert.Contains("entry.source", source, StringComparison.Ordinal);
        Assert.Contains("entry.category", source, StringComparison.Ordinal);
        Assert.Contains("toLowerCase()", source, StringComparison.Ordinal);
        Assert.Contains(".includes(query)", source, StringComparison.Ordinal);
        Assert.Contains("level !== 'All'", source, StringComparison.Ordinal);
        Assert.Contains("matchesFilter(entry, query, level)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ConsoleToolKeepsReplayAndLiveEntriesInTheFiveHundredLineCap()
    {
        var source = ReadComponentSource("ConsoleTool.jsx");

        Assert.Contains("sendCommand('log.replay')", source, StringComparison.Ordinal);
        Assert.Contains("envelope.name !== 'LogEntryReceived'", source, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(source, @"\.slice\(-MAX_LINES\)").Count);
        Assert.Contains("MAX_LINES = 500", source, StringComparison.Ordinal);

        var commandIds = Regex.Matches(source, @"sendCommand\('([^']+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "log.replay" }, commandIds);
    }

    [Fact]
    public void ConsoleManifestIsReactSurfacedAndDeclaresOnlyTheLandedLogBridge()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(ManifestPath()));
        var root = manifest.RootElement;

        Assert.Equal("react", root.GetProperty("surface").GetString());
        Assert.Equal(
            new[] { "log.replay" },
            root.GetProperty("commands").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray());
        Assert.Equal(
            new[] { "LogEntryReceived", "CommandFailed" },
            root.GetProperty("events").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray());
        Assert.Equal(
            new[] { "console:read" },
            root.GetProperty("permissions").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray());
        Assert.False(root.TryGetProperty("views", out _), "React console must not declare inert declarative views.");

        var readme = File.ReadAllText(Path.Combine(ConsoleToolDirectory(), "README.md"));
        Assert.Contains("`react`", readme, StringComparison.Ordinal);
        Assert.Contains("filter", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("later Alpha task", readme, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(ConsoleToolDirectory(), "views.json")));
    }

    [Fact]
    public void ShippedBundleContainsEditorOnlyFpsReadout()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains(".fps-counter", bundle, StringComparison.Ordinal);
        Assert.Contains("\"aria-live\":\"polite\"", bundle, StringComparison.Ordinal);
        Assert.Contains("FPS", bundle, StringComparison.Ordinal);
        Assert.Contains("requestAnimationFrame", bundle, StringComparison.Ordinal);

        var counter = ReadComponentSource("FpsCounter.jsx");
        Assert.Contains("requestAnimationFrame(", counter, StringComparison.Ordinal);
        Assert.Contains("cancelAnimationFrame(", counter, StringComparison.Ordinal);
        Assert.Contains("Math.round(", counter, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"polite\"", counter, StringComparison.Ordinal);
    }

    [Fact]
    public void FpsCounterIsWiredOnlyIntoEditorShell()
    {
        var shell = ReadComponentSource("EditorShell.jsx");
        Assert.Contains("import FpsCounter from './FpsCounter.jsx'", shell, StringComparison.Ordinal);
        Assert.Contains("<FpsCounter />", shell, StringComparison.Ordinal);

        foreach (var file in new[] { "Launcher.jsx", "ToolHost.jsx" })
        {
            Assert.DoesNotContain("FpsCounter", ReadComponentSource(file), StringComparison.Ordinal);
        }

        var app = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "App.jsx"));
        Assert.DoesNotContain("FpsCounter", app, StringComparison.Ordinal);
    }

    [Fact]
    public void ConsoleWrappingDeclarationsSurviveInGeneratedBundle()
    {
        var css = ReadGeneratedBundle();

        var consoleLine = RuleBody(css, @"\.console-line");
        Assert.Contains("grid-template-columns:92px 14px", consoleLine);
        Assert.Matches(new Regex(@"minmax\(\s*0\s*,\s*1fr\s*\)"), consoleLine);

        var liveConsoleLine = RuleBody(css, @"\.live-console\s+\.console-line");
        Assert.Contains("grid-template-columns:86px 14px 110px", liveConsoleLine);
        Assert.Matches(new Regex(@"minmax\(\s*0\s*,\s*1fr\s*\)"), liveConsoleLine);

        var messageSpan = RuleBody(css, @"\.console-line\s*>\s*span");
        Assert.Contains("min-width:0", messageSpan);
        Assert.Contains("overflow-wrap:anywhere", messageSpan);

        foreach (var selector in new[] { @"\.console-lines", @"\.live-console\s+\.console-lines" })
        {
            var declarations = RuleBody(css, selector);
            Assert.True(
                (declarations.Contains("overflow-x:hidden", StringComparison.Ordinal) &&
                 declarations.Contains("overflow-y:auto", StringComparison.Ordinal)) ||
                Regex.IsMatch(declarations, @"(?:^|;)overflow\s*:\s*hidden\s+auto\s*(?:;|$)"),
                $"{selector} lost vertical-only scrolling.");
        }
    }

    [Fact]
    public void ShippedBundleStylesConsoleMessageTextBySeverity()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("console-message", bundle, StringComparison.Ordinal);
        foreach (var level in new[] { "info", "warning", "error", "print" })
        {
            var declarations = RuleBody(bundle, $@"\.console-message\.{level}");
            Assert.Contains("color:", declarations);
        }
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string ReadComponentSource(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

    private static string ManifestPath()
        => Path.Combine(ConsoleToolDirectory(), "tool.json");

    private static string ConsoleToolDirectory()
        => Path.Combine(RepositoryRoot, "Engine.Frontend", "tools", "builtins", "console");

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

    private static string RuleBody(string css, string selectorPattern)
    {
        var match = Regex.Match(css, selectorPattern + @"\s*\{(?<body>[^{}]*)\}");
        return match.Success ? match.Groups["body"].Value : string.Empty;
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
