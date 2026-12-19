#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;

/// <summary>
/// Recipe crafting for the Survival template. Recipes are pure
/// <c>Recipes.database</c> rows (station + ingredients + output + tech gate).
/// Crafting validates tech unlock, nearby placed station and inventory, queues
/// a short timer, then consumes ingredients, adds the output and grants XP.
/// </summary>
public class Crafter : ScriptComponent
{
    public string SelectedRecipe { get; set; } = "WoodPickaxe";

    public string LastMessage { get; private set; } = string.Empty;
    public string PendingRecipe => _pendingRow?.DisplayName ?? string.Empty;
    public float CraftRemaining { get; private set; }
    public float CraftProgress => _pendingRow == null || _pendingTotal <= 0f
        ? 0f
        : Math.Clamp(1f - CraftRemaining / _pendingTotal, 0f, 1f);
    public bool IsCrafting => _pendingRow != null;
    public int CraftedCount { get; private set; }

    private float FrameDt => DeltaTime;
    private RecipeDataComponent? _pendingRow;
    private float _pendingTotal;
    private bool _started;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        _started = true;
    }

    private void EnsureStarted()
    {
        if(!_started)
            Start();
    }

    public List<RecipeDataComponent> GetRecipeRows()
    {
        var rows = SurvivalRuntimeUtil.AllRows<RecipeDataComponent>(gameObject?.ContextScene, "Recipes", out _);
        return rows.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Requirement check for one recipe row ignoring any craft already in
    /// progress: tech unlock, nearby station, inventory ingredients and known
    /// output. Used by the crafting buttons to sort craftable recipes first.
    /// </summary>
    public bool CanCraftRecipe(RecipeDataComponent row, out string reason)
    {
        reason = string.Empty;
        var scene = gameObject?.ContextScene;
        if(row == null)
        {
            reason = "Unknown recipe";
            return false;
        }

        var tech = SurvivalRuntimeUtil.FindComponent<TechController>(scene);
        if(tech != null && !tech.IsRecipeUnlocked(row.DisplayName))
        {
            reason = string.IsNullOrWhiteSpace(row.RequiredTech)
                ? $"Recipe '{row.DisplayName}' is locked"
                : $"Requires tech {row.RequiredTech}";
            return false;
        }

        if(!string.IsNullOrWhiteSpace(row.Station) &&
           !string.Equals(row.Station, "None", StringComparison.OrdinalIgnoreCase))
        {
            var builder = SurvivalRuntimeUtil.FindComponent<BuildPlacer>(scene);
            if(builder == null || !builder.HasStationNearPlayer(row.Station))
            {
                reason = $"Requires {row.Station} station nearby";
                return false;
            }
        }

        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        if(inventory == null)
        {
            reason = "Inventory unavailable";
            return false;
        }
        if(!inventory.HasIngredients(row.Ingredients, row.IngredientCounts))
        {
            reason = $"Missing ingredients for {row.DisplayName}";
            return false;
        }

        if(SurvivalRuntimeUtil.FindRow<ItemDataComponent>(scene, "Items", row.Output) == null)
        {
            reason = $"Unknown output item '{row.Output}'";
            return false;
        }

        return true;
    }

    public bool CanCraft(string? recipeName, out string reason)
    {
        EnsureStarted();
        reason = string.Empty;
        var scene = gameObject?.ContextScene;
        if(IsCrafting)
        {
            reason = $"Already crafting {_pendingRow!.DisplayName}";
            return false;
        }

        var row = SurvivalRuntimeUtil.FindRow<RecipeDataComponent>(scene, "Recipes", recipeName);
        if(row == null)
        {
            reason = $"Unknown recipe '{recipeName}'";
            return false;
        }

        return CanCraftRecipe(row, out reason);
    }

    public bool Craft(string? recipeName)
    {
        EnsureStarted();
        if(!CanCraft(recipeName, out var reason))
        {
            LastMessage = reason;
            return false;
        }

        var row = SurvivalRuntimeUtil.FindRow<RecipeDataComponent>(gameObject?.ContextScene, "Recipes", recipeName)!;
        SelectedRecipe = row.DisplayName;
        _pendingRow = row;
        _pendingTotal = MathF.Max(0.05f, row.CraftSeconds);
        CraftRemaining = _pendingTotal;
        LastMessage = $"Crafting {row.DisplayName}...";
        return true;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        EnsureStarted();

        // Professional shell (plan doc 35 §8): craft progress freezes while
        // the pause overlay owns gameplay.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        if(_pendingRow == null)
            return;

        CraftRemaining = MathF.Max(0f, CraftRemaining - FrameDt);
        if(CraftRemaining <= 0f)
            CompletePending();
    }

    public void CycleRecipe(int direction)
    {
        var rows = GetRecipeRows();
        if(rows.Count == 0)
            return;
        var names = rows.Select(r => r.DisplayName).ToList();
        var current = names.FindIndex(n => string.Equals(n, SelectedRecipe, StringComparison.OrdinalIgnoreCase));
        var next = current < 0 ? 0 : (current + (direction >= 0 ? 1 : -1) + names.Count) % names.Count;
        SelectedRecipe = names[next];
        LastMessage = $"Selected recipe: {SelectedRecipe}";
    }

    private void CompletePending()
    {
        var row = _pendingRow;
        _pendingRow = null;
        CraftRemaining = 0f;
        if(row == null)
            return;

        var scene = gameObject?.ContextScene;
        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        var stats = SurvivalRuntimeUtil.FindComponent<StatsController>(scene);
        if(inventory == null)
        {
            LastMessage = "Inventory unavailable";
            return;
        }

        if(!inventory.TryConsume(row.Ingredients, row.IngredientCounts))
        {
            LastMessage = $"Missing ingredients for {row.DisplayName}";
            return;
        }

        inventory.AddItem(row.Output, Math.Max(1, row.OutputCount));
        stats?.AddXp(10);
        CraftedCount++;
        LastMessage = $"Crafted {row.Output} x{Math.Max(1, row.OutputCount)}";
        SurvivalRuntimeUtil.FindEntity(scene, "SfxCraft")?.GetComponent<AudioComponent>()?.Play();
    }

    public string DescribeRecipe(RecipeDataComponent row)
    {
        var scene = gameObject?.ContextScene;
        var tech = SurvivalRuntimeUtil.FindComponent<TechController>(scene);
        var unlocked = tech == null || tech.IsRecipeUnlocked(row.DisplayName);
        var station = string.IsNullOrWhiteSpace(row.Station) ? "None" : row.Station;
        var ingredients = new List<string>();
        if(row.Ingredients != null)
        {
            for(var i = 0; i < row.Ingredients.Count; i++)
            {
                var count = row.IngredientCounts != null && i < row.IngredientCounts.Count ? row.IngredientCounts[i] : 1;
                ingredients.Add($"{row.Ingredients[i]} x{count}");
            }
        }
        var lockText = unlocked ? "OK" : $"LOCKED ({row.RequiredTech})";
        return $"{row.DisplayName} [{station}] ({string.Join(", ", ingredients)}) -> {row.Output} x{row.OutputCount} [{lockText}]";
    }
}
