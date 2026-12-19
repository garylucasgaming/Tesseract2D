#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;

/// <summary>
/// Crystal resource node presenter. Tracks the remaining amount from the bound
/// Resources.database row.
///
/// Occupancy (doc 35 §4.2): the node owns its cell through the engine's
/// <see cref="GridFootprintOccupancyComponent"/> — a 1×1 footprint that
/// registers on the first occupancy-system update (crystal grid value +
/// collider tile row, bumping <see cref="Map.Version"/>) and unregisters on
/// depletion, restoring the snapshotted cells verbatim.
///
/// Depletion restore: the authored map does not record the terrain a crystal
/// cell replaced (the crystal tile is baked into the single grid layer), so
/// the node snapshots the walkable, buildable terrain its authored neighbors
/// share at Start and restores that base tile on depletion — per-node,
/// data-driven, no hardcoded "dirt" lookup. A node with no valid neighbor
/// falls back to the engine snapshot itself.
/// </summary>
public class CrystalNode : ScriptComponent
{
    public string DatabaseName = "Resources";
    public string FallbackRowName = "CrystalNode";

    public RtsResourceNodeDataComponent? Row => _row;
    public string RowName => _row?.DisplayName ?? _rowName;
    public int Amount => _amount;
    public int MaxAmount => _maxAmount;
    public float HarvestMultiplier => _row?.HarvestRateMultiplier ?? 1f;
    public bool IsDepleted => _depleted;
    public int GridCellX => _cellX;
    public int GridCellY => _cellY;

    private RtsResourceNodeDataComponent? _row;
    private string _rowName = string.Empty;
    private int _amount;
    private int _maxAmount;
    private bool _depleted;
    private int _cellX;
    private int _cellY;
    private SpriteComponent? _sprite;
    private TransformComponent? _transform;
    private GridFootprintOccupancyComponent? _footprint;
    private int _baseTileValue = -1;
    private DataComponent? _baseTileData;
    private bool _pendingBaseRestore;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        var scene = gameObject?.ContextScene;
        RtsRuntime.Ensure(scene);
        _sprite = gameObject?.GetComponent<SpriteComponent>();
        _transform = gameObject?.GetComponent<TransformComponent>();
        var slot = gameObject?.GetComponent<DataLinkComponent>();
        var rowName = string.IsNullOrWhiteSpace(slot?.RowName) ? FallbackRowName : slot!.RowName;
        _row = slot?.GetRow<RtsResourceNodeDataComponent>() ?? RtsRuntimeUtil.FindRow(scene, DatabaseName, rowName) as RtsResourceNodeDataComponent;
        _rowName = _row?.DisplayName ?? rowName;
        _maxAmount = Math.Max(1, _row?.Amount ?? 100);
        _amount = _maxAmount;

        if (_row != null && _sprite != null)
        {
            if (!string.IsNullOrWhiteSpace(_row.SpriteSheet) && _sprite.SpriteSheetPath != _row.SpriteSheet)
                _sprite.SpriteSheetPath = _row.SpriteSheet;
            if (_sprite.SliceIndex != _row.SpriteSlice)
                _sprite.SliceIndex = _row.SpriteSlice;
            _sprite.Colour = RtsRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
        }

        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map != null && _transform != null)
        {
            var cell = RtsRuntimeUtil.WorldToCell(map, _transform.WorldPosition);
            _cellX = cell.X;
            _cellY = cell.Y;
        }

        EnsureFootprint();
        SnapshotBaseTerrain(map);
    }

    // ------------------------------------------------------------------
    // Footprint occupancy (doc 35 §4.2)
    // ------------------------------------------------------------------

    /// <summary>
    /// The crystal is the occupier of its cell: a 1×1 footprint anchored at
    /// the node's cell, registered by the engine system (idempotent against
    /// the authored crystal tile — the snapshot still records the cell state
    /// verbatim for the unregister restore).
    /// </summary>
    private void EnsureFootprint()
    {
        if (gameObject == null || _cellX < 0) return;
        if (_footprint == null)
        {
            _footprint = gameObject.GetComponent<GridFootprintOccupancyComponent>();
            if (_footprint == null)
            {
                _footprint = gameObject.AddComponent<GridFootprintOccupancyComponent>();
                _footprint.OccupiedTileValue = RtsRuntime.CrystalTile;
                _footprint.OccupiedTileDataDatabase = "TerrainTiles";
                _footprint.OccupiedTileDataName = "crystal";
            }
        }

        _footprint.Width = 1;
        _footprint.Height = 1;
        _footprint.UseExplicitOrigin = true;
        _footprint.OriginCellX = _cellX;
        _footprint.OriginCellY = _cellY;
        _footprint.AutoRegister = true;
    }

    /// <summary>
    /// Records the depletion base terrain from the authored map data: the most
    /// common walkable, buildable, non-blocking neighbor tile around the node.
    /// Authored maps bake the crystal into the single grid layer, so the
    /// pre-resource tile is not stored anywhere; the shared surrounding
    /// terrain is the closest data-driven equivalent.
    /// </summary>
    private void SnapshotBaseTerrain(Map? map)
    {
        if (map == null || _cellX < 0 || _cellY < 0 ||
            _cellX >= map.Width || _cellY >= map.Height)
            return;

        var counts = new Dictionary<int, int>();
        var rows = new Dictionary<int, DataComponent?>();
        foreach (var (nx, ny) in new[] { (_cellX - 1, _cellY), (_cellX + 1, _cellY), (_cellX, _cellY - 1), (_cellX, _cellY + 1) })
        {
            if (nx < 0 || ny < 0 || nx >= map.Width || ny >= map.Height) continue;
            if (map.IsCellColliderSolid(nx, ny)) continue;
            if (map.TileDataGrid[nx, ny] is not TileDataComponent tile || tile.Tags == null ||
                tile.Tags.Contains("water") || tile.Tags.Contains("rock") ||
                tile.Tags.Contains("resource") || tile.Tags.Contains("building"))
                continue;
            var value = map.GetGridValue(nx, ny);
            counts[value] = counts.GetValueOrDefault(value) + 1;
            rows.TryAdd(value, tile);
        }

        if (counts.Count == 0) return;

        var bestValue = int.MaxValue;
        var bestCount = 0;
        foreach (var (value, count) in counts)
        {
            if (count > bestCount || (count == bestCount && value < bestValue))
            {
                bestValue = value;
                bestCount = count;
            }
        }
        if (bestValue == int.MaxValue) return;

        _baseTileValue = bestValue;
        _baseTileData = rows.TryGetValue(bestValue, out var row) ? row : null;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true || !_depleted || !_pendingBaseRestore) return;
        // The unregister (crystal-cell restore) runs deferred in the
        // occupancy system band; the base-terrain write must land AFTER it so
        // the restore cannot overwrite the depleted tile.
        if (_footprint is { IsRegistered: true }) return;
        _pendingBaseRestore = false;
        ApplyBaseRestore();
    }

    private void ApplyBaseRestore()
    {
        var scene = gameObject?.ContextScene;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null || _baseTileValue < 0 || _cellX < 0 || _cellY < 0 ||
            _cellX >= map.Width || _cellY >= map.Height)
            return;

        map.SetGridValue(_cellX, _cellY, _baseTileValue);
        if (_baseTileData != null)
            map.SetTileData(_cellX, _cellY, _baseTileData);
    }

    public int TakeAmount(int requested)
    {
        if (_depleted || requested <= 0) return 0;
        var taken = Math.Min(_amount, requested);
        _amount -= taken;
        if (_amount <= 0)
            Deplete();
        return taken;
    }

    private void Deplete()
    {
        if (_depleted) return;
        _depleted = true;
        _amount = 0;

        // Release the occupancy: the engine footprint component restores the
        // snapshotted cells verbatim on its next update (undoes any runtime
        // occupancy writes); the base-terrain restore follows in Update once
        // that unregister has executed.
        if (_footprint != null)
        {
            _footprint.AutoRegister = false;
            _footprint.RequestUnregister();
            _footprint.isEnabled = false;
            _pendingBaseRestore = true;
        }
        else
        {
            ApplyBaseRestore();
        }

        if (_sprite != null)
            _sprite.Colour = new Vector3(60f, 70f, 85f);
        if (_transform != null)
            _transform.ScaleX = _transform.ScaleY = 0f;
    }
}
