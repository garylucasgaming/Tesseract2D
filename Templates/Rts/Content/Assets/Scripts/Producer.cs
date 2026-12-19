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
/// Buildings.database row via <see cref="DataLinkComponent"/>; spawns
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
    private HealthComponent? _healthComponent;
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
    private GridFootprintOccupancyComponent? _footprint;
    private float _spawnBlockMessageTimer;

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
        RtsRuntime.Ensure(scene);
        _transform = gameObject.GetComponent<TransformComponent>();
        _sprite = gameObject.GetComponent<SpriteComponent>();
        var slot = gameObject.GetComponent<DataLinkComponent>();
        var rowName = string.IsNullOrWhiteSpace(slot?.RowName) ? FallbackRowName : slot!.RowName;
        _row = slot?.GetRow<RtsBuildingDataComponent>() ?? RtsRuntimeUtil.FindRow(scene, DatabaseName, rowName) as RtsBuildingDataComponent;
        _rowName = _row?.DisplayName ?? rowName;
        _faction = _row?.Faction ?? "Blue";
        _maxHp = Math.Max(1, _row?.MaxHp ?? 400);

        // Engine health adoption (plan doc 35 §4.3): the shared
        // <see cref="HealthComponent"/> owns current/max, damage/heal clamping
        // and the one-shot death notification; template-local rules (faction,
        // victory/defeat routing, minimum attack damage) stay here. The
        // non-generic overload authors MaxHp before the first enable grants
        // full health. _hp remains an int mirror for the HUD/selection UI.
        if (gameObject != null && _healthComponent == null)
        {
            _healthComponent = new HealthComponent { MaxHealth = _maxHp };
            gameObject.AddComponent(_healthComponent);
            _healthComponent.Died += DestroyBuilding;
        }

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

        EnsureFootprint(map);
    }

    // ------------------------------------------------------------------
    // Footprint occupancy (doc 35 §4.2)
    // ------------------------------------------------------------------

    /// <summary>
    /// Buildings own their grid occupancy through the engine's
    /// <see cref="GridFootprintOccupancyComponent"/>: pre-placed complete
    /// buildings auto-register on the first occupancy-system update (writing
    /// structure tiles + collider rows and bumping <see cref="Map.Version"/>),
    /// construction sites register only when construction completes, and
    /// destruction unregisters — which restores the snapshotted pre-building
    /// tile data verbatim instead of leaving invisible collider tiles behind.
    /// </summary>
    private void EnsureFootprint(Map? map)
    {
        if (gameObject == null) return;
        if (_footprint == null)
        {
            _footprint = gameObject.GetComponent<GridFootprintOccupancyComponent>();
            if (_footprint == null)
            {
                _footprint = gameObject.AddComponent<GridFootprintOccupancyComponent>();
                _footprint.OccupiedTileValue = RtsRuntime.StructureTile;
                _footprint.OccupiedTileDataDatabase = "TerrainTiles";
                _footprint.OccupiedTileDataName = "structure";
            }
        }

        _footprint.Width = Math.Max(1, FootprintW);
        _footprint.Height = Math.Max(1, FootprintH);
        _footprint.AutoRegister = !_underConstruction && !_destroyed;
        _footprint.UseExplicitOrigin = true;
        UpdateFootprintOrigin(map);
    }

    /// <summary>The footprint anchors at the footprint's top-left cell: the placement cell when set, else derived from the (centered) transform.</summary>
    private void UpdateFootprintOrigin(Map? map)
    {
        if (_footprint == null) return;
        if (PlacementCellX >= 0 && PlacementCellY >= 0)
        {
            _footprint.OriginCellX = PlacementCellX;
            _footprint.OriginCellY = PlacementCellY;
            return;
        }

        if (map == null || _transform == null) return;
        var tile = MathF.Max(1f, map.TileSize);
        // Pre-placed buildings have no recorded placement cell; derive the
        // top-left anchor from the (footprint-centered) transform. Exact for
        // any footprint size whose transform sits at FootprintCenter.
        var width = Math.Max(1, FootprintW);
        var height = Math.Max(1, FootprintH);
        var pos = _transform.WorldPosition;
        _footprint.OriginCellX = Math.Max(0, (int)MathF.Round((pos.X - map.Origin.X) / tile - width * 0.5f));
        _footprint.OriginCellY = Math.Max(0, (int)MathF.Round((pos.Y - map.Origin.Y) / tile - height * 0.5f));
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
        UpdateFootprintOrigin(map);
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
        if (!RtsRuntime.Ensure(gameObject?.ContextScene)!.Spend(unitRow.Cost))
        {
            RtsRuntimeUtil.ShowMessage(gameObject?.ContextScene, "Not enough crystals");
            RtsRuntimeUtil.PlaySfx(gameObject?.ContextScene, gameObject, "SfxDenied");
            return false;
        }
        _queue.Add(unitRow.DisplayName);
        RtsRuntimeUtil.PlaySfx(gameObject?.ContextScene, gameObject, "SfxSelect");
        return true;
    }

    public bool CancelLastTrain()
    {
        if (_queue.Count == 0) return false;
        var rowName = _queue[_queue.Count - 1];
        _queue.RemoveAt(_queue.Count - 1);
        var unitRow = RtsRuntimeUtil.FindRow(gameObject?.ContextScene, "Units", rowName) as RtsUnitDataComponent;
        if (unitRow != null && RtsRuntime.Ensure(gameObject?.ContextScene) is { } runtime)
            runtime.Crystals += unitRow.Cost;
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
        var trainTime = MathF.Max(0.1f, unitRow.TrainTime);
        if (_trainProgress < trainTime)
            return;

        // Destination gate: the queue head is only consumed once a walkable
        // spawn cell exists next to the footprint. With nowhere valid to spawn
        // the training is HELD at completion (queue-block) instead of dropping
        // the unit into a solid footprint or losing the entry (doc 35 §6.6).
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map != null && _transform != null &&
            !TryFindSpawnWorldNear(map, _transform.WorldPosition, Math.Max(FootprintW, FootprintH), out _))
        {
            _trainProgress = trainTime;
            if (_spawnBlockMessageTimer <= 0f)
            {
                _spawnBlockMessageTimer = 2f;
                RtsRuntimeUtil.ShowMessage(scene, "No free spawn space - training held");
                RtsRuntimeUtil.PlaySfx(scene, "SfxDenied", 0.5f);
            }
            return;
        }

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
        RtsRuntime.Ensure(scene)!.UnitsTrained++;
        var unitTransform = unit.GetComponent<TransformComponent>();
        if (unitTransform != null)
            unitTransform.WorldPosition = spawnWorld;
        RtsRuntimeUtil.PlaySfx(scene, gameObject, "SfxTrain");
        RtsRuntimeUtil.ShowMessage(scene, $"{unitRow.DisplayName} ready");
    }

   /// <summary>Finds a walkable cell center next to a building footprint (prefers the bottom edge).</summary>
    public Vector2 FindSpawnWorldNear(Map map, Vector2 buildingCenter, int size)
        => TryFindSpawnWorldNear(map, buildingCenter, size, out var world) ? world : buildingCenter;

    /// <summary>
    /// Walkable-spawn search with an explicit success flag so callers can gate
    /// queue consumption on a real destination instead of a silent
    /// building-center fallback.
    /// </summary>
    public bool TryFindSpawnWorldNear(Map map, Vector2 buildingCenter, int size, out Vector2 spawnWorld)
    {
        spawnWorld = buildingCenter;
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
            return false;
        // Prefer south/bottom edge then nearest to center.
        candidates.Sort((a, b) =>
        {
            var da = Math.Abs(a.X - center.X) + Math.Abs(a.Y - (center.Y + size));
            var db = Math.Abs(b.X - center.X) + Math.Abs(b.Y - (center.Y + size));
            return da.CompareTo(db);
        });
        spawnWorld = RtsRuntimeUtil.CellCenter(map, candidates[0].X, candidates[0].Y);
        return true;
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

        // The engine footprint component paints the occupied cells (structure
        // grid value + collider tile row, bumping Map.Version) and snapshots
        // the pre-building tile data for the destruction restore.
        if (_footprint != null && !_destroyed)
        {
            _footprint.AutoRegister = true;
            _footprint.isEnabled = true;
            _footprint.RequestRegister();
        }

        if (_sprite != null && _row != null)
        {
            _sprite.SpriteSheetPath = _row.SpriteSheet;
            _sprite.SliceIndex = _row.SpriteSlice;
            _sprite.Colour = RtsRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
        }

        // Old template rule: completion restores full HP (construction damage
        // does not carry over). Heal the shared component to full and keep the
        // int mirror in sync.
        _healthComponent?.Heal(_maxHp);
        _hp = _maxHp;
        RtsRuntimeUtil.PlaySfx(scene, gameObject, "SfxBuildComplete");
        RtsRuntimeUtil.ShowMessage(scene, $"{DisplayName} complete - navigation grid updated");
    }

    // ------------------------------------------------------------------
    // Tick / damage / destruction
    // ------------------------------------------------------------------

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true || _destroyed) return;
        if (RtsRuntimeUtil.IsPaused(scene)) return; // shell pause gates production
        if (RtsRuntime.Ensure(scene)!.Phase != RtsPhase.Playing) return;

        if (_underConstruction) return;
        if (_spawnBlockMessageTimer > 0f) _spawnBlockMessageTimer -= FrameDt;
        TickProduction(FrameDt);
    }

    private float FrameDt => DeltaTime;

    public void TakeDamage(int amount, GameObject? attacker = null)
    {
        if (_destroyed) return;
        EnsureInitialized();
        if (_healthComponent == null) return;

        // Template-local floor: attacks never deal less than 1 (original
        // template math). The component clamps at zero and fires Died exactly
        // once → DestroyBuilding.
        _hp = (int)MathF.Round(_healthComponent.Damage(Math.Max(1, amount)));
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

        // Release the grid occupancy: the engine component restores the
        // snapshotted pre-building tile data verbatim (no leftover collider
        // tiles) and bumps Map.Version so nav/collider caches rebuild.
        if (_footprint != null)
        {
            _footprint.AutoRegister = false;
            _footprint.RequestUnregister();
            _footprint.isEnabled = false;
        }

        var scene = gameObject?.ContextScene;
        RtsRuntimeUtil.PlaySfx(scene, gameObject, "SfxDeath");
        if (IsVictoryTarget)
            RtsRuntime.Ensure(scene)!.SetVictory();
        else if (IsDeposit)
            RtsRuntime.Ensure(scene)!.SetDefeat();
    }
}
