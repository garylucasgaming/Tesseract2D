using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

public class ResizeCssTests
{
    private static readonly Regex MinmaxZeroOneFr = new(@"minmax\(\s*0\s*,\s*1fr\s*\)");

    [Fact]
    public void GeneratedBundleWrapsConsoleLines()
    {
        var css = ReadGeneratedBundle();

        var consoleLine = RuleBody(css, @"\.console-line");
        Assert.True(consoleLine.Length > 0, "Generated bundle has no .console-line rule.");
        Assert.Contains("grid-template-columns:92px 14px", consoleLine);
        Assert.Matches(MinmaxZeroOneFr, consoleLine);

        var liveConsoleLine = RuleBody(css, @"\.live-console\s+\.console-line");
        Assert.True(liveConsoleLine.Length > 0, "Generated bundle has no .live-console .console-line rule.");
        Assert.Contains("grid-template-columns:86px 14px 110px", liveConsoleLine);
        Assert.Matches(MinmaxZeroOneFr, liveConsoleLine);

        var messageSpan = RuleBody(css, @"\.console-line\s*>\s*span");
        Assert.True(messageSpan.Length > 0, "Generated bundle has no .console-line > span rule.");
        Assert.Contains("min-width:0", messageSpan);
        Assert.Contains("overflow-wrap:anywhere", messageSpan);

        var consoleLines = RuleBody(css, @"\.console-lines");
        Assert.True(consoleLines.Length > 0, "Generated bundle has no .console-lines rule.");
        Assert.True(
            HasVerticalOnlyScrolling(consoleLines),
            ".console-lines does not scroll vertically only with horizontal overflow hidden.");

        var liveConsoleLines = RuleBody(css, @"\.live-console\s+\.console-lines");
        Assert.True(liveConsoleLines.Length > 0, "Generated bundle has no .live-console .console-lines rule.");
        Assert.True(
            HasVerticalOnlyScrolling(liveConsoleLines),
            ".live-console .console-lines does not scroll vertically only with horizontal overflow hidden.");
    }

    [Fact]
    public void GeneratedBundleBindsToolPanelsToWindowHeight()
    {
        var css = ReadGeneratedBundle();

        var panel = RuleBody(css, @"\.tool-content\s*>\s*\.panel");
        Assert.True(panel.Length > 0, "Generated bundle has no .tool-content > .panel rule.");
        Assert.Contains("height:100%", panel, StringComparison.Ordinal);
        Assert.Contains("min-height:0", panel, StringComparison.Ordinal);
        Assert.Contains("overflow:hidden", panel, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneratedBundlePadsToolScrollRegionsAtBottom()
    {
        var css = ReadGeneratedBundle();

        foreach (var selector in new[]
        {
            @"\.inspector-cards",
            @"\.database-tool\s+\.database-grid",
            @"\.tilemap-tool\s+\.tilesheet-preview",
            @"\.assets-browser-tool\s+\.asset-tree",
        })
        {
            var body = RuleBody(css, selector);
            Assert.True(body.Length > 0, $"Generated bundle has no rule for '{selector}'.");
            Assert.True(
                body.Contains("padding-bottom:", StringComparison.Ordinal) ||
                body.Contains("scroll-padding-bottom:", StringComparison.Ordinal),
                $"Rule '{selector}' has no bottom scroll inset.");
            Assert.True(
                body.Contains("overflow:auto", StringComparison.Ordinal) ||
                HasVerticalOnlyScrolling(body),
                $"Rule '{selector}' no longer scrolls vertically.");
        }
    }

    [Fact]
    public void GeneratedBundleHasCompactShellBreakpoint()
    {
        var css = ReadGeneratedBundle();

        var compact = MediaRules(css).Find(rule =>
            QueryHasBound(rule.Query, "width", "560px") &&
            QueryHasBound(rule.Query, "height", "420px"));
        var compactBody = compact.Body ?? string.Empty;
        Assert.True(compactBody.Length > 0, "Generated bundle has no compact-width/height media rule.");

        var appShell = RuleBody(compactBody, @"\.app-shell");
        Assert.True(appShell.Length > 0, "Compact media rule has no .app-shell rule.");
        Assert.Matches(
            new Regex(@"grid-template-rows\s*:\s*" + MinmaxZeroOneFr.ToString()),
            appShell);

        foreach (var selector in new[]
        {
            ".app-shell>.header-bar",
            ".app-shell>.filebar",
            ".app-shell>.shell-status",
            ".viewport-placeholder",
        })
        {
            Assert.True(
                HasHiddenRule(compactBody, selector),
                $"Compact media rule does not hide '{selector}'.");
        }
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string RuleBody(string css, string selectorPattern)
    {
        var match = Regex.Match(css, selectorPattern + @"\s*\{(?<body>[^{}]*)\}");
        return match.Success ? match.Groups["body"].Value : string.Empty;
    }

    private static List<(string Query, string Body)> MediaRules(string css)
        => Regex.Matches(css, @"@media(?<query>[^{]*)\{(?<body>[^{}]*(?:\{[^{}]*\}[^{}]*)*)\}")
            .Cast<Match>()
            .Select(match => (match.Groups["query"].Value, match.Groups["body"].Value))
            .ToList();

    private static bool QueryHasBound(string query, string axis, string value)
    {
        var normalized = RemoveWhitespace(query);
        return normalized.Contains($"max-{axis}:{value}", StringComparison.Ordinal) ||
               normalized.Contains($"({axis}<={value})", StringComparison.Ordinal);
    }

    private static bool HasVerticalOnlyScrolling(string declarations)
        => (declarations.Contains("overflow-x:hidden", StringComparison.Ordinal) &&
            declarations.Contains("overflow-y:auto", StringComparison.Ordinal)) ||
           Regex.IsMatch(declarations, @"(?:^|;)overflow\s*:\s*hidden\s+auto\s*(?:;|$)");

    private static bool HasHiddenRule(string css, string selector)
        => Regex.Matches(css, @"(?<selectors>[^{}]+)\{(?<body>[^{}]*)\}")
            .Cast<Match>()
            .Any(match =>
                RemoveWhitespace(match.Groups["selectors"].Value).Contains(selector, StringComparison.Ordinal) &&
                match.Groups["body"].Value.Contains("display:none", StringComparison.Ordinal));

    private static string RemoveWhitespace(string value)
        => Regex.Replace(value, @"\s+", string.Empty);
}
