#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing an enemy. Rows live in <c>Enemies.database</c>;
/// <see cref="EnemyBrain"/> binds to one row by name (the Survivial gameplay
/// assembly prefixes the type to avoid colliding with other templates).
/// </summary>
public class SurvivalEnemyDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Enemy";

    public int MaxHp { get; set; } = 12;

    public int Damage { get; set; } = 4;

    public float MoveSpeed { get; set; } = 50f;

    public float AggroRadius { get; set; } = 180f;

    public float AttackRange { get; set; } = 22f;

    public float AttackCooldown { get; set; } = 1f;

    public int XpReward { get; set; } = 5;

    public List<string> LootItems { get; set; } = new();

    public List<int> LootCounts { get; set; } = new();

    public int HomeZ { get; set; }

    public bool NightRaid { get; set; }

    public string IconSheet { get; set; } = "units";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;
}
