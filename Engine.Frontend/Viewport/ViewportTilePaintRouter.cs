using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Keeps the native paint controller's cell grid in sync with the live picker DTOs
/// emitted by map commands, then forwards paint intents through the command
/// dispatcher. The router never reads an engine Map or DataComponent.
/// </summary>
public sealed class ViewportTilePaintRouter : IDisposable
{
    private readonly IDisposable _subscription;
    private int _tileSize = 32;
    private int _columns;
    private int _rows;

    public ViewportTilePaintRouter(
        EventBus eventBus,
        Func<ViewportTilePaintRequest, Task> dispatch)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(dispatch);

        Controller = new ViewportTilePaintController(
            request => _ = dispatch(request),
            _tileSize,
            1,
            0,
            0,
            _columns,
            _rows);

        _subscription = eventBus.Subscribe(OnEditorEvent);
    }

    public ViewportTilePaintController Controller { get; }

    public void Dispose() => _subscription.Dispose();

    private void OnEditorEvent(EditorEvent editorEvent)
    {
        if (editorEvent.Type == EditorEventTypes.MapPaintModeChanged)
        {
            // Only the backend's effective paint-mode event may change input policy.
            if (TryReadObject(editorEvent, out var root)
                && TryReadBool(root, "paintMode", out var paintMode))
            {
                Controller.SetPaintMode(paintMode);
            }

            // The payload is the same picker DTO the tile commands emit; keep the
            // grid geometry in sync here too, so enabling paint mode configures
            // the grid even when no tile command ran first (the author's exact
            // failure: paint worked only after pressing "Apply Tile Size").
            SyncGridGeometry(editorEvent);
            return;
        }

        if (editorEvent.Type != EditorEventTypes.MapTileChanged || !TryReadObject(editorEvent, out var payload))
            return;

        // A picker refresh may resize the grid, but it must never re-enable paint.
        SyncGridGeometry(editorEvent);
    }

    private void SyncGridGeometry(EditorEvent editorEvent)
    {
        if (!TryReadObject(editorEvent, out var payload))
            return;

        // The WORLD cell size is the map's tileSize: the renderer draws cells at
        // TileSize world units. The picker's "scale"/"cellPixels" is webview-only
        // zoom and must not leak into viewport cell math. Payloads without
        // geometry (some tests) must not clobber a manually configured grid.
        var changed = false;
        if (TryRead(payload, "tileSize", out var tileSize) && tileSize > 0)
        {
            _tileSize = tileSize;
            changed = true;
        }

        if (TryRead(payload, "gridWidth", out var columns) && columns > 0)
        {
            _columns = columns;
            changed = true;
        }

        if (TryRead(payload, "gridHeight", out var rows) && rows > 0)
        {
            _rows = rows;
            changed = true;
        }

        if (changed)
            Controller.Configure(_tileSize, 1, 0, 0, _columns, _rows);
    }

    private static bool TryReadObject(EditorEvent editorEvent, out JsonElement root)
    {
        try
        {
            using var document = JsonDocument.Parse(editorEvent.Payload.GetRawText());
            root = document.RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            // A malformed event payload must never break viewport input.
            root = default;
            return false;
        }
    }

    private static bool TryReadBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var property) ||
            property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;

        value = property.GetBoolean();
        return true;
    }

    private static bool TryRead(JsonElement root, string name, out int value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number)
            return false;

        return property.TryGetInt32(out value);
    }
}
