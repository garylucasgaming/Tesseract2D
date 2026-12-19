#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;

/// <summary>
/// Tech-tree state for the Survival template. The tree is pure
/// <c>Tech.database</c> data: rows carry cost, prerequisites, branch and the
/// recipe/building names they unlock. Level-ups grant tech points through
/// <see cref="StatsController"/> and <see cref="Purchase"/> enforces every
/// prerequisite.
/// </summary>
public class TechController : ScriptComponent
{
    private readonly HashSet<string> _purchased = new(StringComparer.OrdinalIgnoreCase);
    private int _techPoints;
    private bool _started;

    public int TechPoints => _techPoints;

    public IReadOnlyCollection<string> PurchasedTechs => _purchased;

    public string LastMessage { get; private set; } = string.Empty;

    public string SelectedTech { get; set; } = "BasicConstruction";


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

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        EnsureStarted();

        // Professional shell (plan doc 35 §8): tech points are spent only
        // through gameplay input, which the pause context disables.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        if(Input.WasPressed("CycleTech"))
            CycleSelectedTech();
        if(Input.WasPressed("BuyTech"))
            Purchase(SelectedTech);
    }

    public void CycleSelectedTech(int direction = 1)
    {
        var rows = GetAllTechRows();
        if(rows.Count == 0)
            return;
        var names = rows.Select(r => r.DisplayName).ToList();
        var current = names.FindIndex(n => string.Equals(n, SelectedTech, StringComparison.OrdinalIgnoreCase));
        var next = current < 0 ? 0 : (current + (direction >= 0 ? 1 : -1) + names.Count) % names.Count;
        SelectedTech = names[next];
        LastMessage = $"Selected tech: {SelectedTech}";
    }

    public void AddTechPoints(int amount)
    {
        EnsureStarted();
        if(amount <= 0)
            return;
        _techPoints += amount;
    }

    public bool IsPurchased(string? techName)
    {
        EnsureStarted();
        return !string.IsNullOrWhiteSpace(techName) && _purchased.Contains(techName!.Trim());
    }

    public TechDataComponent? GetRow(string? techName)
        => SurvivalRuntimeUtil.FindRow<TechDataComponent>(gameObject?.ContextScene, "Tech", techName);

    public List<TechDataComponent> GetAllTechRows()
    {
        var rows = SurvivalRuntimeUtil.AllRows<TechDataComponent>(gameObject?.ContextScene, "Tech", out _);
        return rows.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool ArePrerequisitesMet(TechDataComponent row)
    {
        if(row.Prerequisites == null)
            return true;
        return row.Prerequisites.All(IsPurchased);
    }

    public bool CanPurchase(string? techName, out string reason)
    {
        EnsureStarted();
        reason = string.Empty;
        var row = GetRow(techName);
        if(row == null)
        {
            reason = $"Unknown tech '{techName}'";
            return false;
        }
        if(IsPurchased(row.DisplayName))
        {
            reason = $"'{row.DisplayName}' already purchased";
            return false;
        }
        if(!ArePrerequisitesMet(row))
        {
            reason = $"Requires {string.Join(", ", row.Prerequisites)}";
            return false;
        }
        if(_techPoints < row.TechPointCost)
        {
            reason = $"Need {row.TechPointCost} tech point(s)";
            return false;
        }
        return true;
    }

    public bool Purchase(string? techName)
    {
        EnsureStarted();
        if(!CanPurchase(techName, out var reason))
        {
            LastMessage = reason;
            return false;
        }

        var row = GetRow(techName)!;
        _techPoints -= row.TechPointCost;
        _purchased.Add(row.DisplayName);
        LastMessage = $"Unlocked {row.Title}";
        return true;
    }

    /// <summary>True when any purchased tech row explicitly lists <paramref name="contentName"/> in Unlocks.</summary>
    public bool IsExplicitlyUnlocked(string? contentName)
    {
        EnsureStarted();
        if(string.IsNullOrWhiteSpace(contentName))
            return false;

        foreach(var tech in _purchased)
        {
            var row = GetRow(tech);
            if(row?.Unlocks != null && SurvivalRuntimeUtil.ContainsIgnoreCase(row.Unlocks, contentName))
                return true;
        }
        return false;
    }

    public bool IsRecipeUnlocked(string? recipeName)
    {
        EnsureStarted();
        var row = SurvivalRuntimeUtil.FindRow<RecipeDataComponent>(gameObject?.ContextScene, "Recipes", recipeName);
        if(row == null)
            return false;
        if(string.IsNullOrWhiteSpace(row.RequiredTech))
            return true;
        return IsPurchased(row.RequiredTech) || IsExplicitlyUnlocked(row.DisplayName);
    }

    public bool IsBuildingUnlocked(string? buildingName)
    {
        EnsureStarted();
        var row = SurvivalRuntimeUtil.FindRow<BuildingDataComponent>(gameObject?.ContextScene, "Buildings", buildingName);
        if(row == null)
            return false;
        if(string.IsNullOrWhiteSpace(row.RequiredTech))
            return true;
        return IsPurchased(row.RequiredTech) || IsExplicitlyUnlocked(row.DisplayName);
    }

    /// <summary>Formatting helper for the tech panel: status, cost, prerequisites and unlocks.</summary>
    public string DescribeRow(TechDataComponent row)
    {
        var status = IsPurchased(row.DisplayName) ? "OWNED" : CanPurchase(row.DisplayName, out _) ? "AVAILABLE" : "LOCKED";
        var prereq = row.Prerequisites == null || row.Prerequisites.Count == 0
            ? "none"
            : string.Join(", ", row.Prerequisites);
        var unlocks = row.Unlocks == null || row.Unlocks.Count == 0
            ? "-"
            : string.Join(", ", row.Unlocks);
        return $"[{status}] {row.Title} ({row.TechPointCost} TP) needs: {prereq} | unlocks: {unlocks}";
    }

    /// <summary>Test/future save helper.</summary>
    public void ResetTech()
    {
        _purchased.Clear();
        _techPoints = 0;
        LastMessage = string.Empty;
    }
}
