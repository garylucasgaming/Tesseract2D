#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;

/// <summary>
/// Character progression for the Survival template. XP feeds levels; each
/// level grants +1 tech point (forwarded to <see cref="TechController"/>) and
/// +2 stat points. Stat values are computed live from <c>Stats.database</c>
/// rows: StartingValue + allocatedPoints * PerPointGain.
/// </summary>
public class StatsController : ScriptComponent
{
    public int BaseXpToNext { get; set; } = 20;

    public int XpGrowthPerLevel { get; set; } = 15;

    public int StatPointsPerLevel { get; set; } = 2;

    public int TechPointsPerLevel { get; set; } = 1;

    private int _level = 1;
    private int _xp;
    private int _statPoints;
    private float _health;
    private bool _started;
    private readonly Dictionary<string, int> _allocated = new(StringComparer.OrdinalIgnoreCase);

    public int Level => _level;
    public int Xp => _xp;
    public int XpToNext => Math.Max(1, BaseXpToNext + (_level - 1) * XpGrowthPerLevel);
    public int StatPoints => _statPoints;
    public int TechPoints => SurvivalRuntimeUtil.FindComponent<TechController>(gameObject?.ContextScene)?.TechPoints ?? 0;
    public float Health => _health;
    public int MaxHealth => (int)MathF.Round(GetStatValue("MaxHealth", 100f));
    public float MoveSpeed => GetStatValue("MoveSpeed", 100f);
    public float GatherYield => GetStatValue("GatherYield", 1f);
    public float DamageMult => GetStatValue("DamageMult", 1f);
    public string LastMessage { get; private set; } = string.Empty;

    public string SelectedStat { get; set; } = "MaxHealth";


    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        if(_started)
            return;
        _started = true;
        _health = MaxHealth;
    }

    private void EnsureStarted()
    {
        if(!_started)
            Start();
        var max = MaxHealth;
        if(_health <= 0f)
            _health = max;
        else if(_health > max)
            _health = max;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        EnsureStarted();

        // Professional shell (plan doc 35 §8): stat selection/spending is
        // gameplay input, which the pause context disables.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        if(Input.WasPressed("CycleStat"))
            CycleSelectedStat();
        if(Input.WasPressed("SpendStat"))
            SpendStat(SelectedStat);
    }

    public void CycleSelectedStat(int direction = 1)
    {
        var rows = SurvivalRuntimeUtil.AllRows<StatDataComponent>(gameObject?.ContextScene, "Stats", out _)
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.DisplayName)
            .ToList();
        if(rows.Count == 0)
            return;
        var current = rows.FindIndex(n => string.Equals(n, SelectedStat, StringComparison.OrdinalIgnoreCase));
        var next = current < 0 ? 0 : (current + (direction >= 0 ? 1 : -1) + rows.Count) % rows.Count;
        SelectedStat = rows[next];
        LastMessage = $"Selected stat: {SelectedStat}";
    }

    private StatDataComponent? GetStatRow(string name)
        => SurvivalRuntimeUtil.FindRow<StatDataComponent>(gameObject?.ContextScene, "Stats", name);

    public float GetStatValue(string statName, float fallback = 0f)
    {
        var row = GetStatRow(statName);
        if(row == null)
            return fallback;
        var points = AllocatedPoints(statName);
        return row.StartingValue + points * row.PerPointGain;
    }

    public int AllocatedPoints(string statName)
    {
        foreach(var kvp in _allocated)
        {
            if(string.Equals(kvp.Key, statName, StringComparison.OrdinalIgnoreCase))
                return kvp.Value;
        }
        return 0;
    }

    public int AddXp(int amount)
    {
        EnsureStarted();
        if(amount <= 0)
            return 0;

        _xp += amount;
        var levelsGained = 0;
        while(_xp >= XpToNext)
        {
            _xp -= XpToNext;
            _level++;
            levelsGained++;
            _statPoints += StatPointsPerLevel;
            SurvivalRuntimeUtil.FindComponent<TechController>(gameObject?.ContextScene)?
                .AddTechPoints(TechPointsPerLevel);
            _health = Math.Min(MaxHealth, MaxHealth);
            LastMessage = $"Level {_level}! +{TechPointsPerLevel} tech point, +{StatPointsPerLevel} stat points";
        }
        return levelsGained;
    }

    public bool CanSpendStat(string statName, out string reason)
    {
        EnsureStarted();
        reason = string.Empty;
        var row = GetStatRow(statName);
        if(row == null)
        {
            reason = $"Unknown stat '{statName}'";
            return false;
        }
        if(_statPoints <= 0)
        {
            reason = "No stat points available";
            return false;
        }
        if(AllocatedPoints(row.DisplayName) >= row.Cap)
        {
            reason = $"'{row.DisplayName}' is capped";
            return false;
        }
        return true;
    }

    public bool SpendStat(string statName)
    {
        EnsureStarted();
        if(!CanSpendStat(statName, out var reason))
        {
            LastMessage = reason;
            return false;
        }

        var row = GetStatRow(statName)!;
        var before = GetStatValue(row.DisplayName);
        _allocated[row.DisplayName] = AllocatedPoints(row.DisplayName) + 1;
        _statPoints--;
        var after = GetStatValue(row.DisplayName);
        if(string.Equals(row.DisplayName, "MaxHealth", StringComparison.OrdinalIgnoreCase))
            _health = Math.Min(after, _health + (after - before));
        LastMessage = $"{row.DisplayName} +1 ({after:0.##})";
        return true;
    }

    public void TakeDamage(int amount)
    {
        EnsureStarted();
        if(amount <= 0)
            return;
        _health = Math.Max(0f, _health - amount);
        if(_health <= 0f)
        {
            // Death rule (doc 35 §6.4, deterministic): at 0 HP the player
            // respawns at the world's spawn cell on the surface layer with
            // full health. Penalty: half of the XP accumulated toward the
            // current level is lost; levels, stat/tech points and inventory
            // are kept.
            _xp /= 2;
            _health = MaxHealth;
            Deaths++;
            RespawnAtWorldSpawn();
            LastMessage = $"Defeated! Respawned at camp (deaths: {Deaths}); lost half of current XP";
        }
    }

    /// <summary>Times the player was defeated and respawned by the death rule.</summary>
    public int Deaths { get; private set; }

    /// <summary>
    /// Places the player at <see cref="WorldGen.SpawnCell"/> on the surface
    /// layer (mirrors WorldGen's spawn placement) and stops any active move
    /// order.
    /// </summary>
    private void RespawnAtWorldSpawn()
    {
        var scene = gameObject?.ContextScene;
        var worldGen = SurvivalRuntimeUtil.FindComponent<WorldGen>(scene);
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        var source = worldGen?.Source;
        if(worldGen == null || player == null || source == null)
            return;

        var spawnCell = worldGen.SpawnCell;
        var logical = source.CellCenter(spawnCell.X, spawnCell.Y);
        var zLevel = player.GetComponent<ZLevelComponent>() ?? player.AddComponent<ZLevelComponent>();
        zLevel.Z = SurvivalWorldSource.SurfaceZ;
        zLevel.LogicalPosition = logical;
        SurvivalRuntimeUtil.ApplyDisplay(scene, player, SurvivalWorldSource.SurfaceZ, logical);
        SurvivalRuntimeUtil.FindComponent<ClickMoveController>(scene)?.Stop();
    }

    public void Heal(int amount)
    {
        EnsureStarted();
        if(amount <= 0)
            return;
        _health = Math.Min(MaxHealth, _health + amount);
    }

    public List<(StatDataComponent Row, int Allocated, float Value)> GetStatSnapshot()
    {
        EnsureStarted();
        var rows = SurvivalRuntimeUtil.AllRows<StatDataComponent>(gameObject?.ContextScene, "Stats", out _);
        return rows
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(r => (r, AllocatedPoints(r.DisplayName), GetStatValue(r.DisplayName)))
            .ToList();
    }

    public void ResetProgress()
    {
        _level = 1;
        _xp = 0;
        _statPoints = 0;
        _allocated.Clear();
        _health = MaxHealth;
        LastMessage = string.Empty;
    }
}
