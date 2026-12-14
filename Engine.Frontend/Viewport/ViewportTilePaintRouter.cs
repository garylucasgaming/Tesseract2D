using System.Globalization;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Engine.Core.Gameplay;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Keeps the native paint controller's cell grid in sync with the live picker DTOs
/// emitted by map commands, then forwards paint intents to the internal
/// MapToolService.Paint route (the caller Program.cs provides). The router never
/// reads an engine Map or DataComponent.
/// </summary>
public sealed class ViewportTilePaintRouter : IDisposable
{
    private readonly IDisposable _subscription;
    private int _tileSize = 32;
    private double _originX;
    private double _originY;
    private int _columns;
    private int _rows;
    private MapGridType _gridType = MapGridType.Square;

    // Phase 3a overlay snapshot fields (picker-payload derived only).
    private TilemapOverlaySnapshot _overlaySnapshot = TilemapOverlaySnapshot.Empty;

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
            _rows,
            _gridType);

        _subscription = eventBus.Subscribe(OnEditorEvent);
    }

    public ViewportTilePaintController Controller { get; }

    /// <summary>
    /// Snapshot holder the viewport overlay reads. It is updated from the same
    /// picker payloads that configure the controller — no engine Map access.
    /// </summary>
    public TilemapOverlayState OverlayState { get; } = new();

    public void Dispose() => _subscription.Dispose();

    private void OnEditorEvent(EditorEvent editorEvent)
    {
        if (editorEvent.Type == EditorEventTypes.MapPaintModeChanged)
        {
            // Only the backend's effective paint-mode event may change input policy.
            if (TryReadObject(editorEvent, out var paintPayload))
            {
                if (TryReadBool(paintPayload, "paintMode", out var paintMode))
                {
                    Controller.SetPaintMode(paintMode);
                }

                // The payload is the same picker DTO the tile commands emit; keep
                // the grid geometry in sync here too, so enabling paint mode
                // configures the grid even when no tile command ran first (the
                // author's exact failure: paint worked only after pressing
                // "Apply Tile Size").
                SyncGridGeometry(paintPayload);
                SyncControllerToolState(paintPayload);
                PublishOverlaySnapshot(paintPayload);
            }

            return;
        }

        if (editorEvent.Type != EditorEventTypes.MapTileChanged || !TryReadObject(editorEvent, out var payload))
            return;

        // Undo/redo outputs wrap their refreshed picker ("{ undone, picker }");
        // descend so the overlay reads the post-operation grid state.
        if (payload.TryGetProperty("picker", out var nested)
            && nested.ValueKind == JsonValueKind.Object)
        {
            payload = nested.Clone();
        }

        // A picker refresh may resize the grid, but it must never re-enable paint.
        SyncGridGeometry(payload);
        SyncControllerToolState(payload);
        PublishOverlaySnapshot(payload);
    }

    /// <summary>
    /// Mirrors the picker payload's tool/brush state into the paint controller.
    /// The controller is the per-stroke source of truth for ApplyViewportTool:
    /// every paint intent carries its tool/brush size, so a controller stuck at
    /// the defaults would clobber the backend tool state on the next click.
    /// Sync and refresh are different concerns — self-source filtering lives in
    /// the webview refresh path (avoiding refresh loops), never here. Payloads
    /// without these fields (legacy or partial) keep the controller's values.
    /// </summary>
    private void SyncControllerToolState(JsonElement payload)
    {
        if (TryReadString(payload, "tool", out var toolText)
            && Enum.TryParse<MapViewportTool>(toolText, ignoreCase: true, out var parsedTool)
            && parsedTool != Controller.Tool)
        {
            // Guarded: SetTool drops an in-flight stroke, and every paint edit
            // echoes the current tool back in its picker payload — re-applying
            // it mid-stroke would clear the shape-tool drag preview.
            Controller.SetTool(parsedTool);
        }

        if (TryRead(payload, "brushSize", out var brushSize) && brushSize > 0)
        {
            Controller.SetBrushSize(Math.Min(brushSize, 4));
        }
    }

    private void SyncGridGeometry(JsonElement payload)
    {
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

        // The edit target's world-space origin shifts cell (0,0); picker payloads
        // carry it so picking stays aligned with offset maps.
        if (TryReadDouble(payload, "originX", out var originX))
        {
            _originX = originX;
            changed = true;
        }

        if (TryReadDouble(payload, "originY", out var originY))
        {
            _originY = originY;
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

        // The active map's grid type drives the picking projection. Absent or
        // unrecognized values keep Square (legacy payloads, some tests).
        if (TryReadString(payload, "gridType", out var gridType))
        {
            var parsed = Enum.TryParse<MapGridType>(gridType, ignoreCase: true, out var value)
                ? value
                : MapGridType.Square;
            if (parsed != _gridType)
            {
                _gridType = parsed;
                changed = true;
            }
        }

        if (changed)
            Controller.Configure(_tileSize, 1, _originX, _originY, _columns, _rows, _gridType);
    }

    /// <summary>
    /// Rebuilds the overlay snapshot from the payload. Fields absent from a
    /// payload keep their previous values (legacy payloads never clobber);
    /// PaintMode always mirrors <see cref="ViewportTilePaintController.Enabled"/>,
    /// which only the backend's effective paint-mode event may change.
    /// </summary>
    private void PublishOverlaySnapshot(JsonElement payload)
    {
        var maps = TryReadMaps(payload) ?? _overlaySnapshot.Maps;
        var gridValues = TryReadGridValues(payload) ?? _overlaySnapshot.GridValues;
        var selectedTileIndex = TryReadOptionalInt(payload, "selectedTileIndex") ?? _overlaySnapshot.SelectedTileIndex;
        var textureWidth = TryRead(payload, "textureWidth", out var textureWidthValue) && textureWidthValue > 0
            ? textureWidthValue
            : _overlaySnapshot.TextureWidth;
        var tileSetPath = TryReadString(payload, "texturePath", out var texturePath) && texturePath.Length > 0
            ? texturePath
            : _overlaySnapshot.TileSetPath;
        var selectedTileValue = ResolveSelectedTileValue(payload, selectedTileIndex) ?? _overlaySnapshot.SelectedTileValue;
        var eraseActive = TryReadBool(payload, "eraseActive", out var erase) ? erase : _overlaySnapshot.EraseActive;
        var sprSheet = TryReadSprSheetMetrics(payload) ?? _overlaySnapshot.SprSheet;

        // Phase 3b tool state (absent fields keep their previous values).
        var tool = TryReadString(payload, "tool", out var toolText)
                   && Enum.TryParse<MapViewportTool>(toolText, ignoreCase: true, out var parsedTool)
            ? parsedTool
            : _overlaySnapshot.Tool;
        var brushSize = TryRead(payload, "brushSize", out var brush) && brush > 0
            ? Math.Min(brush, 4)
            : _overlaySnapshot.BrushSize;

        _overlaySnapshot = new TilemapOverlaySnapshot(
            eraseActive,
            _gridType,
            _columns,
            _rows,
            _tileSize,
            _originX,
            _originY,
            selectedTileIndex,
            selectedTileValue,
            tileSetPath,
            textureWidth,
            gridValues,
            maps,
            tool,
            brushSize,
            sprSheet);
        OverlayState.Publish(_overlaySnapshot);
    }

    /// <summary>
    /// The picker's optional spritesheet binding (sprSheetPath plus cell
    /// metrics). Bound when the payload carries positive cell dimensions —
    /// exactly <see cref="TileSheetMetrics.IsSpritesheet"/>, so a bound sheet
    /// slices the ghost by the sheet's cell grid while null/zero metrics keep
    /// the legacy uniform TileSize slicing. A payload without the spr* fields
    /// at all (legacy payloads, some tests) keeps the previous metrics, while a
    /// payload that carries them (the DTO always serializes them) resets the
    /// binding — zero dims there mean the map unbound its sheet.
    /// </summary>
    private static TileSheetMetrics? TryReadSprSheetMetrics(JsonElement payload)
    {
        if (!payload.TryGetProperty("sprCellWidth", out _)
            && !payload.TryGetProperty("sprCellHeight", out _))
        {
            return null;
        }

        var cellWidth = TryRead(payload, "sprCellWidth", out var width) ? width : 0;
        var cellHeight = TryRead(payload, "sprCellHeight", out var height) ? height : 0;
        var spacing = TryRead(payload, "sprSpacing", out var spacingValue) ? spacingValue : 0;
        var margin = TryRead(payload, "sprMargin", out var marginValue) ? marginValue : 0;

        if (cellWidth <= 0 || cellHeight <= 0)
            return TileSheetMetrics.None;

        return new TileSheetMetrics(cellWidth, cellHeight, Math.Max(0, spacing), Math.Max(0, margin));
    }

    /// <summary>
    /// The paint primitive writes <c>Map.GetCustomValueForTile(selected)</c>,
    /// which falls back to the sheet tile index when no custom value is bound —
    /// mirror that so the dual-grid ghost predicts the right fill bit.
    /// </summary>
    private static int? ResolveSelectedTileValue(JsonElement payload, int? selectedTileIndex)
    {
        if (selectedTileIndex is not { } index)
            return null;

        if (payload.TryGetProperty("values", out var values)
            && values.ValueKind == JsonValueKind.Object
            && values.TryGetProperty(index.ToString(CultureInfo.InvariantCulture), out var entry)
            && entry.ValueKind == JsonValueKind.Number
            && entry.TryGetInt32(out var value))
        {
            return value;
        }

        return index;
    }

    private static IReadOnlyList<TilemapOverlayMapInfo>? TryReadMaps(JsonElement payload)
    {
        if (!payload.TryGetProperty("visibleMaps", out var maps) || maps.ValueKind != JsonValueKind.Array)
            return null;

        var parsed = new List<TilemapOverlayMapInfo>();
        foreach (var entry in maps.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                continue;

            var name = entry.TryGetProperty("name", out var nameProperty) && nameProperty.ValueKind == JsonValueKind.String
                ? nameProperty.GetString() ?? string.Empty
                : string.Empty;
            var originX = entry.TryGetProperty("originX", out var originXProperty) && originXProperty.TryGetDouble(out var ox) ? ox : 0;
            var originY = entry.TryGetProperty("originY", out var originYProperty) && originYProperty.TryGetDouble(out var oy) ? oy : 0;
            var width = entry.TryGetProperty("width", out var widthProperty) && widthProperty.TryGetInt32(out var w) ? w : 0;
            var height = entry.TryGetProperty("height", out var heightProperty) && heightProperty.TryGetInt32(out var h) ? h : 0;
            var tileSize = entry.TryGetProperty("tileSize", out var tileSizeProperty) && tileSizeProperty.TryGetInt32(out var ts) ? ts : 32;
            var gridType = Enum.TryParse<MapGridType>(
                entry.TryGetProperty("gridType", out var gridTypeProperty) && gridTypeProperty.ValueKind == JsonValueKind.String
                    ? gridTypeProperty.GetString()
                    : null,
                ignoreCase: true,
                out var parsedGridType)
                ? parsedGridType
                : MapGridType.Square;
            var active = entry.TryGetProperty("active", out var activeProperty)
                         && activeProperty.ValueKind == JsonValueKind.True;
            var visible = !entry.TryGetProperty("visible", out var visibleProperty) || visibleProperty.ValueKind != JsonValueKind.False;

            parsed.Add(new TilemapOverlayMapInfo(
                name,
                (float)originX,
                (float)originY,
                width,
                height,
                tileSize,
                gridType,
                active,
                visible));
        }

        return parsed;
    }

    private static IReadOnlyList<int>? TryReadGridValues(JsonElement payload)
    {
        if (!payload.TryGetProperty("gridValues", out var values) || values.ValueKind != JsonValueKind.Array)
            return null;

        var parsed = new List<int>();
        foreach (var entry in values.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Number && entry.TryGetInt32(out var value))
                parsed.Add(value);
        }

        return parsed;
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

    private static int? TryReadOptionalInt(JsonElement root, string name)
        => TryRead(root, name, out var value) ? value : null;

    private static bool TryReadDouble(JsonElement root, string name, out double value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number)
            return false;

        return property.TryGetDouble(out value);
    }

    private static bool TryReadString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;

        value = property.GetString() ?? string.Empty;
        return true;
    }
}
