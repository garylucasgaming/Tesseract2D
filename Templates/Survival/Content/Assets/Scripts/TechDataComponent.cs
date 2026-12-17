#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a purchasable technology. Rows live in
/// <c>Tech.database</c>; <see cref="TechController"/> owns the purchased set and
/// tech points, and <c>Unlocks</c> lists recipe/building row names.
/// </summary>
public class TechDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Tech";

    public string Title { get; set; } = string.Empty;

    /// <summary>Crafting / Building / Character.</summary>
    public string Branch { get; set; } = "Crafting";

    public int TechPointCost { get; set; } = 1;

    public List<string> Prerequisites { get; set; } = new();

    public List<string> Unlocks { get; set; } = new();

    public string Description { get; set; } = string.Empty;
}
