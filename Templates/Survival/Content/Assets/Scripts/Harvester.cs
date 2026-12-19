#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Player-side harvesting and melee controller. Drives the Interact/Attack
/// input actions against the nearest same-level resource node or enemy,
/// enforces tool kind/tier gating from <c>Resources.database</c>, applies
/// <c>Stats.database</c> GatherYield / DamageMult, and ticks node respawns.
/// </summary>
public class Harvester : ScriptComponent
{
    public float InteractRadius { get; set; } = 40f;
    public float AttackRange { get; set; } = 36f;
    public float AttackCooldownSeconds { get; set; } = 0.35f;
    public int XpPerHit { get; set; } = 2;
    public int XpPerDeplete { get; set; } = 4;

    public string LastGatherMessage { get; private set; } = string.Empty;
    public string LastAttackMessage { get; private set; } = string.Empty;
    public int GatherSuccessCount { get; private set; }
    public int GatherFailureCount { get; private set; }
    public int AttacksPerformed { get; private set; }

    private float FrameDt => DeltaTime;
    private float _attackCooldown;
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

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        EnsureStarted();

        // Professional shell (plan doc 35 §8): gathering and respawn timers
        // freeze while the pause overlay owns gameplay.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        TickRespawns(scene);

        if(_attackCooldown > 0f)
            _attackCooldown = MathF.Max(0f, _attackCooldown - FrameDt);

        if(Input.WasPressed("Interact"))
        {
            var node = FindNearestNode(scene, InteractRadius);
            if(node != null)
                TryGather(node);
        }

        if(Input.WasPressed("Attack") && _attackCooldown <= 0f)
        {
            var enemy = FindNearestEnemy(scene, AttackRange);
            if(enemy != null && TryAttack(enemy))
            {
                _attackCooldown = AttackCooldownSeconds;
                AttacksPerformed++;
            }
        }
    }

    private void TickRespawns(GameScene scene)
    {
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var node = entity.GetComponent<ResourceNodeComponent>();
            if(node == null || !node.IsDepleted)
                continue;

            node.RespawnRemaining -= FrameDt;
            if(node.RespawnRemaining > 0f)
                continue;

            node.IsDepleted = false;
            node.CurrentHp = node.MaxHp;
            node.RespawnRemaining = 0f;
            var transform = entity.GetComponent<TransformComponent>();
            if(transform != null)
                transform.Scale = Vector2.One;
        }
    }

    private GameObject? FindNearestNode(GameScene scene, float radius)
    {
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        if(player == null || player.GetComponent<TransformComponent>() == null)
            return null;

        var playerZ = SurvivalRuntimeUtil.GetPlayerZ(scene);
        var playerPos = SurvivalRuntimeUtil.GetPlayerLogicalPosition(scene);

        GameObject? best = null;
        var bestDistanceSq = radius * radius;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed || entity.Name.StartsWith("Resource_", StringComparison.Ordinal) == false)
                continue;
            var node = entity.GetComponent<ResourceNodeComponent>();
            if(node == null || node.IsDepleted || node.Z != playerZ)
                continue;
            if(entity.GetComponent<TransformComponent>() == null)
                continue;
            var entityPos = SurvivalRuntimeUtil.GetEntityLogicalPosition(entity);
            var distanceSq = Vector2.DistanceSquared(playerPos, entityPos);
            if(distanceSq <= bestDistanceSq)
            {
                bestDistanceSq = distanceSq;
                best = entity;
            }
        }
        return best;
    }

    private GameObject? FindNearestEnemy(GameScene scene, float radius)
    {
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        if(player == null || player.GetComponent<TransformComponent>() == null)
            return null;

        var playerZ = SurvivalRuntimeUtil.GetPlayerZ(scene);
        var playerPos = SurvivalRuntimeUtil.GetPlayerLogicalPosition(scene);

        GameObject? best = null;
        var bestDistanceSq = radius * radius;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var brain = entity.GetComponent<EnemyBrain>();
            if(brain == null || brain.IsDead || brain.Z != playerZ)
                continue;
            if(entity.GetComponent<TransformComponent>() == null)
                continue;
            var entityPos = SurvivalRuntimeUtil.GetEntityLogicalPosition(entity);
            var distanceSq = Vector2.DistanceSquared(playerPos, entityPos);
            if(distanceSq <= bestDistanceSq)
            {
                bestDistanceSq = distanceSq;
                best = entity;
            }
        }
        return best;
    }

    /// <summary>
    /// Attempts to strike a resource node with the best matching tool. Enforces
    /// the row's tool-kind/tier requirement, reduces HP by tool damage, grants
    /// yield + XP on depletion and starts the respawn timer.
    /// </summary>
    public bool TryGather(GameObject? nodeEntity)
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        if(scene == null || nodeEntity == null)
            return false;

        var node = nodeEntity.GetComponent<ResourceNodeComponent>();
        if(node == null || node.IsDepleted)
        {
            LastGatherMessage = "Nothing left to gather";
            return false;
        }

        var row = SurvivalRuntimeUtil.FindRow<ResourceNodeDataComponent>(scene, "Resources", node.RowName);
        if(row == null)
        {
            LastGatherMessage = $"Missing resource row '{node.RowName}'";
            GatherFailureCount++;
            return false;
        }

        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        var stats = SurvivalRuntimeUtil.FindComponent<StatsController>(scene);
        if(inventory == null)
        {
            LastGatherMessage = "Inventory unavailable";
            GatherFailureCount++;
            return false;
        }

        var requiredKind = (row.RequiredToolKind ?? string.Empty).Trim();
        var anyKind = requiredKind.Length == 0 ||
                      string.Equals(requiredKind, "Any", StringComparison.OrdinalIgnoreCase);

        ItemDataComponent? tool = null;
        var toolTier = 0;
        if(row.RequiredToolTier > 0 || !anyKind)
        {
            tool = inventory.GetBestTool(anyKind ? null : requiredKind, out toolTier);
            if(tool == null || toolTier < row.RequiredToolTier)
            {
                var kindLabel = anyKind ? "tool" : requiredKind;
                LastGatherMessage = $"{row.DisplayName} requires {kindLabel} tier {row.RequiredToolTier} (have tier {toolTier})";
                GatherFailureCount++;
                return false;
            }
        }
        else if(!anyKind)
        {
            tool = inventory.GetBestTool(requiredKind, out toolTier);
        }

        // Tier gates harvest damage too: higher tier tools hit harder and yield more.
        var toolDamage = tool != null ? MathF.Max(1f, tool.GatherMultiplier) : 1f;
        var tierBonus = 1f + Math.Max(0, toolTier - row.RequiredToolTier) * 0.15f;
        var damage = MathF.Max(1f, toolDamage * tierBonus);
        node.CurrentHp -= damage;

        if(node.CurrentHp > 0f)
        {
            stats?.AddXp(XpPerHit);
            LastGatherMessage = $"Hit {row.DisplayName} ({node.CurrentHp:0.##}/{node.MaxHp:0.##})";
            GatherSuccessCount++;
            PlaySfx(scene, "SfxChop");
            return true;
        }

        node.CurrentHp = 0f;
        node.IsDepleted = true;
        node.RespawnRemaining = MathF.Max(0.1f, row.RespawnSeconds);
        var transform = nodeEntity.GetComponent<TransformComponent>();
        if(transform != null)
            transform.Scale = Vector2.Zero;

        var gatherYield = stats?.GatherYield ?? 1f;
        var yieldCount = Math.Max(1, (int)MathF.Round(row.YieldCount * gatherYield * tierBonus));
        inventory.AddItem(row.YieldItem, yieldCount);
        stats?.AddXp(XpPerDeplete);
        LastGatherMessage = $"Gathered {yieldCount} {row.YieldItem}";
        GatherSuccessCount++;
        PlaySfx(scene, "SfxMine");
        return true;
    }

    /// <summary>Attacks an enemy with the best owned weapon scaled by DamageMult.</summary>
    public bool TryAttack(GameObject? enemyEntity)
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        if(scene == null || enemyEntity == null)
            return false;

        var brain = enemyEntity.GetComponent<EnemyBrain>();
        if(brain == null || brain.IsDead)
            return false;

        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        var stats = SurvivalRuntimeUtil.FindComponent<StatsController>(scene);
        var weapon = inventory?.GetBestWeapon();
        var baseDamage = weapon?.Damage ?? 2;
        var damageMult = stats?.DamageMult ?? 1f;
        var damage = Math.Max(1, (int)MathF.Round(baseDamage * damageMult));
        var killed = brain.TakeDamage(damage);
        LastAttackMessage = killed
            ? $"Defeated {brain.RowName} for {brain.XpReward} XP"
            : $"Hit {brain.RowName} for {damage} ({brain.CurrentHp}/{brain.MaxHp})";
        PlaySfx(scene, "SfxCombat");
        return true;
    }

    private static void PlaySfx(GameScene scene, string entityName)
    {
        var audio = SurvivalRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<AudioComponent>();
        audio?.Play();
    }
}
