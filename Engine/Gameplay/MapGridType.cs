namespace Engine.Core.Gameplay;

/// <summary>
/// Projection/picking model of a tilemap grid. Persisted per map in
/// <c>TileMapSerializer</c>; absent/legacy YAML values mean <see cref="Square"/>.
/// </summary>
public enum MapGridType
{
    /// <summary>Axis-aligned square lattice (legacy default behavior).</summary>
    Square = 0,

    /// <summary>
    /// Display tiles offset by half a tile; each display tile is resolved from
    /// the 4 surrounding logical cells via the 16-slot dual tileset layout.
    /// </summary>
    DualGrid = 1,

    /// <summary>
    /// 2:1 diamond projection: screenX = (x−y)·w/2, screenY = (x+y)·h/2.
    /// Requires diamond-authored (2:1) tilesheets.
    /// </summary>
    Isometric = 2,
}
