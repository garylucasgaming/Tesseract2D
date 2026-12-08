using System.Reflection;
using System.Text.Json;
using Editor.Backend.Events;
using Engine.Frontend.Theme;
using Xunit;

namespace Engine.Frontend.Tests;

public class ThemePreviewWiringTests
{
    [Fact]
    public void ThemePreviewChangedEventConstantUsesTheExactContractValue()
    {
        var constant = typeof(EditorEventTypes).GetField(
            "ThemePreviewChanged",
            BindingFlags.Public | BindingFlags.Static);

        Assert.NotNull(constant);
        Assert.Equal("ThemePreviewChanged", constant!.GetRawConstantValue());
    }

    [Fact]
    public void ProgramAppliesPreviewPayloadWithoutReloadingPersistedSettings()
    {
        var source = RepoSource("Engine.Frontend", "Program.cs");

        Assert.Contains("EditorEventTypes.SettingsChanged", source, StringComparison.Ordinal);
        Assert.Contains("host.Settings.LoadAsync()", source, StringComparison.Ordinal);
        Assert.Contains("EditorEventTypes.ThemePreviewChanged", source, StringComparison.Ordinal);
        Assert.Contains("themeState.ApplyPreview(editorEvent.Payload)", source, StringComparison.Ordinal);

        var previewIndex = source.IndexOf("EditorEventTypes.ThemePreviewChanged", StringComparison.Ordinal);
        Assert.True(previewIndex >= 0);
        Assert.DoesNotContain("host.Settings.LoadAsync()", source[previewIndex..], StringComparison.Ordinal);
    }

    [Fact]
    public void FrontendThemeStateAppliesPreviewPayloadToTheNativePalette()
    {
        var state = new FrontendThemeState();

        ApplyPreview(state, """{"themeColors":{"cyan":"#123456"}}""");

        Assert.Equal(0x12, state.GetColor("cyan").R);
        Assert.Equal(0x34, state.GetColor("cyan").G);
        Assert.Equal(0x56, state.GetColor("cyan").B);
        Assert.Equal("#123456", state.GetCssValue("cyan"));
    }

    [Fact]
    public void FrontendThemeStateKeepsTheDraftWhenPayloadHasNoThemeColors()
    {
        var state = new FrontendThemeState();
        ApplyPreview(state, """{"themeColors":{"cyan":"#123456"}}""");

        ApplyPreview(state, """{"schemaVersion":3}""");

        Assert.Equal("#123456", state.GetCssValue("cyan"));
    }

    [Fact]
    public void FrontendThemeStateNormalizesMissingFxKeysToEnabled()
    {
        var state = new FrontendThemeState();

        ApplyPreview(state, """{"themeColors":{"cyan":"#123456"},"themeFx":{"glow":false}}""");

        Assert.False(state.Current.Fx["glow"]);
        Assert.True(state.Current.Fx["bloom"]);
        Assert.True(state.Current.Fx["viewportAmbientGlow"]);
        Assert.DoesNotContain("notAFxKey", state.Current.Fx.Keys);
    }

    [Fact]
    public void FrontendGameSkipsAmbientGlowWhenViewportToggleIsOff()
    {
        var source = RepoSource("Engine.Frontend", "Viewport", "FrontendGame.cs");

        Assert.Contains("DrawAmbientGlow", source, StringComparison.Ordinal);
        Assert.Contains("viewportAmbientGlow", source, StringComparison.Ordinal);

        var drawIndex = source.IndexOf("private void DrawAmbientGlow", StringComparison.Ordinal);
        var gateIndex = source.IndexOf("viewportAmbientGlow", drawIndex, StringComparison.Ordinal);
        Assert.True(gateIndex > drawIndex, "DrawAmbientGlow must consult the viewportAmbientGlow toggle");
    }

    [Fact]
    public void PreviewApplicationHasNoPersistenceSideEffectContract()
    {
        var source = RepoSource("Engine.Frontend", "theme", "FrontendThemeState.cs");

        Assert.Contains("ApplyPreview", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("File.Write", source, StringComparison.Ordinal);
    }

    private static void ApplyPreview(FrontendThemeState state, string json)
    {
        var method = typeof(FrontendThemeState).GetMethod("ApplyPreview");
        Assert.NotNull(method);
        method!.Invoke(state, new object[] { JsonSerializer.Deserialize<JsonElement>(json) });
    }

    private static string RepoSource(params string[] segments)
        => File.ReadAllText(Path.Combine([RepositoryRoot, .. segments]));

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
