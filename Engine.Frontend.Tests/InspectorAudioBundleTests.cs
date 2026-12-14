using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the Inspector's AudioComponent affordance: preview/stop buttons in the
/// card header that dispatch the editor-only <c>audio.preview</c>/
/// <c>audio.stopPreview</c> commands, plus the manifest/README/CSS contracts.
/// </summary>
public class InspectorAudioBundleTests
{
    [Fact]
    public void InspectorSourceWiresBothAudioCommands()
    {
        var source = ReadInspectorSource();

        Assert.Contains("audio.preview", source, StringComparison.Ordinal);
        Assert.Contains("audio.stopPreview", source, StringComparison.Ordinal);
        Assert.Contains("Preview audio clip", source, StringComparison.Ordinal);
        Assert.Contains("Stop audio preview", source, StringComparison.Ordinal);
        Assert.Contains("componentTypeName: cardTypeName", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('audio.stopPreview', {})", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorSourceOnlyEnablesPreviewWithACommittedSoundPath()
    {
        var audioButtons = SliceBetween(
            ReadInspectorSource(),
            "const isAudioCard =",
            "{card.typeName !== 'TransformComponent' && (");

        Assert.Contains("card.values?.SoundPath?.value", audioButtons, StringComparison.Ordinal);
        Assert.Contains("audioSoundPath.length === 0", audioButtons, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsAudioButtonsAndCommandIds()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("\"audio.preview\"", bundle, StringComparison.Ordinal);
        Assert.Contains("\"audio.stopPreview\"", bundle, StringComparison.Ordinal);
        Assert.Contains("Preview audio clip", bundle, StringComparison.Ordinal);
        Assert.Contains("Stop audio preview", bundle, StringComparison.Ordinal);
        Assert.Contains(".inspector-card-audio-preview", bundle, StringComparison.Ordinal);
        Assert.Contains(".inspector-card-audio-stop", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorSourceWiresTheMixerBusPicker()
    {
        var source = ReadInspectorSource();

        // Phase 2 mixing: the AudioComponent.Bus field suggests the project
        // mixer's bus names via audio.buses; the shipped bundle is refreshed by
        // `npm run build` in Engine.Frontend/frontend.
        Assert.Contains("audio.buses", source, StringComparison.Ordinal);
        Assert.Contains("inspector-bus-keys", source, StringComparison.Ordinal);

        // A mixer-tool save emits ProjectFilesChanged; the Inspector must
        // re-run the cheap audio.buses fetch so new buses appear in the Bus
        // suggestions without a scene reload (the full asset-keys batch stays
        // per-scene).
        var refresh = SliceBetween(
            source, "Mixer bus names stay fresh across saves", "}, [busRevision]);");
        Assert.Contains("ProjectFilesChanged", refresh, StringComparison.Ordinal);
        Assert.Contains("audio.buses", refresh, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorManifestDeclaresAudioCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "inspector", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "inspector", "README.md"));

        Assert.Contains("\"audio.preview\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"audio.stopPreview\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"audio.buses\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"scene:read\"", manifest, StringComparison.Ordinal);

        Assert.Contains("`audio.preview`", readme, StringComparison.Ordinal);
        Assert.Contains("`audio.stopPreview`", readme, StringComparison.Ordinal);
        Assert.Contains("`audio.buses`", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void AudioButtonCssDeclaresCyanAffordanceAndDisabledState()
    {
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));

        // The selector search below depends on line endings, and local/CI
        // checkouts disagree (core.autocrlf); normalize to LF before matching.
        css = css.Replace("\r\n", "\n");

        Assert.Contains(".inspector-card-audio-preview,", css, StringComparison.Ordinal);
        Assert.Contains(".inspector-card-audio-stop {", css, StringComparison.Ordinal);
        Assert.Contains(
            "color: var(--t2d-cyan)",
            FindCssRule(css, ".inspector-card-audio-preview,\n.inspector-card-audio-stop"),
            StringComparison.Ordinal);
        Assert.Contains(".inspector-card-audio-preview:disabled,", css, StringComparison.Ordinal);
    }

    private static string ReadInspectorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "InspectorTool.jsx"));

    private static string SliceBetween(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"Missing '{start}'.");
        var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to > from, $"Missing '{end}'.");
        return source.Substring(from, to - from);
    }

    private static string FindCssRule(string css, string selector)
    {
        var index = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(index >= 0, $"Missing CSS rule for {selector}.");
        var end = css.IndexOf('}', index);
        Assert.True(end > index, $"Unclosed CSS rule for {selector}.");
        return css.Substring(index, end - index);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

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
