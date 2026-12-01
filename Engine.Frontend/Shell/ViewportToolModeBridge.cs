using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Viewport;

namespace Engine.Frontend.Shell;

/// <summary>
/// Subscribes to backend viewport mode changes and updates a native
/// <see cref="ViewportToolModeState"/> without a webview round-trip.
/// </summary>
public sealed class ViewportToolModeBridge : IDisposable
{
    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IDisposable _subscription;
    private bool _disposed;

    public ViewportToolModeBridge(EventBus eventBus, ViewportToolModeState? state = null)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        State = state ?? ViewportToolModeState.Shared;
        _subscription = eventBus.Subscribe(HandleEvent);
    }

    public ViewportToolModeState State { get; }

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
            !string.Equals(editorEvent.Type, EditorEventTypes.ViewportModeChanged, StringComparison.OrdinalIgnoreCase) ||
            editorEvent.Payload.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        try
        {
            var dto = editorEvent.Payload.Deserialize<ViewportModeDto>(PayloadOptions);
            if (dto is not null && !string.IsNullOrWhiteSpace(dto.Mode))
                State.Update(dto);
        }
        catch (JsonException)
        {
        }
    }
}
