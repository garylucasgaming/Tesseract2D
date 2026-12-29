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
            emittedEvents: new[] { EditorEventTypes.MapTileChanged },
            properties: new { mapName = new { type = "string" } });

        RegisterRead(
            catalog,
            "map.setActive",
            "Set Active Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.SetActive(Require(input, "mapName")),
                OutputOptions),
            emittedEvents: new[] { EditorEventTypes.MapTileChanged },
            properties: new { mapName = new { type = "string" } });

        RegisterWrite(
            catalog,
            "map.create",
            "Create Map",
            new[] { "width", "height" },
            input => JsonSerializer.SerializeToElement(
                service.Create(input.Deserialize<MapCreateRequest>(InputOptions) ?? new MapCreateRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                width = new { type = "integer" },
                height = new { type = "integer" },
            });

        RegisterWrite(
            catalog,
            "map.delete",
            "Delete Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.Delete(Require(input, "mapName")),
                OutputOptions),
            properties: new { mapName = new { type = "string" } });

        RegisterWrite(
            catalog,
            "map.duplicate",
            "Duplicate Map",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.Duplicate(input.Deserialize<MapDuplicateRequest>(InputOptions) ?? new MapDuplicateRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                newName = new { type = "string" },
            });

        RegisterWrite(
            catalog,
            "map.rename",
            "Rename Map",
            new[] { "mapName", "newName" },
            input => JsonSerializer.SerializeToElement(
                service.Rename(input.Deserialize<MapRenameRequest>(InputOptions) ?? new MapRenameRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                newName = new { type = "string" },
            });

        RegisterWrite(
            catalog,
            "map.resize",
            "Resize Map",
            new[] { "mapName", "width", "height" },
            input => JsonSerializer.SerializeToElement(
                service.Resize(input.Deserialize<MapResizeRequest>(InputOptions) ?? new MapResizeRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                width = new { type = "integer" },
                height = new { type = "integer" },
            });

        RegisterWrite(
            catalog,
            "map.reorder",
            "Reorder Map",
            new[] { "mapName", "order" },
            input => JsonSerializer.SerializeToElement(
                service.Reorder(input.Deserialize<MapReorderRequest>(InputOptions) ?? new MapReorderRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                order = new { type = "integer" },
            });

        RegisterWrite(
            catalog,
            "map.setEnabled",
            "Set Map Enabled",
            new[] { "mapName", "enabled" },
            input => JsonSerializer.SerializeToElement(
                service.SetEnabled(input.Deserialize<MapSetEnabledRequest>(InputOptions) ?? new MapSetEnabledRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                enabled = new { type = "boolean" },
            });

        RegisterWrite(
            catalog,
            "map.gridType.set",
            "Set Map Grid Type",
            new[] { "mapName", "gridType" },
            input => JsonSerializer.SerializeToElement(
                service.SetGridType(input.Deserialize<MapGridTypeRequest>(InputOptions) ?? new MapGridTypeRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                gridType = new { type = "string", @enum = new[] { "Square", "DualGrid", "Isometric" } },
            });

        // M2: write the map's tileset binding — a texture reference (bare asset
        // key or path; both render since the runtime strips folder and
        // extension via TileMapRenderSystem.GetOrLoadTexture →
        // AssetManager.GetContentRelativePath) OR a spritesheet reference (a
        // bare .sprsheet asset key or a file path to one). When a spritesheet
        // is bound, its computed cell metrics (cellWidth/height/spacing/
        // margin) drive tile source rects instead of blind uniform slicing,
        // so guttered atlases render correctly.
        RegisterWrite(
            catalog,
            "map.tileset.set",
            "Set Map Tileset",
            new[] { "mapName", "tilesetPath" },
            input => JsonSerializer.SerializeToElement(
                service.SetTilesetPath(input.Deserialize<MapTilesetPathRequest>(InputOptions) ?? new MapTilesetPathRequest()),
                OutputOptions),
            schemaDescription:
            "Sets the map's tileset binding. Pass a texture reference (a full " +
            "project-relative asset key e.g. \"kenney_pixel-platformer/Tilemap/" +
            "tilemap_packed\", or a bare filename — the runtime resolves the " +
            "full key first and falls back to the stripped filename) or a " +
            "spritesheet reference (a bare .sprsheet asset key or a path to a " +
            ".sprsheet file, e.g. \"Dungeon\" or \"Assets/Spritesheets/" +
            "Dungeon.sprsheet\"): binding a spritesheet slices tiles by its " +
            "computed cell metrics (cellWidth/cellHeight/spacing/margin) " +
            "instead of blind uniform TileSize slicing.",
            properties: new
            {
                mapName = new { type = "string" },
                tilesetPath = new { type = "string" },
            });

        // Clears the tileset binding entirely (texture or spritesheet).
        // Idempotent: an unbound map is a no-op returning the refreshed list.
        RegisterWrite(
            catalog,
            "map.tileset.clear",
            "Clear Map Tileset",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.ClearTilesetPath(input.Deserialize<MapTilesetClearRequest>(InputOptions) ?? new MapTilesetClearRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
            });

        RegisterWrite(
            catalog,
            "map.database.set",
            "Set Map Tile Database",
            new[] { "mapName", "databaseName" },
            input => JsonSerializer.SerializeToElement(
                service.SetTileDatabaseName(input.Deserialize<MapTileDatabaseRequest>(InputOptions) ?? new MapTileDatabaseRequest()),
                OutputOptions),
            schemaDescription:
            "Sets the map's tile-database reference. Use the bare database name " +
            "(e.g. \"Tiles\"): resolution strips folder/extension before matching " +
            "against the scene's databases, and the per-cell data grid is rebuilt.",
            properties: new
            {
                mapName = new { type = "string" },
                databaseName = new { type = "string" },
            });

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
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                enabled = new { type = "boolean" },
            });

        // R1 raycast geometry opt-in: marks a map as one raycast sector.
        RegisterWrite(
            catalog,
            "map.raycastGeometry.setEnabled",
            "Set Map Raycast Geometry",
            new[] { "mapName", "enabled" },
            input => JsonSerializer.SerializeToElement(
                service.SetRaycastGeometry(
                    input.Deserialize<MapSetRaycastGeometryRequest>(InputOptions) ?? new MapSetRaycastGeometryRequest()),
                OutputOptions),
            properties: new
            {
                mapName = new { type = "string" },
                enabled = new { type = "boolean" },
            });

        // R1 sector fields: world-px origin/floor/ceiling heights plus the
        // HasCeiling open-sky flag.
        RegisterWrite(
            catalog,
            "map.sector.set",
            "Set Map Sector",
            new[] { "mapName" },
            input => JsonSerializer.SerializeToElement(
                service.SetSector(input.Deserialize<MapSectorRequest>(InputOptions) ?? new MapSectorRequest()),
                OutputOptions),
            schemaDescription:
            "Writes the map's raycast sector fields. Heights are world pixels; " +
            "hasCeiling=false encodes open sky. Omitted fields keep their " +
            "current values.",
            properties: new
            {
                mapName = new { type = "string" },
                originX = new { type = "number" },
                originY = new { type = "number" },
                floorHeight = new { type = "number" },
                hasCeiling = new { type = "boolean" },
                ceilingHeight = new { type = "number" },
            });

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
            emittedEvents: new[] { EditorEventTypes.MapTileChanged },
            properties: new { tileIndex = new { type = "integer" } });

        RegisterWrite(
            catalog,
            "map.tile.size",
            "Set Tile Size",
            new[] { "tileSize" },
            input => JsonSerializer.SerializeToElement(
                service.SetTileSize(input.Deserialize<TileSizeRequest>(InputOptions) ?? new TileSizeRequest()),
                OutputOptions),
            properties: new
            {
                tileSize = new { type = "integer" },
                scale = new { type = "number" },
            });

        RegisterWrite(
            catalog,
            "map.tile.type.set",
            "Set Tile Type",
            new[] { "tileIndex", "rowId" },
            input => JsonSerializer.SerializeToElement(
                service.BindTile(
                    (input.Deserialize<TileIndexRequest>(InputOptions) ?? new TileIndexRequest()).TileIndex,
                    ReadNullableString(input, "rowId")),
                OutputOptions),
            properties: new
            {
                tileIndex = new { type = "integer" },
                rowId = new { type = "string" },
            });

        RegisterWrite(
            catalog,
            "map.tile.custom-value.set",
            "Set Tile Custom Value",
            new[] { "tileIndex", "value" },
            input => JsonSerializer.SerializeToElement(
                service.SetCustomValue(
                    input.Deserialize<TileIndexValueRequest>(InputOptions) ?? new TileIndexValueRequest()),
                OutputOptions),
            properties: new
            {
                tileIndex = new { type = "integer" },
                value = new { type = "integer" },
            });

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
            requiresEditorMode: true,
            properties: new { enabled = new { type = "boolean" } });

        RegisterWrite(
            catalog,
            "map.tile.value.set",
            "Set Tile Value",
            new[] { "x", "y", "value" },
            input => JsonSerializer.SerializeToElement(
                service.SetValue(input.Deserialize<CellValueRequest>(InputOptions) ?? new CellValueRequest()),
                OutputOptions),
            properties: new
            {
                x = new { type = "integer" },
                y = new { type = "integer" },
                value = new { type = "integer" },
            });

        // Bulk tile painting: a 2D array of raw grid values (0 = empty, the
        // same semantics as map.tile.value.set) written from the grid origin
        // (x0, y0) — bounds are validated before any write and the whole batch
        // is one undo entry (the per-cell journal, coalesced).
        RegisterWrite(
            catalog,
            "map.tile.values.set",
            "Set Tile Values",
            new[] { "rows" },
            input => JsonSerializer.SerializeToElement(
                service.SetTileValues(input.Deserialize<MapTileValuesRequest>(InputOptions) ?? new MapTileValuesRequest()),
                OutputOptions),
            properties: new
            {
                rows = new
                {
                    type = "array",
                    items = new { type = "array", items = new { type = "integer" } },
                },
                x0 = new { type = "integer" },
                y0 = new { type = "integer" },
            });

        // Bulk tile painting for the most common case: one raw grid value
        // (0 = empty) filled over a rectangle. Same undo/event semantics as
        // map.tile.values.set.
        RegisterWrite(
            catalog,
            "map.tile.rect.fill",
            "Fill Tile Rectangle",
            new[] { "x", "y", "width", "height", "value" },
            input => JsonSerializer.SerializeToElement(
                service.SetTileRectFill(input.Deserialize<MapTileRectFillRequest>(InputOptions) ?? new MapTileRectFillRequest()),
                OutputOptions),
            properties: new
            {
                x = new { type = "integer" },
                y = new { type = "integer" },
                width = new { type = "integer" },
                height = new { type = "integer" },
                value = new { type = "integer" },
            });

        // One-shot satisfaction of the whole paint gate (Tile Paint viewport
        // mode + open Tilemap tool + paint mode enabled), so the AI/test
        // workflow does not need the undocumented viewport.mode.set →
        // map.paint.mode.set ordering. The simulation-state gate term is still
        // evaluated and reported; map.paint.mode.set / viewport.mode.set keep
        // working unchanged.
        RegisterWrite(
            catalog,
            "tilemap.enablepaintmode",
            "Enable Tile Paint Mode",
            Array.Empty<string>(),
            _ => JsonSerializer.SerializeToElement(service.EnablePaintMode(), OutputOptions),
            mutatesScene: false,
            emittedEvents: new[]
            {
                EditorEventTypes.ViewportModeChanged,
                EditorEventTypes.ToolOpened,
                EditorEventTypes.MapPaintModeChanged,
                EditorEventTypes.MapTileChanged,
            },
            requiresEditorMode: true);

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
                OutputOptions),
            properties: new
            {
                x = new { type = "integer" },
                y = new { type = "integer" },
            });

        RegisterWrite(
            catalog,
            "map.tile.data.set",
            "Set Tile Cell Data",
            new[] { "x", "y" },
            input => JsonSerializer.SerializeToElement(
                service.SetCellData(input.Deserialize<CellDataRequest>(InputOptions) ?? new CellDataRequest()),
                OutputOptions),
            properties: new
            {
                x = new { type = "integer" },
                y = new { type = "integer" },
                tileType = new { type = "string" },
                hasCollider = new { type = "boolean" },
                tags = new { type = "array", items = new { type = "string" } },
                tileEventTargetId = new { type = "string" },
                tileEventComponentType = new { type = "string" },
                tileEventMethod = new { type = "string" },
            });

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
                OutputOptions),
            properties: new
            {
                tileIndex = new { type = "integer" },
                tileType = new { type = "string" },
                hasCollider = new { type = "boolean" },
                tags = new { type = "array", items = new { type = "string" } },
            });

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
            emittedEvents: new[] { EditorEventTypes.MapTileChanged },
            properties: new { tool = new { type = "string" } });

        RegisterWrite(
            catalog,
            "map.tool.brush",
            "Set Brush Size",
            new[] { "size" },
            input => JsonSerializer.SerializeToElement(
                service.SetBrushSize(RequireInt(input, "size")),
                OutputOptions),
            mutatesScene: false,
            emittedEvents: new[] { EditorEventTypes.MapTileChanged },
            properties: new { size = new { type = "integer" } });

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
        string[]? emittedEvents = null,
        object? properties = null)
        => catalog.Register(
            CreateMetadata(id, title, required, "map:read", mutatesScene: false, emittedEvents, properties: properties),
            (input, _) => execute(input));

    private static void RegisterWrite(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        Func<JsonElement, JsonElement> execute,
        bool mutatesScene = true,
        string[]? emittedEvents = null,
        bool requiresEditorMode = false,
        string? schemaDescription = null,
        object? properties = null)
        => catalog.Register(
            CreateMetadata(id, title, required, "map:write", mutatesScene, emittedEvents, requiresEditorMode, schemaDescription, properties),
            (input, _) => execute(input));

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string permission,
        bool mutatesScene,
        string[]? emittedEvents = null,
        bool requiresEditorMode = false,
        string? schemaDescription = null,
        object? properties = null)
    {
        // Full input shapes carry an optional description plus the per-property
        // shapes, mirroring the input.* command schemas (InputActionCommands).
        var schema = properties is null
            ? (schemaDescription is null
                ? JsonSerializer.SerializeToElement(new { type = "object", required })
                : JsonSerializer.SerializeToElement(new { type = "object", required, description = schemaDescription }))
            : (schemaDescription is null
                ? JsonSerializer.SerializeToElement(new { type = "object", required, properties })
                : JsonSerializer.SerializeToElement(new { type = "object", required, description = schemaDescription, properties }));

        return new(
            Id: id,
            Title: title,
            InputSchema: schema,
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents ??
                (mutatesScene ? new[] { EditorEventTypes.MapTileChanged } : Array.Empty<string>()),
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: mutatesScene,
            RequiresEditorMode: requiresEditorMode);
    }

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
