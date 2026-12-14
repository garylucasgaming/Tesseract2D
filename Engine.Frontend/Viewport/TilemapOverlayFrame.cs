using Engine.Core.Gameplay;
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Viewport;

/// <summary>
/// One scene map as the grid overlay sees it. Built from picker payloads by the
/// paint router; the overlay never reads scene objects or engine Maps.
/// </summary>
public sealed record TilemapOverlayMapInfo(
    string Name,
    float OriginX,
    float OriginY,
    int Columns,
    int Rows,
    int TileSize,
    MapGridType GridType,
    bool Active,
    bool Visible);

/// <summary>
/// Event-derived overlay data the router publishes on MapTileChanged /
/// MapPaintModeChanged. Geometry fields mirror what the paint controller was
/// configured with; <c>GridValues</c> is the edit target's flattened row-major
/// grid (null above the backend's cell cap) and drives dual-grid ghost
/// resolution.
/// </summary>
public sealed record TilemapOverlaySnapshot(
    bool EraseActive,
    MapGridType GridType,
    int Columns,
    int Rows,
    int TileSize,
    double OriginX,
    double OriginY,
    int? SelectedTileIndex,
    int? SelectedTileValue,
    string? TileSetPath,
    int TextureWidth,
    IReadOnlyList<int>? GridValues,
    IReadOnlyList<TilemapOverlayMapInfo> Maps,
    // Phase 3b tool state (defaults keep legacy payloads on the brush).
    MapViewportTool Tool = MapViewportTool.Brush,
    int BrushSize = 1,
    // Optional spritesheet binding of the tileset (picker spr* metrics).
    // Unbound (default) keeps the legacy uniform TileSize slicing.
    TileSheetMetrics SprSheet = default)
{
    public static TilemapOverlaySnapshot Empty { get; } = new(
        false,
        MapGridType.Square,
        0,
        0,
        32,
        0,
        0,
        null,
        null,
        null,
        0,
        null,
        Array.Empty<TilemapOverlayMapInfo>());
}

/// <summary>
/// Per-frame overlay input composed by <c>FrontendGame</c> from the overlay
/// snapshot, the paint controller (geometry + hover) and the flash registry.
/// <see cref="PaintMode"/> gates the whole overlay; the renderer additionally
/// requires the Tile Paint tool mode and editor (non-play) mode.
/// </summary>
public sealed record TilemapOverlayFrame(
    bool PaintMode,
    bool EraseActive,
    MapGridType GridType,
    int Columns,
    int Rows,
    int TileSize,
    double OriginX,
    double OriginY,
    int? SelectedTileIndex,
    int? SelectedTileValue,
    string? TileSetPath,
    int SheetColumns,
    IReadOnlyList<int>? GridValues,
    IReadOnlyList<TilemapOverlayMapInfo> Maps,
    Vector2 HoverWorld,
    bool HasHover,
    MapCell? FlashCell,
    float FlashAgeSeconds,
    // Phase 3b painting UX (defaults keep old frame constructors on the brush).
    MapViewportTool Tool = MapViewportTool.Brush,
    int BrushSize = 1,
    MapCellRect? PreviewRect = null,
    IReadOnlyList<MapCell>? PreviewCells = null,
    // Optional spritesheet binding of the tileset; unbound keeps the legacy
    // uniform TileSize slicing in the ghost overlay.
    TileSheetMetrics SprSheet = default);
