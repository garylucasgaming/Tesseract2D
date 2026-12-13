using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contracts for the Phase 4b-2 audio panels: the Chiptune tool
/// (song.* commands, piano-roll, bus picker) and the Mixer tool (mixer.load/
/// mixer.save round-trip, shared effect-slot editor). Same style as
/// InspectorAudioBundleTests — the shipped bundle is refreshed by
/// `npm run build` in Engine.Frontend/frontend.
/// </summary>
public class AudioToolBundleTests
{
    [Fact]
    public void ToolHostRegistersBothAudioToolBodies()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("import ChiptuneTool from './ChiptuneTool.jsx';", host, StringComparison.Ordinal);
        Assert.Contains("import MixerTool from './MixerTool.jsx';", host, StringComparison.Ordinal);
        Assert.Contains("chiptune: ChiptuneTool,", host, StringComparison.Ordinal);
        Assert.Contains("mixer: MixerTool,", host, StringComparison.Ordinal);
    }

    [Fact]
    public void ChiptuneToolWiresEverySongCommand()
    {
        var source = ReadComponent("ChiptuneTool.jsx");

        Assert.Contains("sendCommand('song.list', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('song.create', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('song.open', { path })", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('song.save', request)", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('song.preview', { song })", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('song.stopPreview', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('song.export', request)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ChiptuneToolSourceWiresTheMixerBusPicker()
    {
        var source = ReadComponent("ChiptuneTool.jsx");

        // The channel Bus picker suggests the project mixer's bus names via
        // audio.buses (InspectorTool's inspector-bus-keys pattern, Phase 2).
        Assert.Contains("sendCommand('audio.buses', {})", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Bus\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ChiptuneToolImplementsTheTokenGrammar()
    {
        var source = ReadComponent("ChiptuneTool.jsx");

        // Track tokens: notes ("C#4"), the ":N" gate suffix, rests ("."), and
        // note-offs ("="); the FL keyboard + grid place/erase both funnel
        // through setStepToken.
        Assert.Contains("function parseToken(", source, StringComparison.Ordinal);
        Assert.Contains("function midiToToken(", source, StringComparison.Ordinal);
        Assert.Contains("'='", source, StringComparison.Ordinal);
        Assert.Contains("'.'", source, StringComparison.Ordinal);
        Assert.Contains("onContextMenu", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Piano keyboard\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void MixerToolWiresLoadAndSave()
    {
        var source = ReadComponent("MixerTool.jsx");

        Assert.Contains("sendCommand('mixer.load', {})", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('mixer.save', { mixer })", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BothAudioToolsReuseTheEffectSlotEditor()
    {
        var slotSource = ReadComponent("EffectSlotEditor.jsx");
        var chipSource = ReadComponent("ChiptuneTool.jsx");
        var mixerSource = ReadComponent("MixerTool.jsx");

        // One shared component edits EffectSlotDto slots for song channels and
        // mixer buses alike; its type list mirrors AudioEffectSlot.KnownTypes.
        Assert.Contains("'Reverb', 'Delay', 'LowPass', 'HighPass', 'BandPass', 'Chorus', 'Distortion', 'Compressor'", slotSource, StringComparison.Ordinal);
        Assert.Contains("from './EffectSlotEditor.jsx'", chipSource, StringComparison.Ordinal);
        Assert.Contains("from './EffectSlotEditor.jsx'", mixerSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AudioToolManifestsDeclareTheirCommandsAndPermissions()
    {
        var chiptune = ReadBuiltInFile("chiptune", "tool.json");
        var mixer = ReadBuiltInFile("mixer", "tool.json");

        foreach (var command in new[] { "song.list", "song.create", "song.open", "song.save", "song.preview", "song.stopPreview", "song.export", "audio.buses" })
        {
            Assert.Contains($"\"{command}\"", chiptune, StringComparison.Ordinal);
        }

        foreach (var command in new[] { "mixer.load", "mixer.save", "audio.buses" })
        {
            Assert.Contains($"\"{command}\"", mixer, StringComparison.Ordinal);
        }

        Assert.Contains("\"files:read\"", chiptune, StringComparison.Ordinal);
        Assert.Contains("\"files:write\"", chiptune, StringComparison.Ordinal);
        Assert.Contains("\"scene:read\"", chiptune, StringComparison.Ordinal);
        Assert.Contains("\"files:read\"", mixer, StringComparison.Ordinal);
        Assert.Contains("\"files:write\"", mixer, StringComparison.Ordinal);
    }

    private static string ReadComponent(string name)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", name));

    private static string ReadBuiltInFile(string toolId, string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", toolId, fileName));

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
