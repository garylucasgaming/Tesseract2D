using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Engine.Frontend.Shell;

/// <summary>
/// Production receiver for simulation mode changes. It subscribes directly to the
/// native <see cref="EventBus"/> so the viewport state changes without waiting for a
/// webview message round-trip. Webview envelopes handled by
/// <see cref="EditorShellController.TryHandleSimulationState"/> are a separate path.
/// </summary>
public sealed class SimulationStateBridge : IDisposable
{
    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IDisposable _subscription;
    private bool _disposed;

    public SimulationStateBridge(EventBus eventBus, ViewportSimulationState? simulationState = null)
    {
        ArgumentNullException.ThrowIfNull(eventBus);

        SimulationState = simulationState ?? ViewportSimulationState.Shared;
        _subscription = eventBus.Subscribe(HandleEvent);
    }

    public ViewportSimulationState SimulationState { get; }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _subscription.Dispose();
    }

    private void HandleEvent(EditorEvent editorEvent)
    {
        if (_disposed ||
            editorEvent is null ||
            !string.Equals(editorEvent.Type, EditorEventTypes.SimulationStateChanged, StringComparison.OrdinalIgnoreCase) ||
            editorEvent.Payload.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        try
        {
            var state = editorEvent.Payload.Deserialize<SimulationStateDto>(PayloadOptions);
            if (state is not null && !string.IsNullOrWhiteSpace(state.Mode))
                SimulationState.Update(state);
        }
        catch (JsonException)
        {
            // A malformed event must not break dispatch to the other subscribers.
        }
    }
}
