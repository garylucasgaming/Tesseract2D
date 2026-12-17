using Engine.Core.ECS.Components;

namespace Engine.Core.GamePlay
{
    /// <summary>
    /// Runtime-only procedural tile source for a <see cref="Map"/>: supplies
    /// grid values and per-cell tile data for a requested z slice instead of
    /// the map's serialized 2D grid. Engine stores the reference and forwards
    /// cell queries; the source owns its own content and invalidation.
    /// </summary>
    public interface ITileMapSource
    {
        int GetGridValue(int x, int y, int slice);
        DataComponent? GetTileData(int x, int y, int slice);
    }
}
