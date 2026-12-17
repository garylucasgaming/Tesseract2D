#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a harvestable resource node. Rows live in
/// <c>Resources.database</c>; node entities spawned by <see cref="WorldGen"/>
/// carry a <see cref="ResourceNodeComponent"/> bound to one row.
/// </summary>
public class ResourceNodeDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Resource";

    public int MaxHp { get; set; } = 4;

    /// <summary>Minimum tool tier required to damage/deplete this node.</summary>
    public int RequiredToolTier { get; set; }

    /// <summary>Axe, Pickaxe, Any (or empty) for bare-hand gathering.</summary>
    public string RequiredToolKind { get; set; } = "Any";

    /// <summary>Items.database row granted when the node is depleted.</summary>
    public string YieldItem { get; set; } = "Wood";

    public int YieldCount { get; set; } = 1;

    public float RespawnSeconds { get; set; } = 30f;

    /// <summary>Z level the node naturally belongs to (0 Surface, 1 Caverns, 2 Magma).</summary>
    public int ZLevel { get; set; }

    public string IconSheet { get; set; } = "nodes";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;
}
