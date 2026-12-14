using Editor.Backend.Commands;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;

namespace Editor.Backend.Maps;

/// <summary>
/// One cell's before/after state, captured at the FIRST write within a stroke
/// (repeat writes within the same stroke only refresh the "after" side).
/// </summary>
public readonly record struct MapCellEdit(
    int X,
    int Y,
    int OldValue,
    int NewValue,
    DataComponent? OldData,
    DataComponent? NewData);

/// <summary>
/// Undo/redo for one coalesced tilemap paint stroke. The snapshot is a
/// per-cell journal of the edit target's tile ids and per-cell
/// <c>DataComponent</c> values for exactly the touched cells — never a full
/// grid copy. Lives Editor.Backend-side so <c>Engine.Core</c> stays
/// editor-decoupled; it only writes through the Map's public surface.
/// </summary>
public sealed class MapTileEditUndoAction : IUndoAction
{
    private readonly Map _map;
    private readonly IReadOnlyList<MapCellEdit> _edits;

    public MapTileEditUndoAction(Map map, IReadOnlyList<MapCellEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(edits);
        _map = map;
        _edits = edits;
    }

    /// <summary>Test/save seam: the map this action edits (sidecar save on undo/redo).</summary>
    internal Map TargetMap => _map;

    public void Undo()
    {
        // Reverse order so overlapping edits restore correctly.
        for (var index = _edits.Count - 1; index >= 0; index--)
        {
            var edit = _edits[index];
            Apply(edit.X, edit.Y, edit.OldValue, edit.OldData);
        }
    }

    public void Redo()
    {
        foreach (var edit in _edits)
        {
            Apply(edit.X, edit.Y, edit.NewValue, edit.NewData);
        }
    }

    private void Apply(int x, int y, int value, DataComponent? data)
    {
        if (x < 0 || x >= _map.Width || y < 0 || y >= _map.Height)
            return;

        _map.SetGridValue(x, y, value);
        SetCellData(_map, x, y, data);
    }

    /// <summary>
    /// Direct <c>TileDataGrid</c> write with dimension guarding. Not
    /// <c>Map.SetTileData</c>, which silently drops writes when the tile
    /// database is not resolved — undo/redo must be exact either way.
    /// </summary>
    internal static void SetCellData(Map map, int x, int y, DataComponent? data)
    {
        var grid = map.TileDataGrid;
        if (grid is null
            || grid.GetLength(0) != map.Width
            || grid.GetLength(1) != map.Height)
        {
            return;
        }

        grid[x, y] = data;

        // Phase 6b: the collider system derives its solid mask from per-cell
        // data, so every editor cell-data write marks the cell data-dirty
        // (engine-side queue; the same seam runtime writes use via
        // Map.SetTileData).
        map.MarkCellDataDirty(x, y);
    }
}
