#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Engine.Core.ECS;

/// <summary>
/// Client-side HUD state cache for the ArenaShooter multiplayer phase. The
/// scene-authored <see cref="ArenaNetHub"/>'s <c>[ClientRpc]</c> bodies write here (they run
/// on every client, and on the host's own loopback client which shares the
/// server scene), and <see cref="HudController"/> reads it instead of the
/// coordinator whenever <see cref="IsActive"/> is set.
/// <para>
/// Server-side effects play directly on the authoritative world (the host
/// hears/sees them through the shared scene), so effect-carrying RPC bodies
/// check <see cref="SkipLocalEffects"/> to avoid doubling on the host.
/// </para>
/// </summary>
public static class ArenaNetClientHud
{
    /// <summary>True once any hub state arrived (clients, and the host's loopback client).</summary>
    public static bool IsActive { get; private set; }

    /// <summary>The local player's slot index (client coordinator fills this from its owned replica; host path fills the loopback slot).</summary>
    public static int LocalPlayerIndex
    {
        get => _localPlayerIndex;
        set
        {
            if(_localPlayerIndex == value)
                return;
            _localPlayerIndex = value;
            ApplyLocalStateFromCache();
        }
    }

    private static int _localPlayerIndex = -1;

    /// <summary>Weapon line: "Pistol  12/24  (48)" or "—" before state arrives.</summary>
    public static string WeaponText { get; private set; } = "—";

    /// <summary>HP line for the local player: "HP  80/100" or "HP  —".</summary>
    public static string HpText { get; private set; } = "HP  —";

    /// <summary>Wave line: announcement message, RESPAWNING…, waiting status, or GAME OVER.</summary>
    public static string WaveText { get; private set; } = "—";

    /// <summary>Shared score line: "Score 1200".</summary>
    public static string ScoreText { get; private set; } = "Score 0";

    /// <summary>Players alive count as broadcast by the server (roster status on the client).</summary>
    public static int ConnectedPlayers { get; private set; }

    /// <summary>Set while the local player is dead and awaiting the server respawn.</summary>
    public static bool LocalPlayerDown { get; private set; }

    private sealed class WeaponHudState
    {
        public string Weapon = string.Empty;
        public int Mag;
        public int MagazineSize;
        public int Pool;
        public bool Reloading;
        public int ActiveSlot;
        public string OwnedWeapons = string.Empty;
        public string OwnedMagazines = string.Empty;
        public string OwnedMagazineSizes = string.Empty;
        public string OwnedAmmoTypes = string.Empty;
        public string OwnedAmmoPools = string.Empty;
    }

    private static readonly Dictionary<int, (int Hp, int MaxHp)> _healthByPlayer = new();
    private static readonly Dictionary<int, WeaponHudState> _weaponByPlayer = new();

    /// <summary>
    /// True when this process is the listen-server host: RPC bodies carrying
    /// sound/particle effects must skip, because the server-side gameplay
    /// path already played them in the shared scene.
    /// </summary>
    public static bool SkipLocalEffects(GameScene? scene) => ArenaNetRuntime.IsHosting(scene);

    public static void Reset()
    {
        IsActive = false;
        LocalPlayerIndex = -1;
        WeaponText = "—";
        HpText = "HP  —";
        WaveText = "—";
        ScoreText = "Score 0";
        ConnectedPlayers = 0;
        LocalPlayerDown = false;
        _healthByPlayer.Clear();
        _weaponByPlayer.Clear();
    }

    public static void ReceiveWave(string message, int waveNumber)
    {
        IsActive = true;
        WaveText = string.IsNullOrWhiteSpace(message) ? $"Wave {waveNumber}" : message;
    }

    public static void ReceiveScore(int score, int kills)
    {
        IsActive = true;
        ScoreText = $"Score {score}";
    }

    public static void ReceiveHealth(int playerIndex, int hp, int maxHp)
    {
        IsActive = true;
        _healthByPlayer[playerIndex] = (hp, maxHp);
        if(playerIndex == LocalPlayerIndex)
            HpText = FormatHealth(hp, maxHp);
    }

    public static void ReceiveWeapon(
        int playerIndex,
        string weaponName,
        int magazine,
        int magazineSize,
        int pool,
        bool reloading,
        int activeSlot,
        string ownedWeapons,
        string ownedMagazines,
        string ownedMagazineSizes,
        string ownedAmmoTypes,
        string ownedAmmoPools)
    {
        IsActive = true;
        var state = new WeaponHudState
        {
            Weapon = weaponName,
            Mag = magazine,
            MagazineSize = magazineSize,
            Pool = pool,
            Reloading = reloading,
            ActiveSlot = activeSlot,
            OwnedWeapons = ownedWeapons,
            OwnedMagazines = ownedMagazines,
            OwnedMagazineSizes = ownedMagazineSizes,
            OwnedAmmoTypes = ownedAmmoTypes,
            OwnedAmmoPools = ownedAmmoPools,
        };
        _weaponByPlayer[playerIndex] = state;
        if(playerIndex == LocalPlayerIndex)
            WeaponText = FormatWeaponLine(weaponName, magazine, magazineSize, pool, reloading,
                activeSlot, ownedWeapons, ownedMagazines, ownedMagazineSizes);
    }

    /// <summary>
    /// Re-applies cached HP/weapon values for the newly known local slot: the
    /// RPCs can arrive during packet polling before the coordinator resolves its
    /// replica index, and the server's state pushes are change-gated afterwards.
    /// </summary>
    private static void ApplyLocalStateFromCache()
    {
        HpText = LocalPlayerIndex >= 0 && _healthByPlayer.TryGetValue(LocalPlayerIndex, out var health)
            ? FormatHealth(health.Hp, health.MaxHp)
            : "HP  —";
        WeaponText = LocalPlayerIndex >= 0 && _weaponByPlayer.TryGetValue(LocalPlayerIndex, out var weapon)
            ? FormatWeaponLine(weapon.Weapon, weapon.Mag, weapon.MagazineSize, weapon.Pool, weapon.Reloading,
                weapon.ActiveSlot, weapon.OwnedWeapons, weapon.OwnedMagazines, weapon.OwnedMagazineSizes)
            : "—";
    }

    private static string FormatHealth(int hp, int maxHp) => $"HP  {hp}/{maxHp}";

    /// <summary>
    /// Shared HUD line formatter (networked + offline): formats the active
    /// weapon and its reserve, plus the owned list with 1-based slot numbers.
    /// Encoded pipe lists come from WeaponSystem.BuildOwned* (RPC payload).
    /// </summary>
    public static string FormatWeaponLine(
        string weaponName,
        int magazine,
        int magazineSize,
        int pool,
        bool reloading,
        int activeSlot,
        string ownedWeapons,
        string ownedMagazines,
        string ownedMagazineSizes)
    {
        var names = (ownedWeapons ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries);
        if(names.Length == 0)
            return $"{weaponName}  {magazine}/{magazineSize}  ({pool}){(reloading ? "  — RELOADING" : string.Empty)}";

        var mags = (ownedMagazines ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries);
        var sizes = (ownedMagazineSizes ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries);
        var builder = new StringBuilder();
        for(var i = 0; i < names.Length; i++)
        {
            var isActive = i == activeSlot;
            var mag = isActive ? magazine : ParseIntAt(mags, i);
            var size = isActive ? magazineSize : ParseIntAt(sizes, i);
            if(builder.Length > 0)
                builder.Append("   ");
            if(isActive)
                builder.Append($"[{i + 1}] {names[i]}  {mag}/{size}  ({pool})");
            else
                builder.Append($"{i + 1}:{names[i]} {mag}/{size}");
        }
        if(reloading)
            builder.Append("  — RELOADING");
        return builder.ToString();
    }

    private static int ParseIntAt(string[] values, int index)
        => index >= 0 && index < values.Length && int.TryParse(values[index], out var value) ? value : 0;

    /// <summary>Owned inventory summary for the local player's wheel switch
    /// intent (0-based active slot + owned count); false before weapon state arrives.</summary>
    public static bool TryGetLocalInventory(out int activeSlot, out int ownedCount)
    {
        activeSlot = -1;
        ownedCount = 0;
        if(LocalPlayerIndex < 0 || !_weaponByPlayer.TryGetValue(LocalPlayerIndex, out var state))
            return false;
        activeSlot = state.ActiveSlot;
        ownedCount = string.IsNullOrEmpty(state.OwnedWeapons)
            ? 0
            : state.OwnedWeapons.Split('|', StringSplitOptions.RemoveEmptyEntries).Length;
        return ownedCount > 0;
    }

    public static void ReceiveRoster(int playerCount, string statusText)
    {
        IsActive = true;
        ConnectedPlayers = playerCount;
        if(!string.IsNullOrWhiteSpace(statusText))
            WaveText = statusText;
    }

    public static void ReceivePlayerDown(int playerIndex, int aliveCount)
    {
        IsActive = true;
        if(playerIndex == LocalPlayerIndex)
        {
            LocalPlayerDown = true;
            WaveText = "RESPAWNING…";
        }
    }

    public static void ReceivePlayerRespawned(int playerIndex)
    {
        IsActive = true;
        if(playerIndex == LocalPlayerIndex)
        {
            LocalPlayerDown = false;
            WaveText = "Wave battle in progress";
        }
    }

    public static void ReceiveGameOver()
    {
        IsActive = true;
        WaveText = "GAME OVER";
    }
}
