#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;

/// <summary>
/// Database row describing one RTS unit type. Rows live in Units.database;
/// unit entities bind a row through <see cref="RtsDataRowSlotComponent"/> and
/// <see cref="UnitController"/> reads every stat from it at runtime.
/// </summary>
public class RtsUnitDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Unit";

    /// <summary>Worker, Soldier, Archer, Raider or Brute.</summary>
    public string Role { get; set; } = "Worker";

    /// <summary>Blue (player) or Red (enemy).</summary>
    public string Faction { get; set; } = "Blue";

    public int MaxHp { get; set; } = 50;
    public int Damage { get; set; } = 5;
    public float AttackRange { get; set; } = 14f;
    public float AttackCooldown { get; set; } = 1f;
    public float MoveSpeed { get; set; } = 60f;
    public float HarvestRate { get; set; } = 0f;
    public int CarryCapacity { get; set; } = 0;
    public float BuildRate { get; set; } = 0f;
    public int Cost { get; set; } = 50;
    public float TrainTime { get; set; } = 4f;
    public string IconSheet { get; set; } = "units";
    public int IconSlice { get; set; } = 0;
    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;
    public string SpriteSheet { get; set; } = "units";
    public int SpriteSlice { get; set; } = 0;
    public string AttackSound { get; set; } = "SfxHit";
    public float VisionRange { get; set; } = 5f;
    public string Description { get; set; } = string.Empty;
}

/// <summary>Database row describing one building type (Buildings.database).</summary>
public class RtsBuildingDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Building";

    public string Faction { get; set; } = "Blue";
    public int FootprintW { get; set; } = 3;
    public int FootprintH { get; set; } = 3;
    public int MaxHp { get; set; } = 400;
    public int Cost { get; set; } = 120;
    public float BuildTime { get; set; } = 8f;
    public List<string> Produces { get; set; } = new();
    public int QueueDepth { get; set; } = 4;
    public bool IsDeposit { get; set; } = false;
    public bool IsVictoryTarget { get; set; } = false;
    public string IconSheet { get; set; } = "buildings";
    public int IconSlice { get; set; } = 0;
    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;
    public string SpriteSheet { get; set; } = "buildings";
    public int SpriteSlice { get; set; } = 0;
    public float VisionRange { get; set; } = 7f;
    public string Description { get; set; } = string.Empty;
}

/// <summary>Database row describing one crystal resource node (Resources.database).</summary>
public class RtsResourceNodeDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "CrystalNode";

    public int Amount { get; set; } = 200;
    public float HarvestRateMultiplier { get; set; } = 1f;
    public string IconSheet { get; set; } = "units";
    public int IconSlice { get; set; } = 5;
    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;
    public string SpriteSheet { get; set; } = "units";
    public int SpriteSlice { get; set; } = 5;
    public string Description { get; set; } = string.Empty;
}

/// <summary>Database row describing one scripted enemy wave (Waves.database).</summary>
public class RtsWaveDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "Wave1";

    public float DelayBeforeStart { get; set; } = 30f;
    public float SpawnInterval { get; set; } = 0.6f;
    public List<string> UnitNames { get; set; } = new();
    public List<int> UnitCounts { get; set; } = new();
    public int SpawnCellX { get; set; } = 56;
    public int SpawnCellY { get; set; } = 11;
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Serializable row binding (doc 26 pattern): stores a database name and a row
/// name (or explicit AssetID) and resolves the typed row from the scene's
/// <see cref="DatabaseManager"/> on demand.
/// </summary>
public class RtsDataRowSlotComponent : GameComponent
{
    public string DatabaseName { get; set; } = string.Empty;
    public string RowName { get; set; } = string.Empty;
    public Guid RowId { get; set; } = Guid.Empty;

    public DataComponent? CurrentRow => _currentRow;
    public bool HasRow => _currentRow != null;

    private DataComponent? _currentRow;

    public DataComponent? Resolve(GameScene? scene = null)
    {
        scene ??= gameObject?.ContextScene;
        var database = FindDatabase(scene);
        if (database == null)
        {
            _currentRow = null;
            return null;
        }

        if (RowId != Guid.Empty)
            _currentRow = database.GetComponent(RowId);
        else
            _currentRow = string.IsNullOrWhiteSpace(RowName) ? null : RtsRuntimeUtil.FindRow(scene, DatabaseName, RowName);

        return _currentRow;
    }

    public bool SelectRow(string rowName)
    {
        RowName = rowName ?? string.Empty;
        RowId = Guid.Empty;
        return Resolve() != null;
    }

    public T? GetRow<T>() where T : DataComponent
    {
        if (_currentRow == null)
            Resolve();
        return _currentRow as T;
    }

    private Database? FindDatabase(GameScene? scene)
        => RtsRuntimeUtil.FindDatabase(scene, DatabaseName);
}
