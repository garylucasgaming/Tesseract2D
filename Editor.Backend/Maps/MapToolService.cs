using Editor.Backend.Commands;
using Editor.Backend.Scenes;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;

namespace Editor.Backend.Maps;

/// <summary>
/// Backend state for the React tile picker. Tile identity/value state stays in the
/// live Map; every result is a DTO and no Map, Grid, or DataComponent crosses the
/// command boundary.
/// </summary>
internal sealed class MapToolService
{
    private const string PngDataUrlPrefix = "data:image/png;base64,";
    private const int MinTileValue = -9999;
    private const int MaxTileValue = 9999;

    private readonly EditorSceneSession _session;
    private readonly ToolSession _tools;
    private readonly ViewportToolModeService _modes;
    private double _scale = 1;
    private int? _selectedTileIndex;
    private string? _selectedRowId;
    private bool _requestedPaintMode;

    public MapToolService(EditorSceneSession session, ToolSession tools, ViewportToolModeService modes)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(modes);

        _session = session;
        _tools = tools;
        _modes = modes;
    }

    /// <summary>
    /// The non-requested gate terms: Tile Paint is the active viewport tool, the
    /// Tilemap window is open, and the simulation is not playing. Enabling paint
    /// requires these terms up front; disabling is always accepted.
    /// </summary>
    private bool GateTermsSatisfied
        => string.Equals(_modes.Mode, ViewportToolModes.TilePaint, StringComparison.Ordinal)
           && _tools.IsOpen(BuiltInToolIds.Tilemap)
           && !string.Equals(_session.SimulationMode, SimulationModes.Playing, StringComparison.Ordinal);

    /// <summary>
    /// A paint request is effective only while its gate terms remain satisfied.
    /// </summary>
    public bool EffectivePaintMode => _requestedPaintMode && GateTermsSatisfied;

    internal bool ResetPaintMode()
    {
        if (!_requestedPaintMode)
            return false;

        _requestedPaintMode = false;
        return true;
    }

    public MapListDto List()
    {
        var scene = _session.RequireActiveScene();
        var active = scene.ActiveMap;
        var maps = scene.SceneMaps
            .Select(map => new MapSummaryDto(
                map.MapName,
                map.Width,
                map.Height,
                map.TileSize,
                map.TileSetPath,
                map.TileDatabaseName,
                ReferenceEquals(map, active)))
            .ToArray();

        return new MapListDto(active.MapName, maps, Picker(active));
    }

    public MapSelectionDto Select(string mapName)
    {
        var scene = _session.RequireActiveScene();
        var index = FindIndex(scene, mapName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown map '{mapName}'.");
        }

        scene.ActiveMapIndex = index;
        var map = scene.ActiveMap;
        return new MapSelectionDto(
            map.MapName,
            map.Width,
            map.Height,
            map.TileSize,
            map.TileSetPath,
            map.TileDatabaseName,
            Picker(map));
    }

    public TilePickerDto SetTileSize(TileSizeRequest request)
    {
        if (request.TileSize <= 0)
        {
            throw new ArgumentException("'tileSize' must be greater than zero.", nameof(request.TileSize));
        }

        if (request.Scale <= 0)
        {
            throw new ArgumentException("'scale' must be greater than zero.", nameof(request.Scale));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        map.TileSize = request.TileSize;
        _scale = request.Scale;
        return Picker(map);
    }

    public TilePickerDto BindTile(int tileIndex, string? rowId)
    {
        if (tileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(tileIndex));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        if (string.IsNullOrWhiteSpace(rowId))
        {
            map.TileIndexDataDictionary.Remove(tileIndex);
            map.RebuildTileDataGrid();
            _selectedTileIndex = tileIndex;
            _selectedRowId = null;
            return Picker(map);
        }

        var row = RequireRow(map, rowId);
        map.TileIndexDataDictionary[tileIndex] = row;
        map.RebuildTileDataGrid();
        _selectedTileIndex = tileIndex;
        _selectedRowId = row.AssetID.ToString("D");
        return Picker(map);
    }

    public TilePickerDto SelectTile(int tileIndex)
    {
        if (tileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(tileIndex));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        _selectedTileIndex = tileIndex;
        _selectedRowId = TypeBindings(map, ResolveRows(map)).TryGetValue(tileIndex, out var rowId)
            ? rowId
            : null;
        return Picker(map);
    }

    public TilePickerDto SetCustomValue(TileIndexValueRequest request)
    {
        if (request.TileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(request.TileIndex));
        }

        if (request.Value < MinTileValue || request.Value > MaxTileValue)
        {
            throw new ArgumentException(
                $"'value' must be between {MinTileValue} and {MaxTileValue}.",
                nameof(request.Value));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        map.TileProperties[request.TileIndex] = request.Value;
        _selectedTileIndex = request.TileIndex;
        return Picker(map);
    }

    public TilePickerDto SetPaintMode(bool enabled)
    {
        if (enabled && !GateTermsSatisfied)
        {
            throw new CommandBlockedException(
                "Tile painting requires Tile Paint mode, an open Tilemap tool, and an editor simulation state.");
        }

        var map = _session.RequireActiveScene().ActiveMap;
        _requestedPaintMode = enabled;
        return Picker(map);
    }

    public MapTilePaintDto Paint(CellRequest request)
    {
        RequireEffectivePaintMode();
        var map = _session.RequireActiveScene().ActiveMap;
        RequireCell(map, request.X, request.Y);

        if (_selectedTileIndex is null || string.IsNullOrWhiteSpace(_selectedRowId))
        {
            throw new InvalidOperationException("No tile row is selected. Choose a row from the tile database first.");
        }

        var row = RequireRow(map, _selectedRowId!);
        var value = map.GetCustomValueForTile(_selectedTileIndex.Value);
        map.SetGridValue(request.X, request.Y, value);
        map.SetTileData(request.X, request.Y, (DataComponent)row.Clone());

        return new MapTilePaintDto(
            map.MapName,
            request.X,
            request.Y,
            row.AssetID.ToString("D"),
            value);
    }

    public MapTileValueDto SetValue(CellValueRequest request)
    {
        RequireEffectivePaintMode();
        var map = _session.RequireActiveScene().ActiveMap;
        RequireCell(map, request.X, request.Y);
        map.SetGridValue(request.X, request.Y, request.Value);

        return new MapTileValueDto(map.MapName, request.X, request.Y, request.Value);
    }

    private void RequireEffectivePaintMode()
    {
        if (EffectivePaintMode)
            return;

        throw new CommandBlockedException(
            "Tile painting requires Tile Paint mode, an open Tilemap tool, and an editor simulation state.");
    }

    private TilePickerDto Picker(Map map)
    {
        var (textureWidth, textureHeight, textureDataUrl) = ReadPngImage(map);
        var rows = ResolveRows(map);

        return new TilePickerDto(
            map.MapName,
            map.TileSetPath,
            map.TileSize,
            _scale,
            (int)Math.Round(map.TileSize * _scale),
            map.Width,
            map.Height,
            map.Width * map.Height,
            textureWidth,
            textureHeight,
            textureDataUrl,
            map.TileDatabaseName,
            rows.Select(row => row.AssetID.ToString("D")).ToArray(),
            rows.Select(row => row.DisplayName).ToArray(),
            new Dictionary<int, int>(map.TileProperties),
            TypeBindings(map, rows),
            _selectedTileIndex,
            _selectedRowId,
            EffectivePaintMode);
    }

    private static DataComponent[] ResolveRows(Map map)
        => map.TileDatabase?.ComponentDatabase.Values
               .OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
               .ThenBy(row => row.AssetID.ToString("D"), StringComparer.Ordinal)
               .ToArray()
           ?? Array.Empty<DataComponent>();

    private static Dictionary<int, string> TypeBindings(Map map, IReadOnlyList<DataComponent> rows)
    {
        var bindings = new Dictionary<int, string>();
        foreach (var (tileIndex, component) in map.TileIndexDataDictionary)
        {
            if (component is null)
            {
                continue;
            }

            var match = rows.FirstOrDefault(row => row.AssetID == component.AssetID)
                        ?? rows.FirstOrDefault(row => string.Equals(
                            row.DisplayName,
                            component.DisplayName,
                            StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                bindings[tileIndex] = match.AssetID.ToString("D");
            }
        }

        return bindings;
    }

    /// <summary>
    /// Reads the PNG once from the project content path and returns both IHDR
    /// dimensions and a CSP-safe data URL. The webview cannot resolve a
    /// content-relative filesystem path, so the picker renders this byte source
    /// directly; empty values mean the image is not available or is not a PNG.
    /// </summary>
    private static (int Width, int Height, string DataUrl) ReadPngImage(Map map)
    {
        if (string.IsNullOrWhiteSpace(map.TileSetPath))
            return (0, 0, string.Empty);

        try
        {
            var contentPath = map.ContextScene?.Context.ContentPath ?? string.Empty;
            var fullPath = Path.IsPathRooted(map.TileSetPath)
                ? map.TileSetPath
                : Path.GetFullPath(Path.Combine(contentPath, map.TileSetPath));
            if (!File.Exists(fullPath))
                return (0, 0, string.Empty);

            var bytes = File.ReadAllBytes(fullPath);
            if (bytes.Length < 24 ||
                bytes[0] != 0x89 || bytes[1] != (byte)'P' || bytes[2] != (byte)'N' || bytes[3] != (byte)'G' ||
                bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
            {
                return (0, 0, string.Empty);
            }

            var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return (width, height, PngDataUrlPrefix + Convert.ToBase64String(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (0, 0, string.Empty);
        }
    }

    private static DataComponent RequireRow(Map map, string rowId)
    {
        var database = map.TileDatabase
                       ?? throw new InvalidOperationException(
                           $"Map '{map.MapName}' has no resolved tile database '{map.TileDatabaseName}'.");

        if (!Guid.TryParse(rowId, out var id))
        {
            throw new InvalidOperationException($"Invalid tile row id '{rowId}'.");
        }

        return database.GetComponent(id)
               ?? throw new InvalidOperationException($"Unknown tile row id '{rowId}'.");
    }

    private static void RequireCell(Map map, int x, int y)
    {
        if (x < 0 || x >= map.Width || y < 0 || y >= map.Height)
        {
            throw new InvalidOperationException(
                $"Cell ({x}, {y}) is outside map bounds {map.Width}x{map.Height}.");
        }
    }

    private static int FindIndex(GameScene scene, string mapName)
    {
        for (var index = 0; index < scene.SceneMaps.Count; index++)
        {
            if (string.Equals(
                    scene.SceneMaps[index].MapName,
                    mapName,
                    StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }
}

internal sealed class TileSizeRequest
{
    public int TileSize { get; set; }
    public double Scale { get; set; } = 1;
}

internal sealed class TileIndexRequest
{
    public int TileIndex { get; set; }
}

internal sealed class TileIndexValueRequest
{
    public int TileIndex { get; set; }
    public int Value { get; set; }
}

internal sealed class PaintModeRequest
{
    public bool Enabled { get; set; }
}

internal sealed class CellRequest
{
    public int X { get; set; }
    public int Y { get; set; }
}

internal sealed class CellValueRequest
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Value { get; set; }
}
