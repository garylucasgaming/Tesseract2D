#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing one tactical unit class. Rows live in
/// <c>Units.database</c>; scene entities reference a row by name through
/// <see cref="TacticalUnit.UnitRow"/>, so all balancing is data-driven.
/// </summary>
public class UnitDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Unit";

    /// <summary>Short class label shown on the squad card (Warden, Ranger, ...).</summary>
    public string ClassName { get; set; } = "Fighter";

    /// <summary>"Player" or "Enemy".</summary>
    public string Team { get; set; } = "Player";

    public int MaxHp { get; set; } = 10;
    public int Attack { get; set; } = 4;
    public int Defense { get; set; } = 1;
    public int MoveRange { get; set; } = 4;
    public int AttackRangeMin { get; set; } = 1;
    public int AttackRangeMax { get; set; } = 1;
    public int Initiative { get; set; } = 5;

    /// <summary>Logical-grid radius used by the fog-of-war visibility mask.</summary>
    public int VisionRange { get; set; } = 4;

    /// <summary>Audio cue family: Slash, Arrow or Fire.</summary>
    public string AttackSound { get; set; } = "Slash";

    /// <summary>One-line tactic hint shown in the unit detail panel.</summary>
    public string Description { get; set; } = string.Empty;

    public int PortraitIndex { get; set; }
}
