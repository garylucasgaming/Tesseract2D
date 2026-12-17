#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing an NPC: display name, role, dialogue graph key and
/// sprite slice/tint. Rows live in <c>Npcs.database</c> and are bound to NPC
/// entities via <see cref="DataRowSlotComponent"/>.
/// </summary>
public class NpcDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New NPC";

    public string Role { get; set; } = string.Empty;

    /// <summary>Spritesheet asset key holding the NPC's portrait/sprite cell.</summary>
    public string IconSheet { get; set; } = "dungeon_tiles";

    public int IconSlice { get; set; }

    /// <summary>Graph asset key relative to Graphs, e.g. "Dialogue/elder_mirelle".</summary>
    public string DialogueGraph { get; set; } = string.Empty;

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
