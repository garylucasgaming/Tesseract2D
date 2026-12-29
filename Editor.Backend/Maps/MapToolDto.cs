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
    bool Active,
    bool Visible = true,
    int LayerOrder = 0,
    // Projection/picking model of the map ("Square", "DualGrid", "Isometric").
    string GridType = "Square",
    // Phase 6b map-level collision gate consumed by the runtime tilemap
    // collider system. Legacy payloads without this field stay enabled.
    bool CollisionEnabled = true,
    // Raycast sector fields (R1): origin in world px, world-px floor/ceiling
    // heights (HasCeiling=false encodes open sky).
    double OriginX = 0,
    double OriginY = 0,
    bool IsRaycastGeometry = false,
    double FloorHeight = 0,
    bool HasCeiling = false,
    double CeilingHeight = 32);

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
    bool PaintMode,
    // World-space origin of the edit target's cell (0,0); the native paint router
    // uses it to keep viewport picking aligned with offset maps.
    double OriginX = 0,
    double OriginY = 0,
    // Projection/picking model of the edit target ("Square", "DualGrid",
    // "Isometric"); the native paint router uses it to pick with the right
    // grid math. Legacy payloads without this field stay Square.
    string GridType = "Square",
    // Phase 3a viewport grid overlay payload: every scene map with name, origin,
    // bounds, projection and visibility flags so the overlay never reaches into
    // scene objects. Null in legacy payloads.
    IReadOnlyList<TileMapOverlayMapDto>? VisibleMaps = null,
    // Flattened row-major grid values of the edit target (value ≠ 0 = filled),
    // used by the overlay's dual-grid ghost resolution. Null above the
    // MapToolService cell cap to bound payload size.
    int[]? GridValues = null,
    // Phase 3b eraser: set while the eraser viewport tool is active; the
    // overlay dims the hover ghost and draws the erase indication.
    bool EraseActive = false,
    // Phase 3b viewport tool state (name of MapViewportTool, e.g. "Brush").
    string Tool = "Brush",
    // Phase 3b brush footprint size (1–4).
    int BrushSize = 1,
    // Phase 3c tag palette: registered tag names from the tile database, the
    // autocomplete source for the per-cell tags editor. Null in legacy payloads.
    IReadOnlyList<string>? TagPalette = null,
    // Phase 3c selected row defaults (TileDataComponent fields of the row bound
    // to SelectedTileIndex); null when no row is selected or it is not a
    // TileDataComponent row.
    TileRowDataDto? SelectedRowData = null,
    // Tileset-slicing warnings: emitted when tileSize does not slice the
    // tileset texture cleanly (trailing partial rows/columns are dropped by
    // the renderer, and oversized sizes slice nothing), or when a bound
    // spritesheet's metrics conflict with the map tile size. Null in legacy
    // payloads or when the texture dimensions are unavailable.
    IReadOnlyList<string>? Warnings = null,
    // Optional spritesheet binding of the tileset: the project-relative
    // .sprsheet path plus its effective cell metrics. Null/zero defaults are
    // the legacy uniform TileSize slicing; legacy payloads without these
    // fields stay uniform.
    string? SprSheetPath = null,
    int SprCellWidth = 0,
    int SprCellHeight = 0,
    int SprSpacing = 0,
    int SprMargin = 0,
    // Raycast sector fields (R1) for the active edit target; legacy payloads
    // without these fields stay non-raycast with floor 0 and no ceiling.
    bool IsRaycastGeometry = false,
    double FloorHeight = 0,
    bool HasCeiling = false,
    double CeilingHeight = 32);

/// <summary>Per-tile-type default data of the row bound to the selected tile index.</summary>
public sealed record TileRowDataDto(
    string TileType,
    bool HasCollider,
    IReadOnlyList<string> Tags);

/// <summary>Undo/redo command output: whether an entry ran plus the refreshed picker (grid state after the operation).</summary>
public sealed record MapUndoDto(bool Undone, TilePickerDto Picker);

/// <summary>One scene map as the native grid overlay sees it (name/origin/bounds/projection).</summary>
public sealed record TileMapOverlayMapDto(
    string Name,
    double OriginX,
    double OriginY,
    int Width,
    int Height,
    int TileSize,
    string GridType,
    bool Active,
    bool Visible);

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

/// <summary>Bulk tile write output: the map that was written and how many cells actually changed (unchanged cells are no-ops).</summary>
public sealed record MapTileBulkWriteDto(
    string MapName,
    int Changed);

/// <summary>
/// Phase 3c: one painted cell's editable data plus the resolved tile index and
/// the tile database's tag palette (autocomplete source). "TileType" is the
/// TileDataComponent enum name, empty when the cell holds other row data.
/// </summary>
public sealed record MapCellDataDto(
    string MapName,
    int X,
    int Y,
    bool HasData,
    int Value,
    int TileIndex,
    string? RowId,
    string? DisplayName,
    string TileType,
    bool HasCollider,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> TagPalette,
    // Phase 6b tile GameEvent (the serialized target key plus the event's
    // component/method halves; empty strings = unset). Legacy payloads without
    // these fields stay empty.
    string TileEventTargetId = "",
    string TileEventComponentType = "",
    string TileEventMethod = "");
