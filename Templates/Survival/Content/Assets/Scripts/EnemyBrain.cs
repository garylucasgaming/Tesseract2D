#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Gameplay.Pathfinding;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Enemy brain for natural fauna and night-raid packs on the layered Survival
/// world. Movement runs over the template's layered navigation grid
/// (<see cref="SurvivalWorldSource.GetNavigationGrid"/>) with logical
/// positions/z so agents path/chase correctly even on layers away from the
/// currently viewed slice stack; crossing z levels uses slope cells flagged
/// <see cref="TileDataComponent.IsSlope"/>. Ticked by <see cref="WorldGen"/>.
/// </summary>
public class EnemyBrain : GameComponent
{
    public string RowName { get; set; } = "Raider";
    public int Z { get; set; }
    public bool NightRaid { get; set; }
    public bool ChaseWhileOffLevel { get; set; }

    public int CurrentHp => _currentHp;
    public int MaxHp => _maxHp;
    public bool IsDead => _dead;
    public int XpReward { get { EnsureConfigured(); return _row?.XpReward ?? 0; } }
    public SurvivalEnemyDataComponent? Row { get { EnsureConfigured(); return _row; } }
    public string LastMessage { get; private set; } = string.Empty;
    public List<LayeredCell> CurrentPath { get; private set; } = new();
    public int PathCellCount => CurrentPath.Count;
    public int PathIndex => _pathIndex;

    private SurvivalEnemyDataComponent? _row;
    private int _currentHp;
    private int _maxHp;
    private bool _dead;
    private bool _configured;
    private float _repathTimer;
    private float _attackTimer;
    private bool _forcedTargetActive;
    private Vector2 _forcedTarget;
    private int _forcedTargetZ;
    private List<LayeredCell> _path = new();
    private int _pathIndex;

    public EnemyBrain()
    {
        isEnabled = true;
    }

    private void EnsureConfigured()
    {
        if(_configured)
            return;
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;

        var row = SurvivalRuntimeUtil.FindRow<SurvivalEnemyDataComponent>(scene, "Enemies", RowName);
        if(row == null)
            return;

        _configured = true;
        _row = row;
        _maxHp = Math.Max(1, row.MaxHp);
        _currentHp = _maxHp;
        _dead = false;

        var sprite = gameObject!.GetComponent<SpriteComponent>();
        if(sprite != null)
        {
            sprite.SpriteSheetPath = string.IsNullOrWhiteSpace(row.IconSheet) ? "units" : row.IconSheet;
            sprite.SliceIndex = row.IconSlice;
            sprite.Colour = SurvivalRuntimeUtil.ToSpriteColour(row.TintR, row.TintG, row.TintB);
        }

        var zLevel = gameObject.GetComponent<ZLevelComponent>();
        if(zLevel == null)
        {
            zLevel = gameObject.AddComponent<ZLevelComponent>();
            zLevel.Z = Z;
            zLevel.LogicalPosition = SurvivalRuntimeUtil.GetEntityLogicalPosition(gameObject);
        }
        else
        {
            Z = zLevel.Z;
        }
    }

    /// <summary>Ticked by WorldGen.Update each play frame (one brain per spawned enemy).</summary>
    public void Tick(float deltaTime)
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;
        EnsureConfigured();
        if(_dead || _row == null || gameObject == null)
            return;

        if(_attackTimer > 0f)
            _attackTimer = MathF.Max(0f, _attackTimer - deltaTime);
        if(_repathTimer > 0f)
            _repathTimer = MathF.Max(0f, _repathTimer - deltaTime);

        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        var zLevel = gameObject.GetComponent<ZLevelComponent>();
        if(source == null || zLevel == null)
            return;
        Z = zLevel.Z;
        var logical = zLevel.LogicalPosition;
        var myZ = zLevel.Z;

        var stats = SurvivalRuntimeUtil.FindComponent<StatsController>(scene);
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        var playerZ = player?.GetComponent<ZLevelComponent>();

        Vector2 targetLogical = logical;
        var targetZ = myZ;
        var hasTarget = false;
        var targetIsPlayer = false;

        if(_forcedTargetActive)
        {
            targetLogical = _forcedTarget;
            targetZ = _forcedTargetZ;
            hasTarget = true;
        }
        else if(playerZ != null && playerZ.Z == myZ)
        {
            var distance = Vector2.Distance(logical, playerZ.LogicalPosition);
            var attackRange = _row.AttackRange > 0f ? _row.AttackRange : 22f;
            if(distance <= attackRange)
            {
                ClearPath();
                if(_attackTimer <= 0f)
                {
                    stats?.TakeDamage(_row.Damage);
                    _attackTimer = MathF.Max(0.1f, _row.AttackCooldown);
                    LastMessage = $"Attacked player for {_row.Damage}";
                    SurvivalRuntimeUtil.FindEntity(scene, "SfxHurt")?.GetComponent<AudioComponent>()?.Play();
                }
                return;
            }

            var aggroRadius = _row.AggroRadius > 0f ? _row.AggroRadius : 180f;
            if(!NightRaid && distance > aggroRadius)
            {
                ClearPath();
                return;
            }

            targetLogical = playerZ.LogicalPosition;
            targetZ = myZ;
            targetIsPlayer = true;
            hasTarget = true;
        }
        else if(NightRaid)
        {
            // Player is on another real z: raiders linger at the nearest slope
            // entrance on their own layer rather than teleporting layers.
            var slope = GetNearestSlopeLogical(source, myZ, logical);
            if(slope == null)
            {
                ClearPath();
                return;
            }
            targetLogical = slope.Value;
            targetZ = myZ;
            hasTarget = true;
        }

        if(!hasTarget)
        {
            ClearPath();
            return;
        }

        if(_repathTimer <= 0f || _path.Count == 0 || _pathIndex >= _path.Count)
        {
            var startCell = source.WorldToCell(logical);
            var targetCell = source.WorldToCell(targetLogical);
            if(targetCell == null)
            {
                ClearPath();
                return;
            }
            var navigation = source.GetNavigationGrid();
            if(!source.IsWalkable(targetCell.Value.X, targetCell.Value.Y, targetZ))
            {
                var nearest = navigation.FindNearestWalkable(targetCell.Value.X, targetCell.Value.Y, targetZ, 3);
                if(nearest == null)
                {
                    ClearPath();
                    return;
                }
                targetCell = new Point(nearest.Value.X, nearest.Value.Y);
            }
            if(startCell == null || !source.IsWalkable(startCell.Value.X, startCell.Value.Y, myZ))
            {
                ClearPath();
                return;
            }

            var path = navigation.FindPath(
                new LayeredCell(startCell.Value.X, startCell.Value.Y, myZ),
                new LayeredCell(targetCell.Value.X, targetCell.Value.Y, targetZ));
            if(path == null || path.Count == 0)
            {
                ClearPath();
                _repathTimer = 0.5f;
                return;
            }
            _path = path;
            CurrentPath = new List<LayeredCell>(path);
            _pathIndex = 0;
            _repathTimer = 0.5f;
        }

        StepMovement(scene, source, zLevel, deltaTime);
        if(targetIsPlayer && Vector2.Distance(zLevel.LogicalPosition, targetLogical) <= 20f)
            ClearPath();
    }

    private void StepMovement(
        GameScene scene,
        SurvivalWorldSource source,
        ZLevelComponent zLevel,
        float deltaTime)
    {
        if(_path.Count == 0 || _pathIndex >= _path.Count)
            return;

        var speed = _row != null && _row.MoveSpeed > 0f ? _row.MoveSpeed : 50f;
        var remaining = speed * deltaTime;
        var logical = zLevel.LogicalPosition;
        while(remaining > 0f && _pathIndex < _path.Count)
        {
            var waypoint = _path[_pathIndex];
            var target = SurvivalRuntimeUtil.LogicalCellCenter(waypoint.X, waypoint.Y, source.TileSize);
            var delta = target - logical;
            var distance = delta.Length();
            if(distance <= 0.001f)
            {
                zLevel.Z = waypoint.Z;
                Z = zLevel.Z;
                _pathIndex++;
                continue;
            }
            var step = MathF.Min(remaining, distance);
            logical += delta / distance * step;
            remaining -= step;
            if(step >= distance - 0.001f)
            {
                logical = target;
                zLevel.Z = waypoint.Z;
                Z = zLevel.Z;
                _pathIndex++;
            }
        }
        zLevel.LogicalPosition = logical;
        SurvivalRuntimeUtil.ApplyDisplay(scene, gameObject, zLevel.Z, logical);
    }

    private static Vector2? GetNearestSlopeLogical(SurvivalWorldSource source, int z, Vector2 near)
    {
        if(source.SlopeColumns.Count == 0)
            return null;
        var nearest = source.SlopeColumns
            .OrderBy(cell => Vector2.DistanceSquared(near, source.CellCenter(cell.X, cell.Y)))
            .First();
        return source.CellCenter(nearest.X, nearest.Y);
    }

    private void ClearPath()
    {
        _path.Clear();
        CurrentPath = new List<LayeredCell>();
        _pathIndex = 0;
    }

    /// <summary>Makes this agent move to an explicit logical target on its own layer.</summary>
    public void SetForcedTarget(Vector2 logicalTarget)
    {
        _forcedTarget = logicalTarget;
        _forcedTargetZ = Z;
        _forcedTargetActive = true;
        _repathTimer = 0f;
        _path.Clear();
        _pathIndex = 0;
    }

    public void SetForcedTarget(Vector2 logicalTarget, int z)
    {
        _forcedTarget = logicalTarget;
        _forcedTargetZ = z;
        _forcedTargetActive = true;
        _repathTimer = 0f;
        _path.Clear();
        _pathIndex = 0;
    }

    public void ClearForcedTarget()
    {
        _forcedTargetActive = false;
    }

    /// <summary>Applies damage; returns true when the enemy dies. Death grants loot + XP.</summary>
    public bool TakeDamage(int amount)
    {
        EnsureConfigured();
        if(_dead)
            return false;
        if(amount <= 0)
            return false;

        _currentHp = Math.Max(0, _currentHp - amount);
        if(_currentHp > 0)
        {
            LastMessage = $"Took {amount} damage ({_currentHp}/{_maxHp})";
            return false;
        }

        _dead = true;
        LastMessage = $"Defeated ({_row?.DisplayName})";
        DropLootAndXp();
        gameObject?.Destroy();
        return true;
    }

    private void DropLootAndXp()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null || _row == null)
            return;

        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        if(inventory != null && _row.LootItems != null)
        {
            for(var i = 0; i < _row.LootItems.Count; i++)
            {
                var count = _row.LootCounts != null && i < _row.LootCounts.Count ? _row.LootCounts[i] : 1;
                inventory.AddItem(_row.LootItems[i], count);
            }
        }

        SurvivalRuntimeUtil.FindComponent<StatsController>(scene)?.AddXp(_row.XpReward);
    }
}
