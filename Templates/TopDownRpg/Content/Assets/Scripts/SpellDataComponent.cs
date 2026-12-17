#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a spell: damage, mana cost, cooldown, projectile
/// speed/reach, element and visual slice/tint. Rows live in
/// <c>Spells.database</c> and are bound to the player via
/// <see cref="SpellSlotComponent"/>.
/// </summary>
public class SpellDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Spell";

    public int Damage { get; set; } = 1;

    public int ManaCost { get; set; }

    /// <summary>Cooldown in seconds.</summary>
    public float Cooldown { get; set; } = 0.5f;

    /// <summary>Projectile speed in pixels per second.</summary>
    public float ProjectileSpeed { get; set; } = 180f;

    /// <summary>Maximum travel distance in pixels.</summary>
    public float Range { get; set; } = 160f;

    public string Element { get; set; } = "None";

    /// <summary>Spritesheet asset key holding the spell's projectile/icon cell.</summary>
    public string IconSheet { get; set; } = "dungeon_tiles";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
