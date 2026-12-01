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

        const string guard = "Object.prototype.hasOwnProperty.call(payload, 'themeColors')";
        const string apply = "applyThemeOverrides(readThemeOverrides(payload.themeColors))";
        var guardIndex = shell.IndexOf(guard, StringComparison.Ordinal);
        var applyIndex = shell.IndexOf(apply, StringComparison.Ordinal);
        Assert.True(guardIndex >= 0, "themeColors guard missing");
        Assert.True(applyIndex > guardIndex, "applyThemeOverrides must occur after themeColors guard");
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
