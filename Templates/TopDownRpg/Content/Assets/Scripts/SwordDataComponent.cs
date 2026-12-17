#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a sword: combat stats, elemental affinity, rarity
/// and the sprite cell/tint used by HUD and pickup presenters.
/// Rows live in <c>Swords.database</c> and are bound to entities via
/// <see cref="SwordSlotComponent"/>.
/// </summary>
public class SwordDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Sword";

    public int Damage { get; set; } = 1;

    /// <summary>Attacks per second; attack cooldown is 1 / AttackSpeed.</summary>
    public float AttackSpeed { get; set; } = 1f;

    /// <summary>Melee reach in pixels.</summary>
    public float Range { get; set; } = 40f;

    /// <summary>Critical hit chance in 0..1.</summary>
    public float CritChance { get; set; }

    public float CritMultiplier { get; set; } = 1.5f;

    /// <summary>None / Fire / Ice / Lightning / Light / Shadow.</summary>
    public string Element { get; set; } = "None";

    public string Rarity { get; set; } = "Common";

    /// <summary>Spritesheet asset key holding the sword's icon cell (defaults to the dungeon sheet).</summary>
    public string IconSheet { get; set; } = "dungeon_tiles";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
