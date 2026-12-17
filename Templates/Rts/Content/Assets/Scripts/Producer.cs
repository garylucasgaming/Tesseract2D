#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;

/// <summary>
/// Building presenter + production queue + construction-site logic. Bound to a
/// Buildings.database row via <see cref="RtsDataRowSlotComponent"/>; spawns
/// trained units from prefabs and finishes construction by painting the
/// footprint collider tiles (Map.SetTileData) so the nav grid rebuilds.
/// </summary>
public class Producer : ScriptComponent
{
    public string DatabaseName = "Buildings";
    public string FallbackRowName = "CommandCenter";
    public bool IsConstructionSite = false;
    public int PlacementCellX = -1;
    public int PlacementCellY = -1;

    public RtsBuildingDataComponent? Row => _row;
    public string RowName => _row?.DisplayName ?? _rowName;
    public string DisplayName => _row?.DisplayName ?? _rowName;
    public string Faction => _faction;
    public bool IsPlayer => string.Equals(_faction, "Blue", StringComparison.OrdinalIgnoreCase);
    public int Hp => _hp;
    public int MaxHp => _maxHp;
    public bool IsDestroyed => _destroyed;
    public bool IsSelected => _selected;
    public int FootprintW => _row?.FootprintW ?? 3;
    public int FootprintH => _row?.FootprintH ?? 3;
    public bool IsDeposit => _row?.IsDeposit ?? false;
    public bool IsVictoryTarget => _row?.IsVictoryTarget ?? false;
    public IReadOnlyList<string> Produces => _row?.Produces ?? (IReadOnlyList<string>)Array.Empty<string>();
    public IReadOnlyList<string> Queue => _queue;
    public int QueueCount => _queue.Count;
    public float TrainProgress => _trainProgress;
    public string? TrainingUnit => _queue.Count > 0 ? _queue[0] : null;
    public bool UnderConstruction
    {
        get
        {
            EnsureInitialized();
            return _underConstruction;
        }
    }
    public float BuildProgress => _buildProgress;
    public float BuildTime => _row?.BuildTime ?? 0f;
    public float BuildRatio => BuildTime <= 0f ? 0f : Math.Clamp(_buildProgress / BuildTime, 0f, 1f);
    public int IconsSlice => _row?.IconSlice ?? 0;
    public string IconSheet => _row?.IconSheet ?? "buildings";
    public float TintR => _row?.TintR ?? 1f;
    public float TintG => _row?.TintG ?? 1f;
    public float TintB => _row?.TintB ?? 1f;
    public int ConstructionCompletions { get; private set; }

    private RtsBuildingDataComponent? _row;
    private string _rowName = string.Empty;
    private string _faction = "Blue";
    private int _hp;
    private int _maxHp;
    private bool _destroyed;
    private bool _selected;
    private bool _underConstruction;
    private float _buildProgress;
    private readonly List<string> _queue = new();
    private float _trainProgress;
    private TransformComponent? _transform;
    private SpriteComponent? _sprite;
    private float _trainSfxTimer;

    private bool _initialized;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        EnsureInitialized();
    }

    public void EnsureInitialized()
    {
        if (_initialized) return;
        var scene = gameObject?.ContextScene;
        if (scene == null || gameObject == null) return;
        _initialized = true;
        RtsRuntime.EnsureScene(scene);
        _transform = gameObject.GetComponent<TransformComponent>();
        _sprite = gameObject.GetComponent<SpriteComponent>();
        var slot = gameObject.GetComponent<RtsDataRowSlotComponent>();
        var rowName = string.IsNullOrWhiteSpace(slot?.RowName) ? FallbackRowName : slot!.RowName;
        _row = slot?.GetRow<RtsBuildingDataComponent>() ?? RtsRuntimeUtil.FindRow(scene, DatabaseName, rowName) as RtsBuildingDataComponent;
        _rowName = _row?.DisplayName ?? rowName;
        _faction = _row?.Faction ?? "Blue";
        _maxHp = Math.Max(1, _row?.MaxHp ?? 400);
        _hp = _maxHp;
        _underConstruction = IsConstructionSite;

        if (_row != null && _sprite != null && !_underConstruction)
        {
            if (!string.IsNullOrWhiteSpace(_row.SpriteSheet) && _sprite.SpriteSheetPath != _row.SpriteSheet)
                _sprite.SpriteSheetPath = _row.SpriteSheet;
            if (_sprite.SliceIndex != _row.SpriteSlice)
                _sprite.SliceIndex = _row.SpriteSlice;
            _sprite.Colour = RtsRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
        }

        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map != null && _transform != null && PlacementCellX >= 0 && PlacementCellY >= 0)
            _transform.WorldPosition = RtsRuntimeUtil.FootprintCenter(map, PlacementCellX, PlacementCellY, FootprintW, FootprintH);
    }

    public void SetSelected(bool selected)
    {
        EnsureInitialized();
        _selected = selected;
    }

    public void SetPlacementCell(int x, int y)
    {
        EnsureInitialized();
        PlacementCellX = x;
        PlacementCellY = y;
        var map = RtsRuntimeUtil.GetActiveMap(gameObject?.ContextScene);
        if (map != null && _transform != null)
            _transform.WorldPosition = RtsRuntimeUtil.FootprintCenter(map, x, y, FootprintW, FootprintH);
    }

    // ------------------------------------------------------------------
    // Production
    // ------------------------------------------------------------------

    public bool CanTrain(string unitRowName)
    {
        EnsureInitialized();
        if (_destroyed || _underConstruction || !IsPlayer) return false;
        if (_row == null || _queue.Count >= Math.Max(1, _row.QueueDepth)) return false;
        return _row.Produces.Any(p => string.Equals(p, unitRowName, StringComparison.OrdinalIgnoreCase));
    }

    public bool EnqueueTrain(string unitRowName)
    {
        if (!CanTrain(unitRowName))
        {
            RtsRuntimeUtil.ShowMessage(gameObject?.ContextScene, "Cannot train that unit here");
            return false;
        }
        var unitRow = RtsRuntimeUtil.FindRow(gameObject?.ContextScene, "Units", unitRowName) as RtsUnitDataComponent;
        if (unitRow == null) return false;
        if (!RtsRuntime.Spend(unitRow.Cost))
        {
            RtsRuntimeUtil.ShowMessage(gameObject?.ContextScene, "Not enough crystals");
            RtsRuntimeUtil.PlaySfx(gameObject?.ContextScene, "SfxDenied");
            return false;
        }
        _queue.Add(unitRow.DisplayName);
        RtsRuntimeUtil.PlaySfx(gameObject?.ContextScene, "SfxSelect");
        return true;
    }

    public bool CancelLastTrain()
    {
        if (_queue.Count == 0) return false;
        var rowName = _queue[_queue.Count - 1];
        _queue.RemoveAt(_queue.Count - 1);
        var unitRow = RtsRuntimeUtil.FindRow(gameObject?.ContextScene, "Units", rowName) as RtsUnitDataComponent;
        if (unitRow != null) RtsRuntime.Crystals += unitRow.Cost;
        return true;
    }

    private void TickProduction(float deltaTime)
    {
        if (_queue.Count == 0) return;
        var scene = gameObject?.ContextScene;
        if (scene == null) return;
        var unitRow = RtsRuntimeUtil.FindRow(scene, "Units", _queue[0]) as RtsUnitDataComponent;
        if (unitRow == null)
        {
            _queue.RemoveAt(0);
            _trainProgress = 0f;
            return;
        }

        _trainProgress += deltaTime;
        if (_trainProgress < MathF.Max(0.1f, unitRow.TrainTime))
            return;

        _trainProgress = 0f;
        var rowName = _queue[0];
        _queue.RemoveAt(0);
        SpawnTrainedUnit(scene, unitRow, rowName);
    }

    private void SpawnTrainedUnit(GameScene scene, RtsUnitDataComponent unitRow, string rowName)
    {
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null || _transform == null) return;
        var spawnWorld = FindSpawnWorldNear(map, _transform.WorldPosition, Math.Max(FootprintW, FootprintH));
        var prefabName = string.IsNullOrWhiteSpace(unitRow.Role) ? rowName : unitRow.Role;
        var unit = RtsRuntimeUtil.SpawnPrefab(scene, prefabName, spawnWorld);
        if (unit == null) return;
        RtsRuntime.UnitsTrained++;
        var unitTransform = unit.GetComponent<TransformComponent>();
        if (unitTransform != null)
            unitTransform.WorldPosition = spawnWorld;
        RtsRuntimeUtil.PlaySfx(scene, "SfxTrain");
        RtsRuntimeUtil.ShowMessage(scene, $"{unitRow.DisplayName} ready");
    }

   /// <summary>Finds a walkable cell center next to a building footprint (prefers the bottom edge).</summary>
    public Vector2 FindSpawnWorldNear(Map map, Vector2 buildingCenter, int size)
    {
        var center = RtsRuntimeUtil.WorldToCell(map, buildingCenter);
        var grid = new NavigationGrid(map);
        var candidates = new List<Point>();
        for (var ring = Math.Max(1, size / 2 + 1); ring <= size + 3; ring++)
        {
            for (var x = -ring; x <= ring; x++)
            {
                for (var y = -ring; y <= ring; y++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) != ring) continue;
                    var cell = new Point(center.X + x, center.Y + y);
                    if (grid.IsWalkable(cell.X, cell.Y)) candidates.Add(cell);
                }
            }
            if (candidates.Count > 0) break;
        }
        if (candidates.Count == 0)
            return buildingCenter;
        // Prefer south/bottom edge then nearest to center.
        candidates.Sort((a, b) =>
        {
            var da = Math.Abs(a.X - center.X) + Math.Abs(a.Y - (center.Y + size));
            var db = Math.Abs(b.X - center.X) + Math.Abs(b.Y - (center.Y + size));
            return da.CompareTo(db);
        });
        return RtsRuntimeUtil.CellCenter(map, candidates[0].X, candidates[0].Y);
    }

    // ------------------------------------------------------------------
    // Construction
    // ------------------------------------------------------------------

    public void AddBuildProgress(float amount)
    {
        EnsureInitialized();
        if (_destroyed || !_underConstruction || amount <= 0f) return;
        _buildProgress += amount;
        if (_buildProgress >= MathF.Max(0.1f, BuildTime))
            CompleteConstruction();
    }

    private void CompleteConstruction()
    {
        _underConstruction = false;
        _buildProgress = BuildTime;
        ConstructionCompletions++;
        var scene = gameObject?.ContextScene;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map != null && PlacementCellX >= 0 && PlacementCellY >= 0)
        {
            var structure = RtsRuntimeUtil.FindRow(scene, "TerrainTiles", "structure") as TileDataComponent;
            for (var y = PlacementCellY; y < PlacementCellY + FootprintH; y++)
            {
                for (var x = PlacementCellX; x < PlacementCellX + FootprintW; x++)
                {
                    if (x < 0 || y < 0 || x >= map.Width || y >= map.Height) continue;
                    map.SetGridValue(x, y, RtsRuntime.StructureTile);
                    if (structure != null)
                        map.SetTileData(x, y, (DataComponent)structure.Clone());
                }
            }
        }

        if (_sprite != null && _row != null)
        {
            _sprite.SpriteSheetPath = _row.SpriteSheet;
            _sprite.SliceIndex = _row.SpriteSlice;
            _sprite.Colour = RtsRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
        }

        _hp = _maxHp;
        RtsRuntimeUtil.PlaySfx(scene, "SfxBuildComplete");
        RtsRuntimeUtil.ShowMessage(scene, $"{DisplayName} complete - navigation grid updated");
    }

    // ------------------------------------------------------------------
    // Tick / damage / destruction
    // ------------------------------------------------------------------

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true || _destroyed) return;
        if (RtsRuntime.Phase != RtsPhase.Playing) return;

        if (_underConstruction) return;
        TickProduction(FrameDt);
    }

    private const float FrameDt = 1f / 60f;

    public void TakeDamage(int amount, GameObject? attacker = null)
    {
        if (_destroyed) return;
        _hp = Math.Max(0, _hp - Math.Max(1, amount));
        if (_hp <= 0)
            DestroyBuilding();
    }

    private void DestroyBuilding()
    {
        if (_destroyed) return;
        _destroyed = true;
        _hp = 0;
        _selected = false;
        _queue.Clear();
        _trainProgress = 0f;
        if (_transform != null)
            _transform.ScaleX = _transform.ScaleY = 0f;
        if (_sprite != null)
            _sprite.Colour = new Vector3(80f, 80f, 80f);
        var scene = gameObject?.ContextScene;
        RtsRuntimeUtil.PlaySfx(scene, "SfxDeath");
        if (IsVictoryTarget)
            RtsRuntime.SetVictory();
        else if (IsDeposit)
            RtsRuntime.SetDefeat();
    }
}
