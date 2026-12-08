using Xunit;

namespace Engine.Frontend.Tests;

public sealed class PreferencesPreviewContractTests
{
    [Fact]
    public void EditorShellAppliesThemePreviewChangedPayloads()
    {
        var shell = ReadFrontendSource("components/EditorShell.jsx");

        Assert.Contains("ThemePreviewChanged", shell, StringComparison.Ordinal);
        Assert.Contains("themePayloadObject", shell, StringComparison.Ordinal);
        Assert.Contains("readThemeOverrides", shell, StringComparison.Ordinal);
        Assert.Contains("applyThemeOverrides", shell, StringComparison.Ordinal);
        Assert.Contains("themeColors", shell, StringComparison.Ordinal);
        // The fx toggles ride along in the same payloads (colors + effects).
        Assert.Contains("applyThemeFx", shell, StringComparison.Ordinal);
        Assert.Contains("themeFx", shell, StringComparison.Ordinal);

        const string guard = "Object.prototype.hasOwnProperty.call(payload, 'themeColors')";
        const string apply = "applyThemeOverrides(readThemeOverrides(payload.themeColors))";
        var guardIndex = shell.IndexOf(guard, StringComparison.Ordinal);
        var applyIndex = shell.IndexOf(apply, StringComparison.Ordinal);
        Assert.True(guardIndex >= 0, "themeColors guard missing");
        Assert.True(applyIndex > guardIndex, "applyThemeOverrides must occur after themeColors guard");
    }

    [Fact]
    public void ThemeModuleTogglesGlowAndBloomTokensOnAndOff()
    {
        var theme = ReadFrontendSource("theme.js");

        Assert.Contains("applyThemeFx", theme, StringComparison.Ordinal);
        Assert.Contains("readThemeFx", theme, StringComparison.Ordinal);
        Assert.Contains("'glow'", theme, StringComparison.Ordinal);
        Assert.Contains("'bloom'", theme, StringComparison.Ordinal);
        Assert.Contains("'viewportAmbientGlow'", theme, StringComparison.Ordinal);
        // Off disables the generated box-shadow tokens; on removes the inline
        // override so generated/theme.css wins again.
        Assert.Contains("--t2d-glow-", theme, StringComparison.Ordinal);
        Assert.Contains("--t2d-bloom-", theme, StringComparison.Ordinal);
        Assert.Contains("'none'", theme, StringComparison.Ordinal);
        Assert.Contains("removeProperty", theme, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesToolShowsEffectTogglesPreviewedLive()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");

        // The Effects section sits at the top of the tool with three toggles.
        Assert.Contains("Effects", tool, StringComparison.Ordinal);
        Assert.Contains("viewportAmbientGlow", tool, StringComparison.Ordinal);
        Assert.Contains("type=\"checkbox\"", tool, StringComparison.Ordinal);
        Assert.Contains("applyThemeFx", tool, StringComparison.Ordinal);
        Assert.Contains("readThemeFx", tool, StringComparison.Ordinal);
        // Toggles preview like colors and persist only through settings.save.
        var preview = tool.IndexOf("theme.preview.set", StringComparison.Ordinal);
        var save = tool.IndexOf("'settings.save'", StringComparison.Ordinal);
        Assert.True(preview >= 0 && save > preview, "fx toggles must preview before save");
    }

    [Fact]
    public void PreferencesToolUsesPreviewCommandsAndClearsOnUnmount()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");

        Assert.Contains("theme.preview.set", tool, StringComparison.Ordinal);
        Assert.Contains("theme.preview.clear", tool, StringComparison.Ordinal);
        Assert.Contains("ColorPicker", tool, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"color\"", tool, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesToolOrganizesColorsEffectsCssPresetsIntoTabs()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");

        // A simple tab bar routes four panels: the colors UI, the effect
        // toggles, the css editor, and the preset list.
        Assert.Contains("preference-tabs", tool, StringComparison.Ordinal);
        Assert.Contains("role=\"tab\"", tool, StringComparison.Ordinal);
        foreach (var tab in new[] { "colors", "effects", "css", "presets" })
        {
            Assert.Contains($"'{tab}'", tool, StringComparison.Ordinal);
        }

        Assert.Contains("activeTab === 'colors'", tool, StringComparison.Ordinal);
        Assert.Contains("activeTab === 'effects'", tool, StringComparison.Ordinal);
        Assert.Contains("activeTab === 'css'", tool, StringComparison.Ordinal);
        Assert.Contains("activeTab === 'presets'", tool, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesToolUsesFileBackedUserCssCommands()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");

        Assert.Contains("theme.usercss.get", tool, StringComparison.Ordinal);
        Assert.Contains("theme.usercss.set", tool, StringComparison.Ordinal);
        Assert.Contains("theme.usercss.clear", tool, StringComparison.Ordinal);
        Assert.Contains("theme.cssinfo.get", tool, StringComparison.Ordinal);
        // The css textarea, file import, enable toggle, and inspector viewer.
        Assert.Contains("<textarea", tool, StringComparison.Ordinal);
        Assert.Contains("type=\"file\"", tool, StringComparison.Ordinal);
        Assert.Contains("Enable custom CSS", tool, StringComparison.Ordinal);
        Assert.Contains("Inspect default CSS", tool, StringComparison.Ordinal);
        // Token table resolves computed values in the live document.
        Assert.Contains("getComputedStyle", tool, StringComparison.Ordinal);
        Assert.Contains("Copy as CSS", tool, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesToolListsAndAppliesPresetsThroughCommands()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");

        Assert.Contains("theme.preset.list", tool, StringComparison.Ordinal);
        Assert.Contains("theme.preset.apply", tool, StringComparison.Ordinal);
        Assert.Contains("theme.preset.import", tool, StringComparison.Ordinal);
        // Apply only fills the draft; persisting stays with settings.save.
        var apply = tool.IndexOf("function applyPreset", StringComparison.Ordinal);
        Assert.True(apply >= 0, "preset apply missing");
        var applySlice = tool[apply..];
        Assert.DoesNotContain("settings.save", applySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesSaveStillPersistsThroughSettingsSave()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");
        var saveStart = tool.IndexOf("async function save()", StringComparison.Ordinal);
        Assert.True(saveStart >= 0, "save() function missing");
        var save = tool[saveStart..];

        Assert.Contains("settings.load", save, StringComparison.Ordinal);
        Assert.Contains("settings.save", save, StringComparison.Ordinal);
        Assert.DoesNotContain("theme.preview.set", save, StringComparison.Ordinal);
        Assert.DoesNotContain("theme.preview.clear", save, StringComparison.Ordinal);
        Assert.True(
            save.IndexOf("sendCommand('settings.load')", StringComparison.Ordinal) <
            save.IndexOf("sendCommand('settings.save'", StringComparison.Ordinal));
    }

    [Fact]
    public void ThemeModuleInjectsUserCssAsToggledStyleElement()
    {
        var theme = ReadFrontendSource("theme.js");

        Assert.Contains("applyUserCss", theme, StringComparison.Ordinal);
        Assert.Contains("t2d-user-css", theme, StringComparison.Ordinal);
        Assert.Contains("loadUserCss", theme, StringComparison.Ordinal);
        Assert.Contains("theme.usercss.get", theme, StringComparison.Ordinal);
        // The injection goes through textContent only: broken css syntax is
        // dropped rule-by-rule by the browser, never parsed or thrown here.
        Assert.Contains("textContent", theme, StringComparison.Ordinal);
        var apply = theme.IndexOf("export function applyUserCss", StringComparison.Ordinal);
        Assert.True(apply >= 0, "applyUserCss missing");
        var applySlice = theme[apply..];
        Assert.DoesNotContain("insertRule", applySlice, StringComparison.Ordinal);
        Assert.DoesNotContain("CSSStyleSheet", applySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void EditorShellLoadsAndReappliesUserCssOnSettingsChanged()
    {
        var shell = ReadFrontendSource("components/EditorShell.jsx");

        Assert.Contains("loadUserCss", shell, StringComparison.Ordinal);
        Assert.Contains("applyUserCss", shell, StringComparison.Ordinal);
        Assert.Contains("readUserCssPayload", shell, StringComparison.Ordinal);
        // Shell-level re-application rides the SettingsChanged envelope.
        var changed = shell.IndexOf("'SettingsChanged'", StringComparison.Ordinal);
        var apply = shell.IndexOf("applyUserCss(userCss.css, userCss.enabled)", StringComparison.Ordinal);
        Assert.True(changed >= 0, "SettingsChanged handling missing");
        Assert.True(apply > changed, "user css re-application must happen in the SettingsChanged branch");
    }

    [Fact]
    public void ToolWindowsInjectUserCssInTheirOwnDocument()
    {
        var host = ReadFrontendSource("components/ToolHost.jsx");

        // Tool windows are separate documents; they inject the same persisted
        // css and re-apply it from the same SettingsChanged payload.
        Assert.Contains("loadUserCss", host, StringComparison.Ordinal);
        Assert.Contains("applyUserCss", host, StringComparison.Ordinal);
        Assert.Contains("readUserCssPayload", host, StringComparison.Ordinal);
        Assert.Contains("'SettingsChanged'", host, StringComparison.Ordinal);
    }

    private static string ReadFrontendSource(string relativePath)
        => File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", relativePath));

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
                root = root.Parent;

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
