#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing an enemy archetype: health, damage, movement and
/// chase/attack tuning, elemental weakness/resistance and sprite slice/tint.
/// Rows live in <c>Enemies.database</c> and are bound via
/// <see cref="DataRowSlotComponent"/> (or the typed slot subclasses).
/// </summary>
public class EnemyDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Enemy";

    public int MaxHealth { get; set; } = 10;

    public int Damage { get; set; } = 1;

    /// <summary>Path following speed in pixels per second.</summary>
    public float MoveSpeed { get; set; } = 60f;

    /// <summary>Radius in which the enemy starts chasing the player.</summary>
    public float ChaseRadius { get; set; } = 96f;

    /// <summary>Distance at which the enemy attacks.</summary>
    public float AttackRange { get; set; } = 16f;

    /// <summary>Seconds between contact attacks.</summary>
    public float AttackCooldown { get; set; } = 1f;

    /// <summary>Element that deals 1.5x damage, or "None".</summary>
    public string Weakness { get; set; } = "None";

    /// <summary>Element that deals 0.5x damage, or "None".</summary>
    public string Resistance { get; set; } = "None";

    public bool IsBoss { get; set; }

    /// <summary>Spritesheet asset key holding the enemy's icon/sprite cell.</summary>
    public string IconSheet { get; set; } = "dungeon_tiles";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
