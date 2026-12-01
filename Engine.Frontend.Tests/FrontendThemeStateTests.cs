using Editor.Backend.Settings;
using Engine.Frontend.Theme;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Frontend.Tests;

public class FrontendThemeStateTests
{
    [Fact]
    public void DefaultsMatchGeneratedEditorTheme()
    {
        var state = new FrontendThemeState();

        Assert.Equal(EditorTheme.Canvas, state.GetColor("canvas"));
        Assert.Equal(24, state.GetColor("gridMinor").A);
        Assert.Equal(24, state.GetColor("gridMajor").A);
        Assert.Equal(EditorTheme.Cyan.R, state.GetColor("gridMinor").R);
        Assert.Equal(EditorTheme.Cyan.G, state.GetColor("gridMinor").G);
        Assert.Equal(EditorTheme.Cyan.B, state.GetColor("gridMinor").B);
        Assert.Equal(72, state.GetColor("axisX").A);
        Assert.Equal(EditorTheme.Violet.R, state.GetColor("axisX").R);
        Assert.Equal(EditorTheme.Violet.G, state.GetColor("axisX").G);
        Assert.Equal(EditorTheme.Violet.B, state.GetColor("axisX").B);
        Assert.Equal(56, state.GetColor("axisY").A);
        Assert.Equal(EditorTheme.Pink.R, state.GetColor("axisY").R);
        Assert.Equal(EditorTheme.Pink.G, state.GetColor("axisY").G);
        Assert.Equal(EditorTheme.Pink.B, state.GetColor("axisY").B);
    }

    [Fact]
    public void OverrideReplacesGeneratedColorAndCssValue()
    {
        var state = new FrontendThemeState(new UserSettingsDto
        {
            ThemeColors = { ["cyan"] = "#123456" },
        });

        Assert.Equal(new Color(0x12, 0x34, 0x56), state.GetColor("cyan"));
        Assert.Equal("#123456", state.GetCssValue("cyan"));
    }

    [Fact]
    public void EightDigitOverrideParsesAlpha()
    {
        var state = new FrontendThemeState(new UserSettingsDto
        {
            ThemeColors = { ["gridMinor"] = "#24e6ff18" },
        });

        Assert.Equal(24, state.GetColor("gridMinor").A);
        Assert.Equal("#24E6FF18", state.GetCssValue("gridMinor"));
    }

    [Fact]
    public void UnknownTokensAreIgnored()
    {
        var state = new FrontendThemeState(new UserSettingsDto
        {
            ThemeColors =
            {
                ["bogus"] = "#123456",
                ["cyan"] = "#GGGGGG",
            },
        });

        Assert.Equal(EditorTheme.Cyan, state.GetColor("cyan"));
        Assert.Equal(EditorTheme.CyanHex, state.GetCssValue("cyan"));
        Assert.Throws<KeyNotFoundException>(() =>
        {
            state.GetColor("bogus");
        });
    }

    [Fact]
    public void InvalidOverrideValuesFallBackToGeneratedDefaults()
    {
        var state = new FrontendThemeState(new UserSettingsDto
        {
            ThemeColors =
            {
                ["canvas"] = "080416",
                ["gridMajor"] = "#24E6F",
                ["axisX"] = "#GGGGGG",
            },
        });

        Assert.Equal(EditorTheme.Canvas, state.GetColor("canvas"));
        Assert.Equal(EditorTheme.VoidHex, state.GetCssValue("canvas"));
        Assert.Equal(24, state.GetColor("gridMajor").A);
        Assert.Equal("#24E6FF18", state.GetCssValue("gridMajor"));
        Assert.Equal(72, state.GetColor("axisX").A);
        Assert.Equal("#D938FF48", state.GetCssValue("axisX"));
    }

    [Fact]
    public void ApplyReplacesTheWholeSnapshot()
    {
        var state = new FrontendThemeState();
        var original = state.Current;

        state.Apply(new UserSettingsDto
        {
            ThemeColors = { ["cyan"] = "#123456" },
        });
        var overridden = state.Current;

        Assert.NotSame(original, overridden);
        Assert.Equal("#123456", state.GetCssValue("cyan"));

        state.Apply(null);

        Assert.NotSame(overridden, state.Current);
        Assert.Equal(EditorTheme.Cyan, state.GetColor("cyan"));
        Assert.Equal(EditorTheme.CyanHex, state.GetCssValue("cyan"));
    }
}
