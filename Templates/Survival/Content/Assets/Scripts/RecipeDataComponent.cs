#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a craftable recipe. Rows live in
/// <c>Recipes.database</c>; station is None, Workbench, Furnace or Campfire.
/// </summary>
public class RecipeDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Recipe";

    /// <summary>None / Workbench / Furnace / Campfire.</summary>
    public string Station { get; set; } = "None";

    public List<string> Ingredients { get; set; } = new();

    public List<int> IngredientCounts { get; set; } = new();

    /// <summary>Items.database row produced.</summary>
    public string Output { get; set; } = string.Empty;

    public int OutputCount { get; set; } = 1;

    public float CraftSeconds { get; set; } = 0.5f;

    /// <summary>Tech.database row required before this recipe appears; empty = always known.</summary>
    public string RequiredTech { get; set; } = string.Empty;
}
