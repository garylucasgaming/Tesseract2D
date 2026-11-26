using Engine.Frontend.Theme;
using Xunit;

namespace Engine.Frontend.Tests;

public class ThemeTests
{
    [Fact]
    public void EditorThemeExposesSuppliedPalette()
    {
        Assert.Equal("#080416", EditorTheme.VoidHex);
        Assert.Equal("#1B0A38", EditorTheme.AmbientHex);
        Assert.Equal("#0C0922", EditorTheme.Panel0Hex);
        Assert.Equal("#140C2E", EditorTheme.Panel1Hex);
        Assert.Equal("#24E6FF", EditorTheme.CyanHex);
        Assert.Equal("#D938FF", EditorTheme.VioletHex);
        Assert.Equal("#FF2E9E", EditorTheme.PinkHex);
        Assert.Equal("#F4F6FF", EditorTheme.TextHex);
        Assert.Equal("#9BA3C7", EditorTheme.MutedHex);

        Assert.Equal(8, EditorTheme.Canvas.R);
        Assert.Equal(4, EditorTheme.Canvas.G);
        Assert.Equal(22, EditorTheme.Canvas.B);
        Assert.Equal(36, EditorTheme.BorderActive.R);
        Assert.Equal(230, EditorTheme.BorderActive.G);
        Assert.Equal(255, EditorTheme.BorderActive.B);
    }

    [Fact]
    public void GeneratedCssAndCSharpShareTheSuppliedPalette()
    {
        var root = AppContext.BaseDirectory;
        var source = File.ReadAllText(Path.Combine(root, "theme", "theme.json"));
        var css = File.ReadAllText(Path.Combine(root, "theme", "theme.css"));
        var csharp = File.ReadAllText(Path.Combine(root, "theme", "EditorTheme.cs"));

        foreach (var hex in new[]
        {
            "#080416", "#1B0A38", "#0C0922", "#140C2E", "#24E6FF",
            "#D938FF", "#FF2E9E", "#F4F6FF", "#9BA3C7", "#9D4EDD",
            "#F72585", "#FF4D4D", "#FF2A55"
        })
        {
            Assert.Contains(hex, source, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(hex.ToLowerInvariant(), css, StringComparison.Ordinal);
            Assert.Contains(hex, csharp, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("--t2d-panel-radius: 12px", css, StringComparison.Ordinal);
        Assert.Contains("--t2d-panel-stroke: 1.5px", css, StringComparison.Ordinal);
        Assert.Contains("PanelRadius = 12", csharp, StringComparison.Ordinal);
        Assert.Contains("PanelStroke = 1.5f", csharp, StringComparison.Ordinal);
    }
}
