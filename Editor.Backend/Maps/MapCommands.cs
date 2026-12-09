using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;

namespace Editor.Backend.Maps;

/// <summary>
/// Registers the approved map commands. Tile size/value state lives in the active
/// scene's Map; picker selection and paint mode are held by MapToolService and every
/// result is a DTO. No Map, Grid, or DataComponent instance crosses the boundary.
/// The map list commands (map.create/delete/duplicate/rename/resize/setActive/
/// reorder/setEnabled) operate on the scene's map collection.
/// </summary>
public static class MapCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        ToolSession tools,
        ViewportToolModeService viewportModes)
        => RegisterCore(catalog, session, tools, viewportModes);

    internal static MapToolService RegisterCore(
        CommandCatalog catalog,
        EditorSceneSession session,
        ToolSession tools,
        ViewportToolModeService viewportModes,
        UndoStack? undoStack = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(viewportModes);

        var service = new MapToolService(session, tools, viewportModes);
        MapPaintRoute.Service = service;
        if (undoStack is not null)
        {
            service.UndoStackOverride = undoStack;
        }

        // Phase 4b smart tiling: the ruleset lifecycle lives in its own service
        // but registers through the map command surface (map.ruleset.*), so the
        // Tilemap tool and the host see one catalog.
        TileRulesetCommands.Register(catalog, session, new TileRulesetToolService(session));

        RegisterRead(
            catalog,
            "map.list",
            "List Maps",
            Array.Empty<string>(),
            _ => JsonSerializer.SerializeToElement(service.List(), OutputOptions));

        RegisterRead(
            catalog,
            "map.select",
            "Select Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.Select(Require(input, "mapName")),
                OutputOptions),
            // The picker payload carries the map's grid geometry; native listeners
            // (the tile paint router) need it whenever the active map changes.
            emittedEvents: new[] { EditorEventTypes.MapTileChanged });

        RegisterRead(
            catalog,
            "map.setActive",
            "Set Active Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.SetActive(Require(input, "mapName")),
                OutputOptions),
            emittedEvents: new[] { EditorEventTypes.MapTileChanged });

        RegisterWrite(
            catalog,
            "map.create",
            "Create Map",
            new[] { "width", "height" },
            input => JsonSerializer.SerializeToElement(
                service.Create(input.Deserialize<MapCreateRequest>(InputOptions) ?? new MapCreateRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.delete",
            "Delete Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.Delete(Require(input, "mapName")),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.duplicate",
            "Duplicate Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.Duplicate(input.Deserialize<MapDuplicateRequest>(InputOptions) ?? new MapDuplicateRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.rename",
            "Rename Map",
            new[] { "mapName", "newName" },
            input => JsonSerializer.SerializeToElement(
                service.Rename(input.Deserialize<MapRenameRequest>(InputOptions) ?? new MapRenameRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.resize",
            "Resize Map",
            new[] { "mapName", "width", "height" },
            input => JsonSerializer.SerializeToElement(
                service.Resize(input.Deserialize<MapResizeRequest>(InputOptions) ?? new MapResizeRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.reorder",
            "Reorder Map",
            new[] { "mapName", "order" },
            input => JsonSerializer.SerializeToElement(
                service.Reorder(input.Deserialize<MapReorderRequest>(InputOptions) ?? new MapReorderRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.setEnabled",
            "Set Map Enabled",
            new[] { "mapName", "enabled" },
            input => JsonSerializer.SerializeToElement(
                service.SetEnabled(input.Deserialize<MapSetEnabledRequest>(InputOptions) ?? new MapSetEnabledRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.gridType.set",
            "Set Map Grid Type",
            new[] { "mapName", "gridType" },
            input => JsonSerializer.SerializeToElement(
                service.SetGridType(input.Deserialize<MapGridTypeRequest>(InputOptions) ?? new MapGridTypeRequest()),
                OutputOptions));

        // Phase 6b map-level collision gate: toggles whether the runtime
        // tilemap collider system builds static fixtures from this map's
        // hasCollider cells (serialized on the map, default enabled).
        RegisterWrite(
            catalog,
            "map.collision.setEnabled",
            "Set Map Collision Enabled",
            new[] { "mapName", "enabled" },
            input => JsonSerializer.SerializeToElement(
                service.SetCollisionEnabled(
                    input.Deserialize<MapSetCollisionEnabledRequest>(InputOptions) ?? new MapSetCollisionEnabledRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.tile.select",
            "Select Tile",
            new[] { "tileIndex" },
            input => JsonSerializer.SerializeToElement(
                service.SelectTile(
                    (input.Deserialize<TileIndexRequest>(InputOptions) ?? new TileIndexRequest()).TileIndex),
                OutputOptions),
            mutatesScene: false,
            emittedEvents: new[] { EditorEventTypes.MapTileChanged });

        RegisterWrite(
            catalog,
            "map.tile.size",
            "Set Tile Size",
            new[] { "tileSize" },
            input => JsonSerializer.SerializeToElement(
                service.SetTileSize(input.Deserialize<TileSizeRequest>(InputOptions) ?? new TileSizeRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.tile.type.set",
            "Set Tile Type",
            new[] { "tileIndex", "rowId" },
            input => JsonSerializer.SerializeToElement(
                service.BindTile(
                    (input.Deserialize<TileIndexRequest>(InputOptions) ?? new TileIndexRequest()).TileIndex,
                    ReadNullableString(input, "rowId")),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.tile.custom-value.set",
            "Set Tile Custom Value",
            new[] { "tileIndex", "value" },
            input => JsonSerializer.SerializeToElement(
                service.SetCustomValue(
                    input.Deserialize<TileIndexValueRequest>(InputOptions) ?? new TileIndexValueRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.paint.mode.set",
            "Set Paint Mode",
            new[] { "enabled" },
            input => JsonSerializer.SerializeToElement(
                service.SetPaintMode(
                    (input.Deserialize<PaintModeRequest>(InputOptions) ?? new PaintModeRequest()).Enabled),
                OutputOptions),
            mutatesScene: false,
            emittedEvents: new[] { EditorEventTypes.MapPaintModeChanged },
            requiresEditorMode: true);

        RegisterWrite(
            catalog,
            "map.tile.value.set",
            "Set Tile Value",
            new[] { "x", "y", "value" },
            input => JsonSerializer.SerializeToElement(
                service.SetValue(input.Deserialize<CellValueRequest>(InputOptions) ?? new CellValueRequest()),
                OutputOptions));

        // Phase 3c per-cell data editing: read one painted cell's TileDataComponent
        // fields (tile type, hasCollider, tags) and write them back through the
        // per-cell journal. The write path is gated like the other cell writes
        // and emits MapTileChanged; new tags register in the tile database.
        RegisterRead(
            catalog,
            "map.tile.data.get",
            "Get Tile Cell Data",
            new[] { "x", "y" },
            input => JsonSerializer.SerializeToElement(
                service.GetCellData(input.Deserialize<CellRequest>(InputOptions) ?? new CellRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.tile.data.set",
            "Set Tile Cell Data",
            new[] { "x", "y" },
            input => JsonSerializer.SerializeToElement(
                service.SetCellData(input.Deserialize<CellDataRequest>(InputOptions) ?? new CellDataRequest()),
                OutputOptions));

        // Phase 3c per-tile-type defaults: edits the tile-database row bound to
        // a spritesheet tile index (tile type, hasCollider, default tags) and
        // re-stamps painted cells of that type.
        RegisterWrite(
            catalog,
            "map.tile.row-data.set",
            "Set Tile Row Data",
            new[] { "tileIndex" },
            input => JsonSerializer.SerializeToElement(
                service.SetRowData(input.Deserialize<RowDataRequest>(InputOptions) ?? new RowDataRequest()),
                OutputOptions));

        // Phase 3b painting UX: viewport tool state, brush size, stamp
        // clipboard and undo/redo. Tool-state commands return the refreshed
        // picker (carrying tool/brush/selection/stamp fields) and emit
        // MapTileChanged so the native overlay and the webview stay in sync.
        RegisterWrite(
            catalog,
            "map.tool.set",
            "Set Paint Tool",
            new[] { "tool" },
            input => JsonSerializer.SerializeToElement(
                service.SetTool(Require(input, "tool")),
                OutputOptions),
            mutatesScene: false,
            emittedEvents: new[] { EditorEventTypes.MapTileChanged });

        RegisterWrite(
            catalog,
            "map.tool.brush",
            "Set Brush Size",
            new[] { "size" },
            input => JsonSerializer.SerializeToElement(
                service.SetBrushSize(RequireInt(input, "size")),
                OutputOptions),
            mutatesScene: false,
            emittedEvents: new[] { EditorEventTypes.MapTileChanged });

        // Undo/redo run the shared editor undo stack (tilemap strokes push
        // coalesced journal entries). The output carries the refreshed picker
        // so listeners see the grid state after the operation.
        RegisterWrite(
            catalog,
            "map.undo",
            "Undo",
            Array.Empty<string>(),
            _ => JsonSerializer.SerializeToElement(service.Undo(), OutputOptions),
            requiresEditorMode: true);

        RegisterWrite(
            catalog,
            "map.redo",
            "Redo",
            Array.Empty<string>(),
            _ => JsonSerializer.SerializeToElement(service.Redo(), OutputOptions),
            requiresEditorMode: true);

        return service;
    }

    private static void RegisterRead(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        Func<JsonElement, JsonElement> execute,
        string[]? emittedEvents = null)
        => catalog.Register(
            CreateMetadata(id, title, required, "map:read", mutatesScene: false, emittedEvents),
            (input, _) => execute(input));

    private static void RegisterWrite(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        Func<JsonElement, JsonElement> execute,
        bool mutatesScene = true,
        string[]? emittedEvents = null,
        bool requiresEditorMode = false)
        => catalog.Register(
            CreateMetadata(id, title, required, "map:write", mutatesScene, emittedEvents, requiresEditorMode),
            (input, _) => execute(input));

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string permission,
        bool mutatesScene,
        string[]? emittedEvents = null,
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents ??
                (mutatesScene ? new[] { EditorEventTypes.MapTileChanged } : Array.Empty<string>()),
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: mutatesScene,
            RequiresEditorMode: requiresEditorMode);

    private static string Require(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException($"'{propertyName}' cannot be blank.", propertyName);
        }

        return text.Trim();
    }

    private static string? ReadNullableString(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static int RequireInt(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        if (!value.TryGetInt32(out var parsed))
        {
            throw new ArgumentException($"'{propertyName}' must be an integer.", propertyName);
        }

        return parsed;
    }
}
