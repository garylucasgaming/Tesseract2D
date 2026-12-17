#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;

/// <summary>
/// Night raid director for the Survival template. At nightfall it spawns a
/// pack of <c>NightRaid</c> enemy rows from <c>Enemies.database</c> at the
/// Surface logical layer (z7) edge in logical cell space; each raider's
/// <see cref="EnemyBrain"/> layered-paths toward the player's real layer, with
/// walls/cell edits invalidating the world's cached navigation grid.
/// </summary>
public class RaidDirector : ScriptComponent
{
    public int PackSize { get; set; } = 3;
    public int RaidNumber { get; private set; }
    public bool RaidSpawnedThisNight { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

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

    public List<EnemyBrain> GetActiveRaiders()
    {
        var scene = gameObject?.ContextScene;
        var result = new List<EnemyBrain>();
        if(scene?.Entities == null)
            return result;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var brain = entity.GetComponent<EnemyBrain>();
            if(brain != null && brain.NightRaid && !brain.IsDead)
                result.Add(brain);
        }
        return result;
    }

    public int ActiveRaiderCount => GetActiveRaiders().Count;

    /// <summary>Called by DayNightCycle when the clock crosses NightStart.</summary>
    public void OnNightfall()
    {
        EnsureStarted();
        if(RaidSpawnedThisNight)
            return;
        SpawnRaid();
    }

    /// <summary>Called by DayNightCycle when the clock crosses back into day.</summary>
    public void NotifyDawn()
    {
        EnsureStarted();
        RaidSpawnedThisNight = false;
    }

    public int SpawnRaid()
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return 0;

        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        if(source == null)
        {
            LastMessage = "No world source for raid spawn";
            return 0;
        }

        var raidRows = SurvivalRuntimeUtil.AllRows<SurvivalEnemyDataComponent>(scene, "Enemies", out _)
            .Where(r => r.NightRaid)
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if(raidRows.Count == 0)
        {
            LastMessage = "No night-raid enemy rows";
            return 0;
        }

        const int surfaceZ = SurvivalWorldSource.SurfaceZ;
        var spawnCell = FindEdgeSpawnCell(source, surfaceZ);
        var spawned = 0;
        var used = new HashSet<Point>();
        for(var i = 0; i < Math.Max(1, PackSize); i++)
        {
            var row = raidRows[i % raidRows.Count];
            var desired = new Point(
                Math.Max(0, spawnCell.X),
                Math.Clamp(spawnCell.Y + i - (PackSize - 1) / 2, 1, source.Height - 2));
            var found = FindWalkableNear(source, surfaceZ, desired, used);
            if(found == null)
                continue;
            var cell = found.Value;
            used.Add(cell);
            var logical = source.CellCenter(cell.X, cell.Y);
            var enemy = SurvivalRuntimeUtil.SpawnEnemy(scene, row.DisplayName, logical, surfaceZ, true);
            if(enemy != null)
                spawned++;
        }

        RaidNumber++;
        RaidSpawnedThisNight = true;
        LastMessage = spawned > 0 ? $"Raid {RaidNumber}: {spawned} raiders spawned" : "Raid failed to find spawn cells";
        return spawned;
    }

    private static Point? FindWalkableNear(SurvivalWorldSource source, int z, Point desired, HashSet<Point> used)
    {
        Point? best = null;
        var bestDistance = float.MaxValue;
        for(var dy = -6; dy <= 6; dy++)
        {
            for(var dx = -6; dx <= 6; dx++)
            {
                var x = desired.X + dx;
                var y = desired.Y + dy;
                if(x < 0 || x >= source.Width || y < 0 || y >= source.Height)
                    continue;
                if(used.Contains(new Point(x, y)) || !source.IsWalkable(x, y, z) || source.IsSlope(x, y, z))
                    continue;
                var distance = dx * dx + dy * dy;
                if(distance < bestDistance)
                {
                    bestDistance = distance;
                    best = new Point(x, y);
                }
            }
        }
        return best;
    }

    private static Point FindEdgeSpawnCell(SurvivalWorldSource source, int z)
    {
        var midY = source.Height / 2;
        for(var x = source.Width - 2; x >= 1; x--)
        {
            for(var offset = 0; offset < source.Height / 2; offset++)
            {
                foreach(var y in new[] { midY + offset, midY - offset })
                {
                    if(y <= 0 || y >= source.Height - 1)
                        continue;
                    var tile = source.GetTile(x, y, z);
                    if(tile == null || tile.hasCollider || tile.IsSlope)
                        continue;
                    if(SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, "water") ||
                       SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, "lava"))
                        continue;
                    if(source.IsWalkable(x, y, z))
                        return new Point(x, y);
                }
            }
        }
        return new Point(Math.Max(0, source.Width - 2), midY);
    }
}
