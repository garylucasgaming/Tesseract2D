using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React artifact, not just the source: the generated bundle
/// must carry the controls that drive the already-landed simulation commands.
/// </summary>
public class SimulationControlsBundleTests
{
    private static readonly string[] CommandIds =
    {
        "simulation.play",
        "simulation.pause",
        "simulation.stop",
    };

    private static readonly string[] VisibleLabels = { "Play", "Pause", "Stop" };

    [Fact]
    public void ShippedBundleContainsAllSimulationCommandIds()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        foreach (var commandId in CommandIds)
        {
            Assert.Contains($"\"{commandId}\"", bundle);
        }
    }

    [Fact]
    public void ShippedBundleSubscribesToSimulationStateChanged()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("SimulationStateChanged", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleRendersVisiblePlayPauseStopLabels()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        foreach (var label in VisibleLabels)
        {
            Assert.Matches(new Regex($@"children\s*:\s*""{Regex.Escape(label)}"""), bundle);
        }
    }

    [Fact]
    public void ShellSourceMapsEachControlToItsSimulationCommand()
    {
        var source = ReadShellSource();

        Assert.Contains("sendCommand('simulation.play')", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('simulation.pause')", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('simulation.stop')", source, StringComparison.Ordinal);
        Assert.Contains("onClick={playSimulation}", source, StringComparison.Ordinal);
        Assert.Contains("onClick={pauseSimulation}", source, StringComparison.Ordinal);
        Assert.Contains("onClick={stopSimulation}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellSourceDerivesControlAvailabilityFromEventPayloadMode()
    {
        var source = ReadShellSource();

        Assert.Contains("envelope.name === 'SimulationStateChanged'", source, StringComparison.Ordinal);
        Assert.Contains("envelope.payload?.mode", source, StringComparison.Ordinal);
        Assert.Contains("canPlay: mode === 'Editor' || mode === 'Paused'", source, StringComparison.Ordinal);
        Assert.Contains("canPause: mode === 'Playing'", source, StringComparison.Ordinal);
        Assert.Contains("canStop: mode === 'Playing' || mode === 'Paused'", source, StringComparison.Ordinal);
        Assert.Contains("disabled={!canPlay}", source, StringComparison.Ordinal);
        Assert.Contains("disabled={!canPause}", source, StringComparison.Ordinal);
        Assert.Contains("disabled={!canStop}", source, StringComparison.Ordinal);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string ReadShellSource()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "frontend", "EditorShell.jsx"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');
}
