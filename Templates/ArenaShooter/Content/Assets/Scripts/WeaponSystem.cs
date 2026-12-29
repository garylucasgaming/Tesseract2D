#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Player-owned weapon state machine. Reads <c>Weapons.database</c> rows
/// (<see cref="ArenaWeaponDataComponent"/>) through ArenaRuntimeUtil, tracks the
/// current weapon, magazine, reload timer, per-<see cref="ArenaWeaponDataComponent.AmmoType"/>
/// ammo pools, and the active upgrade modifier (Pierce / Explosive / Enlarged).
/// Shoot input spawns projectiles through the scene's <see cref="ProjectileSystem"/>.
/// Ticked manually by <see cref="ArenaGameCoordinator"/> alongside its owner
/// <see cref="PlayerController"/>.
/// <para>
/// <b>Networking phase:</b> weapon state stays server-authoritative. The
/// local path (<see cref="Tick"/>) is unchanged — the host's own player (and
/// offline play) fires through input and plays its own effects. Remote
/// players' intents arrive as <c>[ServerRpc]</c>s and resolve through
/// <see cref="TryFireServer"/> / <see cref="BeginReloadServer"/> / the
/// cooldown-only <see cref="TickServer"/>; those paths never read input and
/// never play effects directly (the director broadcasts them through the
/// hub so every peer hears exactly one instance).
/// </para>
/// </summary>
public class WeaponSystem : GameComponent
{
    /// <summary>Rounds granted the first time each ammo pool is opened (feel
    /// constant; a starting-ammo row on the weapon data is a phase-3 candidate).</summary>
    public const int StartingAmmoRounds = 48;

    /// <summary>Pierce modifier: projectiles keep going after hits.</summary>
    public const string ModifierPierce = "Pierce";

    /// <summary>Explosive modifier: projectiles detonate on hit/expiry.</summary>
    public const string ModifierExplosive = "Explosive";

    /// <summary>Enlarged modifier: bigger, slightly harder-hitting projectiles.</summary>
    public const string ModifierEnlarged = "Enlarged";

    public string WeaponsDatabaseName { get; set; } = "Weapons";

    public HealthComponent? Health { get; set; }

    public const int MaxWeaponSlots = 3;

    private sealed class OwnedWeapon
    {
        public string RowName = string.Empty;
        public ArenaWeaponDataComponent Row = null!;
        public int Magazine;
        public string Modifier = string.Empty;
    }

    public string CurrentWeaponName => ActiveWeapon?.Row.DisplayName ?? string.Empty;
    public ArenaWeaponDataComponent? CurrentWeapon => ActiveWeapon?.Row;
    public int MagazineCount
    {
        get => ActiveWeapon?.Magazine ?? 0;
        private set
        {
            var active = ActiveWeapon;
            if(active != null)
                active.Magazine = value;
        }
    }
    public bool IsReloading { get; private set; }
    public string ActiveModifier => ActiveWeapon?.Modifier ?? string.Empty;
    public string LastMessage { get; private set; } = string.Empty;

    /// <summary>Active inventory slot index (0-based; -1 before any weapon is equipped).</summary>
    public int ActiveSlotIndex => _activeSlot;

    private readonly List<OwnedWeapon> _owned = new();
    private readonly Dictionary<string, int> _ammoPools = new(StringComparer.OrdinalIgnoreCase);
    private int _activeSlot = -1;
    private float _reloadTimer;
    private float _fireCooldown;
    private ProjectileSystem? _projectiles;

    private OwnedWeapon? ActiveWeapon
        => _activeSlot >= 0 && _activeSlot < _owned.Count ? _owned[_activeSlot] : null;

    public int AmmoForCurrent
        => CurrentWeapon != null && _ammoPools.TryGetValue(CurrentWeapon.AmmoType, out var count) ? count : 0;

    public IReadOnlyDictionary<string, int> AmmoPools => _ammoPools;

    public void Tick(float deltaTime, ProjectileSystem projectiles)
    {
        var scene = gameObject?.ContextScene;
        if(!ArenaRuntimeUtil.IsPlaying(scene))
            return;
        _projectiles = projectiles ?? _projectiles;

        if(_fireCooldown > 0f)
            _fireCooldown = MathF.Max(0f, _fireCooldown - deltaTime);

        if(IsReloading)
        {
            _reloadTimer = MathF.Max(0f, _reloadTimer - deltaTime);
            if(_reloadTimer <= 0f)
                FinishReload();
        }

        if(CurrentWeapon == null)
            return;

        var switchSlot = ReadSwitchSlot();
        if(switchSlot >= 0 && SwitchWeapon(switchSlot))
            return;

        var scroll = Input.ScrollDelta;
        if(scroll != 0 && CycleWeapon(scroll > 0 ? 1 : -1))
            return;

        if(Input.WasPressed("Reload"))
            BeginReload();

        if(Input.IsDown("Shoot"))
            TryFire();
    }

    /// <summary>Raw number-key slots 1-3 (top row + keypad).</summary>
    private static int ReadSwitchSlot()
    {
        if(Input.WasPressed(Keys.D1) || Input.WasPressed(Keys.NumPad1))
            return 0;
        if(Input.WasPressed(Keys.D2) || Input.WasPressed(Keys.NumPad2))
            return 1;
        if(Input.WasPressed(Keys.D3) || Input.WasPressed(Keys.NumPad3))
            return 2;
        return -1;
    }

    /// <summary>Add-or-switch: a newly granted weapon row is added with a fresh
    /// magazine (opening its ammo pool with starting rounds) and becomes active;
    /// an already-owned weapon is only selected, preserving its magazine and
    /// modifier.</summary>
    public bool EquipWeapon(string rowName)
    {
        var scene = gameObject?.ContextScene;
        var row = ArenaRuntimeUtil.FindRow<ArenaWeaponDataComponent>(scene, WeaponsDatabaseName, rowName);
        if(row == null)
        {
            LastMessage = $"Unknown weapon row '{rowName}'";
            return false;
        }

        if(!_ammoPools.ContainsKey(row.AmmoType))
            _ammoPools[row.AmmoType] = StartingAmmoRounds;

        var existingIndex = FindOwnedIndex(rowName, row.DisplayName);
        if(existingIndex >= 0)
        {
            SwitchWeapon(existingIndex);
            return true;
        }

        if(_owned.Count >= MaxWeaponSlots)
        {
            LastMessage = "Weapon inventory full";
            return false;
        }

        var magazine = TakeAmmo(row, row.MagazineSize);
        _owned.Add(new OwnedWeapon
        {
            RowName = rowName,
            Row = row,
            Magazine = magazine,
            Modifier = row.UpgradeModifier ?? string.Empty,
        });
        _activeSlot = _owned.Count - 1;
        IsReloading = false;
        _reloadTimer = 0f;
        _fireCooldown = 0f;
        LastMessage = $"Equipped {row.DisplayName}";
        SyncWeaponVisual(row.DisplayName);
        Log.Info($"[Arena] Player {OwnerPlayerId()}: equipped {row.DisplayName} (mag {MagazineCount}/{row.MagazineSize}, slot {_activeSlot + 1}/{_owned.Count})");
        return true;
    }

    /// <summary>True when the row is already in the player's inventory (active or not).</summary>
    public bool OwnsWeapon(string rowOrDisplayName)
    {
        if(string.IsNullOrWhiteSpace(rowOrDisplayName))
            return false;
        return FindOwnedIndex(rowOrDisplayName, rowOrDisplayName) >= 0;
    }

    private int FindOwnedIndex(string rowName, string displayName)
    {
        foreach(var owned in _owned)
        {
            if(string.Equals(owned.RowName, rowName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(owned.Row.DisplayName, displayName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(owned.RowName, displayName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(owned.Row.DisplayName, rowName, StringComparison.OrdinalIgnoreCase))
                return _owned.IndexOf(owned);
        }
        return -1;
    }

    /// <summary>Switches to an owned inventory slot (0-based). Switching cancels
    /// an in-progress reload of the old weapon (its magazine keeps the rounds it
    /// had; no partial-reload refund) and clears the shared fire cooldown;
    /// selecting the already-active slot is a no-op.</summary>
    public bool SwitchWeapon(int slotIndex)
    {
        if(slotIndex < 0 || slotIndex >= _owned.Count)
        {
            LastMessage = $"No weapon in slot {slotIndex + 1}";
            return false;
        }
        if(slotIndex == _activeSlot)
            return true;

        _activeSlot = slotIndex;
        IsReloading = false;
        _reloadTimer = 0f;
        _fireCooldown = 0f;
        LastMessage = $"Switched to {CurrentWeaponName}";
        SyncWeaponVisual(CurrentWeaponName);
        Log.Info($"[Arena] Player {OwnerPlayerId()}: switched to {CurrentWeaponName} (slot {slotIndex + 1}, mag {MagazineCount}/{CurrentWeapon?.MagazineSize ?? 0})");
        return true;
    }

    /// <summary>Mouse-wheel cycling: positive direction selects the next owned
    /// slot, negative the previous (both wrap); uses the same switch path/rule as
    /// number keys. No-op with fewer than two owned weapons.</summary>
    public bool CycleWeapon(int direction)
    {
        if(direction == 0 || _owned.Count <= 1)
            return false;
        var step = direction > 0 ? 1 : -1;
        var target = ((_activeSlot + step) % _owned.Count + _owned.Count) % _owned.Count;
        return SwitchWeapon(target);
    }

    /// <summary>Publishes the held-weapon sprite ref on the networked identity so
    /// replicas (and clients) can draw the same gun sprite.</summary>
    private void SyncWeaponVisual(string? weaponName)
    {
        var identity = gameObject?.GetComponent<ArenaNetIdentity>();
        if(identity != null)
            identity.WeaponRef = ArenaVisuals.WeaponSpriteRefFor(weaponName);
    }

    /// <summary>Adds rounds to an ammo pool (ammo pickups, reloads).</summary>
    public void AddAmmo(string ammoType, int amount)
    {
        if(string.IsNullOrWhiteSpace(ammoType) || amount <= 0)
            return;
        _ammoPools[ammoType] = _ammoPools.TryGetValue(ammoType, out var count) ? count + amount : amount;
        LastMessage = $"+{amount} {ammoType} ammo";
    }

    /// <summary>Applies an upgrade modifier to the current weapon (upgrade
    /// pickups). Kept per-player instead of mutating the shared database row so
    /// the networking phase can fork weapon state per client.</summary>
    public void ApplyUpgrade(string modifier)
    {
        if(string.IsNullOrWhiteSpace(modifier))
            return;
        var active = ActiveWeapon;
        if(active == null)
            return;
        active.Modifier = modifier.Trim();
        LastMessage = $"Weapon upgrade: {ActiveModifier}";
        Log.Info($"[Arena] Player {OwnerPlayerId()}: weapon upgrade -> {ActiveModifier}");
    }

    private void TryFire()
    {
        var row = CurrentWeapon;
        if(row == null || _projectiles == null || IsReloading)
            return;
        if(_fireCooldown > 0f)
            return;

        if(MagazineCount <= 0)
        {
            BeginReload();
            if(AmmoForCurrent <= 0 && Input.WasPressed("Shoot"))
                ArenaSounds.Play(gameObject?.ContextScene, ArenaSounds.UiError);
            return;
        }

        var player = gameObject?.GetComponent<PlayerController>();
        if(player == null)
            return;

        var aim = player.AimDirection;
        var muzzle = player.Position + aim * ArenaVisuals.MuzzleOffset;
        var fired = FireCore(row, aim, muzzle, player, _projectiles);

        if(fired == 0)
            return;

        MagazineCount--;
        _fireCooldown = MathF.Max(0.02f, row.FireInterval);
        ArenaSounds.Play(gameObject?.ContextScene, ArenaSounds.ShootSoundFor(row.DisplayName));
        ArenaParticles.SpawnMuzzleFlash(gameObject?.ContextScene, muzzle, aim);
        LastMessage = $"Fired {row.DisplayName} (mag {MagazineCount}/{row.MagazineSize})";

        if(MagazineCount <= 0)
            BeginReload();
    }

    /// <summary>The pellet loop shared by the local input path and the server's
    /// authoritative fire path. Returns the number of projectiles spawned;
    /// plays nothing and mutates no cooldowns — callers own that.</summary>
    private int FireCore(
        ArenaWeaponDataComponent row,
        Vector2 aim,
        Vector2 muzzle,
        PlayerController player,
        ProjectileSystem projectiles)
    {
        var pellets = Math.Max(1, row.Pellets);
        var spread = MathHelper.ToRadians(MathF.Max(0f, row.SpreadDegrees));
        var fired = 0;

        for(var i = 0; i < pellets; i++)
        {
            // Cone spread across the pellet batch (shotgun); a single pellet
            // only spreads when the row asks for it.
            var angle = pellets > 1
                ? (i / (float)(pellets - 1) - 0.5f) * 2f * spread
                : (Random.Shared.NextSingle() * 2f - 1f) * spread;
            var direction = Vector2.TransformNormal(aim, Matrix.CreateRotationZ(angle));
            if(direction.LengthSquared() < 0.001f)
                continue;
            projectiles.SpawnProjectile(player.PlayerId, muzzle, Vector2.Normalize(direction), row, ActiveModifier);
            fired++;
        }

        return fired;
    }

    private void BeginReload()
    {
        var row = CurrentWeapon;
        if(row == null || IsReloading || MagazineCount >= row.MagazineSize)
            return;
        if(AmmoForCurrent <= 0)
        {
            LastMessage = $"No {row.AmmoType} ammo";
            return;
        }

        IsReloading = true;
        _reloadTimer = MathF.Max(0.05f, row.ReloadTime);
        ArenaSounds.Play(gameObject?.ContextScene, ArenaSounds.Reload);
        LastMessage = $"Reloading {row.DisplayName}";
    }

    private void FinishReload()
    {
        var row = CurrentWeapon;
        IsReloading = false;
        if(row == null)
            return;
        var want = row.MagazineSize - MagazineCount;
        var taken = TakeAmmo(row, want);
        MagazineCount += taken;
        LastMessage = $"Reloaded {row.DisplayName} (mag {MagazineCount}/{row.MagazineSize})";
    }

    // ====================================================
    // Server-authoritative surface (no input reads, no direct effects)
    // ====================================================

    /// <summary>Outcome of a validated server-side fire attempt.</summary>
    public readonly record struct ServerFireResult(
        bool Fired,
        Vector2 Muzzle,
        Vector2 Aim,
        string WeaponName,
        string SoundKey)
    {
        public static ServerFireResult NotFired(Vector2 aim, string weaponName) =>
            new(false, Vector2.Zero, aim, weaponName, string.Empty);
    }

    /// <summary>
    /// Authoritative fire for a remote player's <c>[ServerRpc]</c> intent:
    /// validates the same gates the local path checks (weapon equipped, not
    /// reloading, cooldown elapsed, magazine rounds) and spawns the pellets
    /// into the server's <see cref="ProjectileSystem"/>. Plays nothing and
    /// reads no input — the caller (director) covers sound/flash locally and
    /// broadcasts them so every peer hears exactly one instance.
    /// </summary>
    public ServerFireResult TryFireServer(Vector2 aim, ProjectileSystem projectiles)
    {
        var row = CurrentWeapon;
        var player = gameObject?.GetComponent<PlayerController>();
        if(row == null || projectiles == null || player == null || IsReloading || _fireCooldown > 0f)
            return ServerFireResult.NotFired(aim, CurrentWeaponName);

        if(MagazineCount <= 0)
        {
            BeginReload();
            return ServerFireResult.NotFired(aim, row.DisplayName);
        }

        var muzzle = player.Position + aim * ArenaVisuals.MuzzleOffset;
        var fired = FireCore(row, aim, muzzle, player, projectiles);
        if(fired == 0)
            return ServerFireResult.NotFired(aim, row.DisplayName);

        MagazineCount--;
        _fireCooldown = MathF.Max(0.02f, row.FireInterval);
        LastMessage = $"Fired {row.DisplayName} (mag {MagazineCount}/{row.MagazineSize})";
        if(MagazineCount <= 0)
            BeginReload();

        return new ServerFireResult(true, muzzle, aim, row.DisplayName, ArenaSounds.ShootSoundFor(row.DisplayName));
    }

    /// <summary>Server-side reload intent (client <c>[ServerRpc]</c>; reuses the
    /// local rules — a reload sound plays on the server scene only).</summary>
    public void BeginReloadServer() => BeginReload();

    /// <summary>Server-side switch intent (client <c>[ServerRpc]</c>); validates
    /// the slot is owned and applies the same switch/cancel-reload rule as the
    /// local input path.</summary>
    public bool SwitchServer(int slotIndex) => SwitchWeapon(slotIndex);

    /// <summary>
    /// Server-side cooldown/reload progression for remote players' weapons —
    /// the input-driven <see cref="Tick"/> is never run for server ghosts, so
    /// the director calls this instead to keep fire intervals and reloads
    /// honest. No input reads, no projectile spawns, no effects.
    /// </summary>
    public void TickServer(float deltaTime)
    {
        if(_fireCooldown > 0f)
            _fireCooldown = MathF.Max(0f, _fireCooldown - deltaTime);

        if(IsReloading)
        {
            _reloadTimer = MathF.Max(0f, _reloadTimer - deltaTime);
            if(_reloadTimer <= 0f)
                FinishReload();
        }
    }

    // ====================================================
    // Inventory snapshots (HUD push / signature)
    // ====================================================

    /// <summary>Change-gate signature covering the active weapon plus the full
    /// owned inventory (names, magazines, ammo types/reserves, modifiers).</summary>
    public string BuildStateSignature()
    {
        var builder = new StringBuilder();
        builder.Append(ActiveSlotIndex).Append('|')
            .Append(CurrentWeaponName).Append('|')
            .Append(MagazineCount).Append('|')
            .Append(CurrentWeapon?.MagazineSize ?? 0).Append('|')
            .Append(AmmoForCurrent).Append('|')
            .Append(IsReloading).Append('|')
            .Append(ActiveModifier);
        foreach(var owned in _owned)
        {
            var reserve = _ammoPools.TryGetValue(owned.Row.AmmoType, out var count) ? count : 0;
            builder.Append("||").Append(owned.RowName).Append('|')
                .Append(owned.Row.DisplayName).Append('|')
                .Append(owned.Magazine).Append('|')
                .Append(owned.Row.MagazineSize).Append('|')
                .Append(owned.Row.AmmoType).Append('|')
                .Append(reserve).Append('|')
                .Append(owned.Modifier);
        }
        return builder.ToString();
    }

    public string BuildOwnedNames() => JoinOwned(static owned => owned.Row.DisplayName);

    public string BuildOwnedMagazines() => JoinOwned(static owned => owned.Magazine.ToString());

    public string BuildOwnedMagazineSizes() => JoinOwned(static owned => owned.Row.MagazineSize.ToString());

    public string BuildOwnedAmmoTypes() => JoinOwned(static owned => owned.Row.AmmoType);

    public string BuildOwnedAmmoPools() => JoinOwned(owned =>
        _ammoPools.TryGetValue(owned.Row.AmmoType, out var count) ? count.ToString() : "0");

    private string JoinOwned(Func<OwnedWeapon, string> selector)
    {
        var builder = new StringBuilder();
        for(var i = 0; i < _owned.Count; i++)
        {
            if(i > 0)
                builder.Append('|');
            builder.Append(selector(_owned[i]));
        }
        return builder.ToString();
    }

    /// <summary>Removes up to <paramref name="amount"/> rounds from the row's pool.</summary>
    private int TakeAmmo(ArenaWeaponDataComponent row, int amount)
    {
        var available = _ammoPools.TryGetValue(row.AmmoType, out var count) ? count : 0;
        var taken = Math.Min(amount, available);
        _ammoPools[row.AmmoType] = available - taken;
        return taken;
    }

    private int OwnerPlayerId()
        => gameObject?.GetComponent<PlayerController>()?.PlayerId ?? 0;
}
