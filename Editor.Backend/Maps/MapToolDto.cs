namespace Editor.Backend.Maps;

/// <summary>
/// React-safe descriptions of a live tilemap. A Map, its Grid, and any tile
/// DataComponent row stay inside the backend; only immutable values cross the
/// command boundary.
/// </summary>
public sealed record MapListDto(
    string ActiveMapName,
    IReadOnlyList<MapSummaryDto> Maps,
    TilePickerDto Picker);

public sealed record MapSummaryDto(
    string Name,
    int Width,
    int Height,
    int TileSize,
    string TexturePath,
    string DatabaseName,
    bool Active);

public sealed record MapSelectionDto(
    string MapName,
    int GridWidth,
    int GridHeight,
    int TileSize,
    string TexturePath,
    string DatabaseName,
    TilePickerDto Picker);

/// <summary>
/// Everything the tile picker needs to slice a PNG and bind spritesheet cells to
/// tile-database rows. "Values" maps spritesheet tile index to the custom integer
/// stored in each map cell, matching Map.TileProperties. "TypeBindings" maps a
/// spritesheet tile index to the tile-database row already assigned by the map.
/// "TextureDataUrl" is a
/// CSP-safe image source built from the same PNG so the webview can display the sheet.
/// </summary>
public sealed record TilePickerDto(
    string MapName,
    string TexturePath,
    int TileSize,
    double Scale,
    int CellPixels,
    int GridWidth,
    int GridHeight,
    int CellCount,
    int TextureWidth,
    int TextureHeight,
    string TextureDataUrl,
    string DatabaseName,
    IReadOnlyList<string> RowIds,
    IReadOnlyList<string> RowNames,
    IReadOnlyDictionary<int, int> Values,
    IReadOnlyDictionary<int, string> TypeBindings,
    int? SelectedTileIndex,
    string? SelectedRowId,
    bool PaintMode);

public sealed record MapTilePaintDto(
    string MapName,
    int X,
    int Y,
    string RowId,
    int Value);

public sealed record MapTileValueDto(
    string MapName,
    int X,
    int Y,
    int Value);
