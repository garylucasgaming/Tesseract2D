using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

public sealed class PreferencesToolManifestTests
{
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

    [Fact]
    public void PreferencesIsABuiltInToolId()
    {
        Assert.Equal("preferences", BuiltInToolIds.Preferences);
        Assert.Contains(BuiltInToolIds.Preferences, BuiltInToolIds.All);
    }

    [Fact]
    public void PreferencesManifestUsesExistingSettingsCommands()
    {
        var path = Path.Combine(RepositoryRoot,
            "Engine.Frontend", "tools", "builtins", "preferences", "tool.json");
        var manifest = ToolManifestLoader.LoadFile(path);

        Assert.Equal("preferences", manifest.Id);
        Assert.Equal("Preferences", manifest.Title);
        Assert.Equal("react", manifest.Surface);
        Assert.False(manifest.DefaultVisible);
        Assert.Contains("settings:read", manifest.Permissions);
        Assert.Contains("settings:manage", manifest.Permissions);
        Assert.Contains("settings.load", manifest.Commands);
        Assert.Contains("settings.save", manifest.Commands);
        Assert.Contains("theme.preview.set", manifest.Commands);
        Assert.Contains("theme.preview.clear", manifest.Commands);
        Assert.Contains("theme.usercss.get", manifest.Commands);
        Assert.Contains("theme.usercss.set", manifest.Commands);
        Assert.Contains("theme.usercss.clear", manifest.Commands);
        Assert.Contains("theme.cssinfo.get", manifest.Commands);
        Assert.Contains("theme.preset.list", manifest.Commands);
        Assert.Contains("theme.preset.apply", manifest.Commands);
        Assert.Contains("theme.preset.import", manifest.Commands);
        Assert.Contains("eyedropper.capture", manifest.Commands);
        Assert.Contains("eyedropper.sampleAt", manifest.Commands);
        Assert.Contains("SettingsChanged", manifest.Events);
        Assert.Contains("ThemePreviewChanged", manifest.Events);
        Assert.True(manifest.MinWidth > 0);
        Assert.True(manifest.MinHeight > 0);
    }
}
