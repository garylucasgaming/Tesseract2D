using Editor.Backend.Scenes;

namespace Editor.Backend.Session;

/// <summary>
/// Reads simulation state through an injected provider so the dispatcher never
/// owns session state. Editor and Paused both permit editing; only Playing blocks.
/// </summary>
public sealed class EditorModeGuard
{
    private readonly Func<string> _simulationModeProvider;

    public EditorModeGuard(Func<string> simulationModeProvider)
    {
        _simulationModeProvider = simulationModeProvider
            ?? throw new ArgumentNullException(nameof(simulationModeProvider));
    }

    public bool IsPlaying
        => string.Equals(_simulationModeProvider(), SimulationModes.Playing, StringComparison.Ordinal);
}
