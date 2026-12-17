#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Inventory state for the Survival template. Item names and counts are
/// persisted in memory each scene session (no save system in the slice) and
/// every add/remove/consume path validates against <c>Items.database</c> rows.
/// </summary>
public class InventoryController : ScriptComponent
{
    public List<string> StartingItems { get; set; } = new();

    public List<int> StartingCounts { get; set; } = new();

    public string LastMessage { get; private set; } = string.Empty;

    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private bool _started;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;

        if(_started)
            return;
        _started = true;

        if(StartingItems == null || StartingItems.Count == 0)
        {
            AddItem("WoodAxe", 1);
        }
        else
        {
            for(var i = 0; i < StartingItems.Count; i++)
            {
                var count = i < (StartingCounts?.Count ?? 0) ? StartingCounts![i] : 1;
                AddItem(StartingItems[i], count);
            }
        }
    }

    private void EnsureStarted()
    {
        if(!_started)
            Start();
    }

    public bool AddItem(string itemName, int count = 1)
    {
        EnsureStarted();
        if(string.IsNullOrWhiteSpace(itemName) || count <= 0)
            return false;

        var scene = gameObject?.ContextScene;
        var row = SurvivalRuntimeUtil.FindRow<ItemDataComponent>(scene, "Items", itemName);
        if(row == null)
        {
            LastMessage = $"Unknown item '{itemName}'";
            return false;
        }

        var key = row.DisplayName;
        _counts.TryGetValue(key, out var existing);
        _counts[key] = existing + count;
        return true;
    }

    public bool RemoveItem(string itemName, int count = 1)
    {
        EnsureStarted();
        if(string.IsNullOrWhiteSpace(itemName) || count <= 0)
            return false;

        var key = ResolveKey(itemName);
        if(key == null)
            return false;

        if(!_counts.TryGetValue(key, out var existing) || existing < count)
            return false;

        if(existing == count)
            _counts.Remove(key);
        else
            _counts[key] = existing - count;
        return true;
    }

    public int Count(string itemName)
    {
        EnsureStarted();
        if(string.IsNullOrWhiteSpace(itemName))
            return 0;

        var key = ResolveKey(itemName);
        return key != null && _counts.TryGetValue(key, out var existing) ? existing : 0;
    }

    public bool Has(string itemName, int count = 1) => Count(itemName) >= count;

    private string? ResolveKey(string itemName)
    {
        if(_counts.ContainsKey(itemName))
            return _counts.Keys.First(k => string.Equals(k, itemName, StringComparison.OrdinalIgnoreCase));

        var scene = gameObject?.ContextScene;
        var row = SurvivalRuntimeUtil.FindRow<ItemDataComponent>(scene, "Items", itemName);
        return row?.DisplayName;
    }

    public bool HasIngredients(IList<string>? ingredients, IList<int>? counts)
    {
        EnsureStarted();
        if(ingredients == null || ingredients.Count == 0)
            return true;

        for(var i = 0; i < ingredients.Count; i++)
        {
            var needed = counts != null && i < counts.Count ? counts[i] : 1;
            if(!Has(ingredients[i], needed))
                return false;
        }
        return true;
    }

    public bool TryConsume(IList<string>? ingredients, IList<int>? counts)
    {
        EnsureStarted();
        if(!HasIngredients(ingredients, counts))
            return false;

        if(ingredients == null)
            return true;

        for(var i = 0; i < ingredients.Count; i++)
        {
            var needed = counts != null && i < counts.Count ? counts[i] : 1;
            RemoveItem(ingredients[i], needed);
        }
        return true;
    }

    /// <summary>Best owned tool of the requested kind (highest tier, then multiplier).</summary>
    public ItemDataComponent? GetBestTool(string? toolKind, out int tier)
    {
        EnsureStarted();
        tier = 0;
        var scene = gameObject?.ContextScene;
        ItemDataComponent? best = null;
        foreach(var kvp in _counts)
        {
            if(kvp.Value <= 0)
                continue;
            var row = SurvivalRuntimeUtil.FindRow<ItemDataComponent>(scene, "Items", kvp.Key);
            if(row == null || !string.Equals(row.Kind, "Tool", StringComparison.OrdinalIgnoreCase))
                continue;
            if(!string.IsNullOrWhiteSpace(toolKind) &&
               !string.IsNullOrWhiteSpace(row.ToolKind) &&
               !string.Equals(row.ToolKind, toolKind, StringComparison.OrdinalIgnoreCase))
                continue;
            if(best == null || row.ToolTier > best.ToolTier ||
               (row.ToolTier == best.ToolTier && row.GatherMultiplier > best.GatherMultiplier))
                best = row;
        }
        tier = best?.ToolTier ?? 0;
        return best;
    }

    public bool HasTool(string toolKind, int minTier, out ItemDataComponent? tool)
    {
        tool = GetBestTool(toolKind, out var tier);
        return tool != null && tier >= minTier;
    }

    public ItemDataComponent? GetBestWeapon()
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        ItemDataComponent? best = null;
        foreach(var kvp in _counts)
        {
            if(kvp.Value <= 0)
                continue;
            var row = SurvivalRuntimeUtil.FindRow<ItemDataComponent>(scene, "Items", kvp.Key);
            if(row == null || !string.Equals(row.Kind, "Weapon", StringComparison.OrdinalIgnoreCase))
                continue;
            if(best == null || row.Damage > best.Damage ||
               (row.Damage == best.Damage && row.ToolTier > best.ToolTier))
                best = row;
        }
        return best;
    }

    public List<(string Name, int Count)> GetItemsSnapshot()
    {
        EnsureStarted();
        return _counts
            .Where(kvp => kvp.Value > 0)
            .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kvp => (kvp.Key, kvp.Value))
            .ToList();
    }

    public int DistinctItemCount => GetItemsSnapshot().Count;

    public int TotalItemCount => _counts.Values.Where(v => v > 0).Sum();

    /// <summary>Clears the inventory and optional items (tests / future New World flow).</summary>
    public void ResetInventory(IEnumerable<(string Name, int Count)>? items = null)
    {
        _counts.Clear();
        if(items == null)
        {
            AddItem("WoodAxe", 1);
            return;
        }
        foreach(var (name, count) in items)
            AddItem(name, count);
    }
}
