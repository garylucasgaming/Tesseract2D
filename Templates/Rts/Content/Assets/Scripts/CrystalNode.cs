#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;

/// <summary>
/// Crystal resource node presenter. Tracks the remaining amount from the
/// bound Resources.database row and, on depletion, clears the cell's collider
/// tile through <see cref="Map.SetTileData"/> + <see cref="Map.SetGridValue"/>
/// so the living navigation grid rebuilds and units can walk through.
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

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        var scene = gameObject?.ContextScene;
        RtsRuntime.EnsureScene(scene);
        _sprite = gameObject?.GetComponent<SpriteComponent>();
        _transform = gameObject?.GetComponent<TransformComponent>();
        var slot = gameObject?.GetComponent<RtsDataRowSlotComponent>();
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

        var scene = gameObject?.ContextScene;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map != null && _cellX >= 0 && _cellY >= 0 && _cellX < map.Width && _cellY < map.Height)
        {
            var dirt = RtsRuntimeUtil.FindRow(scene, "TerrainTiles", "dirt") as TileDataComponent;
            map.SetGridValue(_cellX, _cellY, RtsRuntime.DirtTile);
            if (dirt != null)
                map.SetTileData(_cellX, _cellY, (DataComponent)dirt.Clone());
        }

        if (_sprite != null)
            _sprite.Colour = new Vector3(60f, 70f, 85f);
        if (_transform != null)
            _transform.ScaleX = _transform.ScaleY = 0f;
    }
}
