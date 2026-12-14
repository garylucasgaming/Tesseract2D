using Editor.Backend.Scenes;

namespace Editor.Backend.Session;

/// <summary>
/// Reads simulation state through an injected provider so the dispatcher never
/// owns session state. Editor and Paused both permit editing; only Playing blocks.
/// An optional second provider reports in-progress scene host swaps
/// (auto-save + reload after a gameplay hot reload), during which mutating
/// commands are rejected instead of racing the swap.
/// </summary>
public sealed class EditorModeGuard
{
    private readonly Func<string> _simulationModeProvider;
    private readonly Func<bool>? _sceneSwapInProgressProvider;

    public EditorModeGuard(
        Func<string> simulationModeProvider,
        Func<bool>? sceneSwapInProgressProvider = null)
    {
        _simulationModeProvider = simulationModeProvider
            ?? throw new ArgumentNullException(nameof(simulationModeProvider));
        _sceneSwapInProgressProvider = sceneSwapInProgressProvider;
    }

    public bool IsPlaying
        => string.Equals(_simulationModeProvider(), SimulationModes.Playing, StringComparison.Ordinal);

    /// <summary>The canonical simulation mode string (<see cref="SimulationModes.Editor"/>/
    /// <see cref="SimulationModes.Playing"/>/<see cref="SimulationModes.Paused"/>) for status reporting.</summary>
    public string CurrentMode => _simulationModeProvider();

    /// <summary>
    /// True while the session is swapping the scene host (save + reload). The
    /// dispatcher rejects MutatesScene commands during the window so an edit
    /// cannot mutate the outgoing host and be silently lost.
    /// </summary>
    public bool IsSceneSwapInProgress
        => _sceneSwapInProgressProvider?.Invoke() ?? false;
}
