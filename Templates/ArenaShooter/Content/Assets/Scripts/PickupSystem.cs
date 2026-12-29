#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Per-pickup behavior on a runtime-spawned scene entity. Binds a
/// <c>Pickups.database</c> row (<see cref="ArenaPickupDataComponent"/>) and
/// applies it to the first player that touches it: health restore, ammo add
/// (per AmmoType), weapon grant (switch weapon, or top up ammo when the weapon
/// is already held), or upgrade apply (sets the player weapon's active
/// UpgradeModifier). Ticked by <see cref="PickupSpawner"/>.
/// </summary>
public class ArenaPickupComponent : GameComponent
{
    /// <summary>Extra reach beyond player body radius + pickup half-size so
    /// touching the visible sprite edge reliably collects (world units).</summary>
    public const float PickupCollectMargin = 6f;

    public string RowName { get; set; } = "";

    public ArenaPickupDataComponent? Row { get; private set; }
    public float RemainingLifetime { get; private set; }
    public bool Consumed { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    private bool _configured;

    public Vector2 Position
        => gameObject?.GetComponent<TransformComponent>()?.WorldPosition ?? Vector2.Zero;

    public void Configure()
    {
        if(_configured)
            return;
        var scene = gameObject?.ContextScene;
        var row = ArenaRuntimeUtil.FindRow<ArenaPickupDataComponent>(scene, "Pickups", RowName);
        if(row == null)
        {
            LastMessage = $"No Pickups row '{RowName}'";
            return;
        }

        Row = row;
        _configured = true;
        RemainingLifetime = MathF.Max(1f, row.Lifetime);

        var transform = gameObject?.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(ArenaVisuals.PickupSize, ArenaVisuals.PickupSize);
        }
    }

    /// <summary>Ticked by PickupSpawner; returns true when the pickup should be destroyed.</summary>
    public bool Tick(float deltaTime, System.Collections.Generic.IReadOnlyList<PlayerController> players)
    {
        if(!_configured)
            Configure();
        if(Consumed || gameObject == null || gameObject._isDestroyed)
            return true;

        RemainingLifetime -= deltaTime;
        if(RemainingLifetime <= 0f)
        {
            LastMessage = "Expired";
            return true;
        }

        // Reach follows the rendered body: player body radius + half the
        // pickup's drawn size + a small margin. (The visual pickup is
        // ArenaVisuals.PickupSize = 44, so half-size alone is 22; the old 0.4x
        // shortcut gave 31.6 total and missed body-vs-sprite edge overlaps.)
        var pickupSize = gameObject?.GetComponent<TransformComponent>()?.Size
            ?? new Vector2(ArenaVisuals.PickupSize, ArenaVisuals.PickupSize);
        var halfSize = MathF.Max(pickupSize.X, pickupSize.Y) * 0.5f;
        var collectReach = PlayerController.BodyRadius + halfSize + PickupCollectMargin;

        foreach(var player in players)
        {
            if(player == null || player.IsDead || player.gameObject == null || player.gameObject._isDestroyed)
                continue;
            var distance = Vector2.Distance(player.Position, Position);
            if(distance > collectReach)
                continue;
            if(!TryApply(player))
                continue;
            Consumed = true;
            return true;
        }

        return false;
    }

    /// <summary>Applies the row to the player. Every valid row consumes the
    /// pickup; only a malformed row (unknown kind / missing grant) stays.</summary>
    private bool TryApply(PlayerController player)
    {
        var row = Row;
        if(row == null || player.Health == null || player.Weapon == null)
            return false;

        var kind = (row.PickupKind ?? string.Empty).Trim();
        var who = player.PlayerId;
        var scene = gameObject?.ContextScene;

        if(string.Equals(kind, "Health", StringComparison.OrdinalIgnoreCase))
        {
            // Always collect on touch. At full HP the heal is 0, but consuming
            // the pickup (and letting the station re-arm) avoids a pickup that
            // visibly sits under the player and never responds.
            var healed = player.Health.Heal(Math.Max(1, row.Amount));
            var alreadyFull = healed <= 0;
            LastMessage = alreadyFull ? "Health already full" : $"Healed {healed}";
            ArenaSounds.Play(scene, ArenaSounds.Pickup);
            ArenaNetRuntime.DirectorOf(scene)?.BroadcastPickup(who, alreadyFull ? "HP already full" : $"+{healed} HP", ArenaSounds.Pickup);
            Log.Info(alreadyFull
                ? $"[Arena] Player {who}: picked up {row.DisplayName} (HP already full)"
                : $"[Arena] Player {who}: picked up {row.DisplayName} (+{healed} HP)");
            return true;
        }

        if(string.Equals(kind, "Ammo", StringComparison.OrdinalIgnoreCase))
        {
            var amount = Math.Max(1, row.Amount);
            var ammoType = ResolveAmmoType(player, row.TargetWeapon);
            if(string.IsNullOrWhiteSpace(ammoType))
            {
                LastMessage = $"Pickup '{row.DisplayName}' has no target ammo type";
                return false;
            }
            player.Weapon.AddAmmo(ammoType, amount);
            LastMessage = $"+{amount} {ammoType} ammo";
            ArenaSounds.Play(scene, ArenaSounds.Pickup);
            ArenaNetRuntime.DirectorOf(scene)?.BroadcastPickup(who, LastMessage, ArenaSounds.Pickup);
            Log.Info($"[Arena] Player {who}: picked up {row.DisplayName} (+{amount} {ammoType} ammo)");
            return true;
        }

        if(string.Equals(kind, "Weapon", StringComparison.OrdinalIgnoreCase))
        {
            var grant = (row.WeaponGrant ?? string.Empty).Trim();
            if(string.IsNullOrWhiteSpace(grant))
            {
                LastMessage = $"Pickup '{row.DisplayName}' has no WeaponGrant";
                return false;
            }

            var weaponRow = ArenaRuntimeUtil.FindRow<ArenaWeaponDataComponent>(
                scene, player.Weapon.WeaponsDatabaseName, grant);
            var grantName = weaponRow?.DisplayName ?? grant;
            var alreadyOwned = player.Weapon.OwnsWeapon(grant) || player.Weapon.OwnsWeapon(grantName);

            if(alreadyOwned)
            {
                // Re-granting an owned weapon must still be useful: add a
                // magazine's worth of reserve ammo on top and consume the pickup.
                var ammoType = ResolveAmmoType(player, grant);
                var rounds = row.Amount > 0
                    ? row.Amount
                    : Math.Max(1, weaponRow?.MagazineSize ?? WeaponSystem.StartingAmmoRounds);
                player.Weapon.AddAmmo(ammoType, rounds);
                LastMessage = $"+{rounds} {ammoType} ammo ({grantName} already owned)";
                ArenaSounds.Play(scene, ArenaSounds.Pickup);
                ArenaNetRuntime.DirectorOf(scene)?.BroadcastPickup(who, LastMessage, ArenaSounds.Pickup);
                Log.Info($"[Arena] Player {who}: picked up {row.DisplayName} ({grantName} already owned, +{rounds} {ammoType} ammo)");
                return true;
            }

            if(!player.Weapon.EquipWeapon(grant))
            {
                LastMessage = $"Unknown WeaponGrant '{grant}'";
                return false;
            }

            LastMessage = $"Equipped {grantName}";
            ArenaSounds.Play(scene, ArenaSounds.Pickup);
            ArenaNetRuntime.DirectorOf(scene)?.BroadcastPickup(who, $"Granted {grantName}", ArenaSounds.Pickup);
            Log.Info($"[Arena] Player {who}: picked up {row.DisplayName} (granted {grantName})");
            return true;
        }

        if(string.Equals(kind, "Upgrade", StringComparison.OrdinalIgnoreCase))
        {
            var modifier = (row.UpgradeModifier ?? string.Empty).Trim();
            if(string.IsNullOrWhiteSpace(modifier))
            {
                LastMessage = $"Pickup '{row.DisplayName}' has no UpgradeModifier";
                return false;
            }
            player.Weapon.ApplyUpgrade(modifier);
            LastMessage = $"Weapon upgrade: {player.Weapon.ActiveModifier}";
            ArenaSounds.Play(scene, ArenaSounds.Pickup);
            ArenaNetRuntime.DirectorOf(scene)?.BroadcastPickup(who, LastMessage, ArenaSounds.Pickup);
            Log.Info($"[Arena] Player {who}: picked up {row.DisplayName} (modifier {player.Weapon.ActiveModifier})");
            return true;
        }

        LastMessage = $"Unknown PickupKind '{kind}'";
        return false;
    }

    /// <summary>Ammo pickups name a weapon row; its AmmoType is the pool key.
    /// Falls back to the current weapon's pool when the row is missing.</summary>
    private string ResolveAmmoType(PlayerController player, string? targetWeapon)
    {
        var scene = gameObject?.ContextScene;
        var clean = (targetWeapon ?? string.Empty).Trim();
        var weaponRow = ArenaRuntimeUtil.FindRow<ArenaWeaponDataComponent>(
            scene, player.Weapon?.WeaponsDatabaseName ?? "Weapons", clean);
        if(!string.IsNullOrWhiteSpace(weaponRow?.AmmoType))
            return weaponRow!.AmmoType.Trim();
        if(!string.IsNullOrWhiteSpace(clean))
            return clean;
        return (player.Weapon?.CurrentWeapon?.AmmoType ?? string.Empty).Trim();
    }
}
