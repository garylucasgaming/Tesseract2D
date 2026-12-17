#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a piece of armor: defense, bonus health, movement
/// modifier and elemental resistance. Rows live in <c>Armor.database</c> and
/// are bound to the player via <see cref="ArmorSlotComponent"/>.
/// </summary>
public class ArmorDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Armor";

    public int Defense { get; set; }

    public int MaxHealthBonus { get; set; }

    public float MoveSpeedMultiplier { get; set; } = 1f;

    /// <summary>Element this armor halves damage from, or "None".</summary>
    public string ElementResist { get; set; } = "None";

    /// <summary>Spritesheet asset key holding the armor's icon cell.</summary>
    public string IconSheet { get; set; } = "dungeon_tiles";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
