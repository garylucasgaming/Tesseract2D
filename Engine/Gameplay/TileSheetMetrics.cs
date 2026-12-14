namespace Engine.Core.Gameplay;

/// <summary>
/// Effective cell metrics of an optional spritesheet binding on a Map (the
/// Map.SprSheet* fields, serialized on MapDataDto). When bound (CellWidth and
/// CellHeight positive), tile source rects derive from the sheet's computed
/// cell grid (cellWidth/cellHeight/spacing/margin over the texture) instead of
/// blind uniform TileSize slicing, so guttered atlases (e.g. 18px art + 1px
/// spacing) render correctly. The default value is the legacy uniform-slicing
/// behavior, so maps without a binding render exactly as before.
/// </summary>
public readonly record struct TileSheetMetrics(int CellWidth, int CellHeight, int Spacing, int Margin)
{
    /// <summary>Unbound metrics: legacy uniform TileSize slicing.</summary>
    public static TileSheetMetrics None => default;

    /// <summary>True when a spritesheet binding is present (cell dimensions positive).</summary>
    public bool IsSpritesheet => CellWidth > 0 && CellHeight > 0;
}
