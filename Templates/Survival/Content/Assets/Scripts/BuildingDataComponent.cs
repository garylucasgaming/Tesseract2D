#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a placeable building. Rows live in
/// <c>Buildings.database</c>. On placement the footprint is painted as
/// collider tiles and a <see cref="BuildingInstanceComponent"/> entity spawns.
/// </summary>
public class BuildingDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Building";

    public int FootprintW { get; set; } = 1;

    public int FootprintH { get; set; } = 1;

    public int MaxHp { get; set; } = 50;

    public List<string> CostItems { get; set; } = new();

    public List<int> CostCounts { get; set; } = new();

    public float BuildSeconds { get; set; } = 0.5f;

    /// <summary>Tech.database row required; empty = available from the start.</summary>
    public string RequiredTech { get; set; } = string.Empty;

    /// <summary>Emits a PointLight2D when true (Campfire, Furnace, Torch).</summary>
    public bool ProvidesLight { get; set; }

    /// <summary>Non-empty marks this building as a crafting station (Workbench/Furnace/Campfire).</summary>
    public string Station { get; set; } = string.Empty;

    public string IconSheet { get; set; } = "nodes";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
