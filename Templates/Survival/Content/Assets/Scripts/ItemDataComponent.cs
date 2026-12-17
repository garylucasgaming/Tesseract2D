#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing an inventory item. Rows live in
/// <c>Items.database</c>; every gather yield, recipe ingredient, craft output
/// and loot table references rows by name (never hardcoded stats).
/// </summary>
public class ItemDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Item";

    /// <summary>Material, Tool or Weapon (Food is Kind=Food with FoodValue).</summary>
    public string Kind { get; set; } = "Material";

    /// <summary>Axe / Pickaxe for tools; empty for other items.</summary>
    public string ToolKind { get; set; } = string.Empty;

    /// <summary>Tool tier (0 hands, 1 Wood, 2 Stone, 3 Copper, 4 Iron).</summary>
    public int ToolTier { get; set; }

    /// <summary>Scales harvest damage and (with stats) gathered yield.</summary>
    public float GatherMultiplier { get; set; } = 1f;

    /// <summary>Melee damage for weapons.</summary>
    public int Damage { get; set; }

    public int Durability { get; set; }

    public int FoodValue { get; set; }

    public int MaxStack { get; set; } = 99;

    public string IconSheet { get; set; } = "icons";

    public int IconSlice { get; set; }

    public float TintR { get; set; } = 1f;
    public float TintG { get; set; } = 1f;
    public float TintB { get; set; } = 1f;

    public string Description { get; set; } = string.Empty;
}
