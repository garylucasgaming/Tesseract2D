#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Owns every live pickup: fixed arena pickup stations with respawn timers and
/// chance-table drops from enemy kills. Created by
/// <see cref="ArenaGameCoordinator"/> on the GameDirector entity (plain
/// GameComponent, ticked by the coordinator). Drop chances and station layout
/// are feel constants documented below — a drop-table row on the enemy/wave
/// data is a phase-3 data candidate.
/// </summary>
public class PickupSpawner : GameComponent
{
    // --- Fixed pickup stations (positions inside the arena rect; feel constants) ---
    private static readonly (string RowName, Vector2 Position, float RespawnSeconds)[] FixedStations =
    {
        ("Health", new Vector2(430f, -540f), 15f),
        ("Ammo_Shotgun", new Vector2(-650f, -180f), 15f),
        ("Ammo_SMG", new Vector2(600f, 260f), 15f),
        ("Ammo_Pistol", new Vector2(-430f, 540f), 15f),
    };

    // --- Kill-drop chance table (feel constants; phase-3 data candidates) ---
    public const float DropChanceHealth = 0.12f;
    public const float DropChanceAmmo = 0.10f;
    public const float DropChanceWeapon = 0.04f;
    public const float DropChanceUpgrade = 0.03f;

    public int LivePickupCount => _pickups.Count;

    private readonly List<ArenaPickupComponent> _pickups = new();
    private readonly List<float> _stationRespawnTimers = new();
    private readonly List<bool> _stationEmpty = new();
    private Random _random = new();

    private void EnsureStations()
    {
        while(_stationEmpty.Count < FixedStations.Length)
        {
            var index = _stationEmpty.Count;
            _stationEmpty.Add(false);
            _stationRespawnTimers.Add(0f);
            SpawnPickup(FixedStations[index].RowName, FixedStations[index].Position);
        }
    }

    /// <summary>Spawns a pickup entity bound to a Pickups.database row.</summary>
    public ArenaPickupComponent? SpawnPickup(string rowName, Vector2 position)
    {
        var scene = gameObject?.ContextScene;
        var row = ArenaRuntimeUtil.FindRow<ArenaPickupDataComponent>(scene, "Pickups", rowName);
        if(scene == null || row == null)
        {
            Log.Info($"[Arena] PickupSpawner: unknown pickup row '{rowName}'");
            return null;
        }

        var entity = scene.Spawn($"Pickup_{row.DisplayName}", position.X, position.Y, true);
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(ArenaVisuals.PickupSize, ArenaVisuals.PickupSize);
            transform.WorldPosition = position;
        }

        var pickup = entity.AddComponent<ArenaPickupComponent>();
        pickup.RowName = row.DisplayName;
        pickup.Configure();
        EnemySpawner.BindSprite(entity, row.PickupSprite, scene, DrawLayer.Background, ArenaVisuals.DepthPickup);
        // Networking: pickup entities replicate (transform + synced sprite
        // appearance); the apply logic stays server-side and consumption is a
        // despawn broadcast.
        ArenaNetIdentity.AttachReplication(
            entity, ArenaNetIdentity.KindPickup, -1, 1f,
            nameof(TransformComponent), nameof(ArenaNetIdentity), nameof(SpriteComponent));
        _pickups.Add(pickup);
        // Gentle looping sparkle on the pickup (fixed stations re-create it on
        // re-arm; ArenaParticles removes it when the pickup is consumed).
        ArenaParticles.AttachPickupSparkle(scene, pickup);
        return pickup;
    }

    /// <summary>Kill-drop hook (called by WaveDirector.OnEnemyDied via the coordinator).</summary>
    public void MaybeSpawnDrop(Vector2 position)
    {
        var roll = _random.NextDouble();
        if(roll < DropChanceHealth)
        {
            SpawnPickup("Health", position);
            return;
        }
        if(roll < DropChanceHealth + DropChanceAmmo)
        {
            var ammoRow = PickRandomAmmoRow();
            if(ammoRow != null)
                SpawnPickup(ammoRow, position);
            return;
        }
        if(roll < DropChanceHealth + DropChanceAmmo + DropChanceWeapon)
        {
            SpawnPickup(_random.Next(2) == 0 ? "Weapon_Shotgun" : "Weapon_SMG", position);
            return;
        }
        if(roll < DropChanceHealth + DropChanceAmmo + DropChanceWeapon + DropChanceUpgrade)
        {
            var upgrades = new[] { "Upgrade_Pierce", "Upgrade_Explosive", "Upgrade_Enlarged" };
            SpawnPickup(upgrades[_random.Next(upgrades.Length)], position);
        }
    }

    private string? PickRandomAmmoRow()
    {
        var rows = ArenaRuntimeUtil.AllRows<ArenaPickupDataComponent>(gameObject?.ContextScene, "Pickups");
        var ammoRows = rows
            .Where(r => string.Equals(r.PickupKind, "Ammo", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.DisplayName)
            .ToList();
        if(ammoRows.Count == 0)
            return null;
        return ammoRows[_random.Next(ammoRows.Count)];
    }

    /// <summary>Ticked by ArenaGameCoordinator: lifetimes, pickups, station respawns.</summary>
    public void Tick(float deltaTime, IReadOnlyList<PlayerController> players)
    {
        var scene = gameObject?.ContextScene;
        if(!ArenaRuntimeUtil.IsPlaying(scene))
            return;
        EnsureStations();

        for(var i = _pickups.Count - 1; i >= 0; i--)
        {
            var pickup = _pickups[i];
            if(pickup.gameObject == null || pickup.gameObject._isDestroyed)
            {
                _pickups.RemoveAt(i);
                continue;
            }
            if(pickup.Tick(deltaTime, players))
            {
                // Consumed or expired: either way a fixed station must re-arm
                // its respawn timer (drops just disappear).
                ArenaParticles.DetachPickupSparkle(pickup);
                OnStationVacated(pickup.RowName, pickup.Position);
                pickup.gameObject.Destroy();
                _pickups.RemoveAt(i);
            }
        }

        for(var i = 0; i < FixedStations.Length; i++)
        {
            if(!_stationEmpty[i])
                continue;
            _stationRespawnTimers[i] -= deltaTime;
            if(_stationRespawnTimers[i] > 0f)
                continue;
            _stationEmpty[i] = false;
            SpawnPickup(FixedStations[i].RowName, FixedStations[i].Position);
        }
    }

    /// <summary>Marks the fixed station at this position empty so it starts its
    /// respawn timer (consumption and lifetime expiry both go through here).</summary>
    public void OnStationVacated(string rowName, Vector2 position)
    {
        for(var i = 0; i < FixedStations.Length; i++)
        {
            var station = FixedStations[i];
            if(!string.Equals(station.RowName, rowName, StringComparison.OrdinalIgnoreCase))
                continue;
            if(Vector2.DistanceSquared(station.Position, position) > 1f)
                continue;
            if(_stationEmpty[i])
                continue; // already re-arming (drop spawned on top of a station)
            _stationEmpty[i] = true;
            _stationRespawnTimers[i] = station.RespawnSeconds;
            return;
        }
    }

    /// <summary>Called by ArenaPickupComponent's owner path so fixed stations can respawn.</summary>
    public void OnPickupConsumed(ArenaPickupComponent pickup)
    {
        OnStationVacated(pickup.RowName, pickup.Position);
    }
}
