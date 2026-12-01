using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;

namespace Editor.Backend.Maps;

/// <summary>
/// Clears a stale paint request when the viewport mode, Tilemap window, or
/// simulation state makes painting impossible. It never enables paint: the
/// explicit map.paint.mode.set command remains the only writer that can turn it on.
/// </summary>
internal sealed class PaintModeCoordinator : IDisposable
{
    private static readonly JsonElement DisabledPayload =
        JsonSerializer.SerializeToElement(new { paintMode = false });

    private readonly EventBus _bus;
    private readonly MapToolService _service;
    private readonly ToolSession _tools;
    private readonly ViewportToolModeService _modes;
    private readonly EditorSceneSession _session;
    private readonly IDisposable _subscription;

    public PaintModeCoordinator(
        EventBus bus,
        MapToolService service,
        ToolSession tools,
        ViewportToolModeService modes,
        EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(modes);
        ArgumentNullException.ThrowIfNull(session);

        _bus = bus;
        _service = service;
        _tools = tools;
        _modes = modes;
        _session = session;
        _subscription = bus.Subscribe(OnEditorEvent);
    }

    public void Dispose() => _subscription.Dispose();

    private void OnEditorEvent(EditorEvent editorEvent)
    {
        if (editorEvent.Type == EditorEventTypes.ViewportModeChanged)
        {
            if (!string.Equals(_modes.Mode, ViewportToolModes.TilePaint, StringComparison.Ordinal))
                ResetAndPublish();
            return;
        }

        if (editorEvent.Type == EditorEventTypes.ToolClosed)
        {
            var id = ReadString(editorEvent.Payload, "id");
            if (string.Equals(id, BuiltInToolIds.Tilemap, StringComparison.OrdinalIgnoreCase)
                && !_tools.IsOpen(BuiltInToolIds.Tilemap))
            {
                ResetAndPublish();
            }

            return;
        }

        if (editorEvent.Type == EditorEventTypes.SimulationStateChanged)
        {
            var mode = ReadString(editorEvent.Payload, "mode");
            if (string.Equals(_session.SimulationMode, SimulationModes.Playing, StringComparison.Ordinal)
                || string.Equals(mode, SimulationModes.Playing, StringComparison.Ordinal))
            {
                ResetAndPublish();
            }
        }
    }

    private void ResetAndPublish()
    {
        if (!_service.ResetPaintMode())
            return;

        _bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            DisabledPayload,
            "PaintModeCoordinator"));
    }

    private static string? ReadString(JsonElement payload, string propertyName)
        => payload.ValueKind == JsonValueKind.Object
           && payload.TryGetProperty(propertyName, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
