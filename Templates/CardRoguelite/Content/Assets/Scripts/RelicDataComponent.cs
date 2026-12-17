#nullable enable
using Engine.Core.ECS.Components;

/// <summary>One row of <c>Relics.database</c>: a run-long passive reward.</summary>
public class RelicDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "NewRelic";

    public string Title { get; set; } = "New Relic";

    public string Description { get; set; } = string.Empty;

    public int BonusEnergyFirstTurn { get; set; }

    /// <summary>Cell index in the <c>cards_art</c> spritesheet.</summary>
    public int IconSlice { get; set; }
}
