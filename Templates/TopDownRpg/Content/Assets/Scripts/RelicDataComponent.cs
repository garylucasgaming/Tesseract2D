#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a collectible relic: kind, passive power bonus and
/// sprite slice/tint. Rows live in <c>Relics.database</c> and are bound to
/// pickup entities via <see cref="DataRowSlotComponent"/>.
/// </summary>
public class RelicDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Relic";

    public string Kind { get; set; } = string.Empty;

    public int PowerBonus { get; set; }

    /// <summary>Spritesheet asset key holding the relic's icon cell.</summary>
    public string IconSheet { get; set; } = "dungeon_tiles";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
