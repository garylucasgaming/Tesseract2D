using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;

namespace Editor.Backend.Maps;

/// <summary>
/// Registers the nine approved map commands. Tile size/value state lives in the active
/// scene's Map; picker selection and paint mode are held by MapToolService and every
/// result is a DTO. No Map, Grid, or DataComponent instance crosses the boundary.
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
        ViewportToolModeService viewportModes)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(viewportModes);

        var service = new MapToolService(session, tools, viewportModes);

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
            "map.tile.paint",
            "Paint Tile",
            new[] { "x", "y" },
            input => JsonSerializer.SerializeToElement(
                service.Paint(input.Deserialize<CellRequest>(InputOptions) ?? new CellRequest()),
                OutputOptions));

        RegisterWrite(
            catalog,
            "map.tile.value.set",
            "Set Tile Value",
            new[] { "x", "y", "value" },
            input => JsonSerializer.SerializeToElement(
                service.SetValue(input.Deserialize<CellValueRequest>(InputOptions) ?? new CellValueRequest()),
                OutputOptions));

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

}
