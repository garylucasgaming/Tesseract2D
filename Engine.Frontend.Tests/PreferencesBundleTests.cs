using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React artifact for per-user theme preferences. The bundle is
/// produced by npm; these tests never edit or generate it themselves.
/// </summary>
public class PreferencesBundleTests
{
    [Fact]
    public void ShellOpensPreferencesAsNativeTool()
    {
        var shell = ReadFrontendSource("components/EditorShell.jsx");

        Assert.Contains("openTool('preferences')", shell, StringComparison.Ordinal);
        Assert.DoesNotContain("PreferencesModal", shell, StringComparison.Ordinal);
        Assert.DoesNotContain("preferencesOpen", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolHostMapsPreferencesToReactBody()
    {
        var host = ReadFrontendSource("components/ToolHost.jsx");

        Assert.Contains("import PreferencesTool", host, StringComparison.Ordinal);
        Assert.Contains("preferences: PreferencesTool", host, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesIsAFullPageToolNotAModal()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");

        Assert.Contains("preferences-tool", tool, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-modal", tool, StringComparison.Ordinal);
        Assert.DoesNotContain("preferences-backdrop", tool, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesBundleContainsToolAndTokenGroups()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("preferences-tool", bundle, StringComparison.Ordinal);
        Assert.Contains("preferences-open", bundle, StringComparison.Ordinal);
        Assert.Contains("Primitives", bundle, StringComparison.Ordinal);
        Assert.Contains("Semantic aliases", bundle, StringComparison.Ordinal);
        Assert.Contains("Viewport", bundle, StringComparison.Ordinal);
        Assert.Contains("gridMinor", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesSavePatchesFullSettingsDto()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("themeColors", bundle, StringComparison.Ordinal);
        Assert.Contains("settings.load", bundle, StringComparison.Ordinal);
        Assert.Contains("settings.save", bundle, StringComparison.Ordinal);
        Assert.Contains("setProperty", bundle, StringComparison.Ordinal);
        Assert.Contains("removeProperty", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesBundleAppliesSettingsChangedOverrides()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("SettingsChanged", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellAppliesSavedThemeColorsOnStartupAndSettingsChanged()
    {
        var shell = ReadFrontendSource("components/EditorShell.jsx");

        Assert.Contains("applyThemeOverrides", shell, StringComparison.Ordinal);
        Assert.Contains("readThemeOverrides(settings?.themeColors)", shell, StringComparison.Ordinal);
        Assert.Contains("envelope.name === 'SettingsChanged'", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesBundleCarriesTabsUserCssAndPresets()
    {
        var bundle = ReadGeneratedBundle();

        // Tab bar plus the file-backed css and preset flows from Phase 3.
        Assert.Contains("preference-tabs", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.usercss.get", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.usercss.set", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.usercss.clear", bundle, StringComparison.Ordinal);
        Assert.Contains("t2d-user-css", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.cssinfo.get", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.preset.list", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.preset.apply", bundle, StringComparison.Ordinal);
        Assert.Contains("theme.preset.import", bundle, StringComparison.Ordinal);
        Assert.Contains("Inspect default CSS", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void PreferencesSaveReloadsFullSettingsBeforePatchingThemeColors()
    {
        var tool = ReadFrontendSource("components/PreferencesTool.jsx");
        var saveStart = tool.IndexOf("async function save()", StringComparison.Ordinal);
        Assert.True(saveStart >= 0);
        var save = tool[saveStart..];

        Assert.Contains("sendCommand('settings.load')", save, StringComparison.Ordinal);
        Assert.Contains("sendCommand('settings.save'", save, StringComparison.Ordinal);
        Assert.True(
            save.IndexOf("sendCommand('settings.load')", StringComparison.Ordinal) <
            save.IndexOf("sendCommand('settings.save'", StringComparison.Ordinal));
        Assert.Contains("freshSettings", save, StringComparison.Ordinal);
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

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));
}
