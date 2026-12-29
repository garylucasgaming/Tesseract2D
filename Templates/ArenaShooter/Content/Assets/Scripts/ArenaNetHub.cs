#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Client-RPC receiver attached to a scene-authored entity (the Arena.scene
/// <c>GameDirector</c> and the Lobby.scene <c>LobbyController</c>), which also
/// carry a <see cref="Engine.Networking.Replication.NetworkComponent"/> so the
/// server's <c>RegisterSceneAuthoredNetworkIds</c> front-loads their network
/// ids. The server's <see cref="ArenaNetDirector"/> broadcasts through the
/// active scene's instance — no runtime-spawned hub entity is needed.
/// <para>
/// Bodies that carry sound/particle effects check
/// <see cref="ArenaNetClientHud.SkipLocalEffects"/>: on the listen-server host
/// the authoritative gameplay path already played the effect in the shared
/// scene, and the host's loopback client executes every <c>[ClientRpc]</c>
/// body a second time. State-carrying bodies (HUD text) run everywhere; on the
/// host they simply mirror what the local authoritative state already shows.
/// </para>
/// </summary>
public class ArenaNetHub : GameComponent
{
    /// <summary>Scene-authored marker replicated with the spawn so a late
    /// joiner's temporary replica carries this component (RpcSystem resolves
    /// the aimed scene-switch TargetRpc through it).</summary>
    [Sync]
    public int Epoch { get; set; }

    /// <summary>
    /// Server → late joiner only: the match is already running; move the peer
    /// from the Lobby to the Arena scene without reloading the other peers'
    /// match (the regular start/return flow uses
    /// <c>NetworkSession.SwitchAllPeers</c>).
    /// </summary>
    [TargetRpc]
    public void SwitchToArenaRpc()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;
        if(!string.Equals(scene.SceneName, "Arena", StringComparison.OrdinalIgnoreCase))
            scene.RequestSceneChange("Arena");
    }

    // ====================================================
    // Server → clients: HUD state (runs everywhere; host mirrors local state)
    // ====================================================

    [ClientRpc]
    public void WaveRpc(string message, int waveNumber)
        => ArenaNetClientHud.ReceiveWave(message, waveNumber);

    [ClientRpc]
    public void ScoreRpc(int score, int kills)
        => ArenaNetClientHud.ReceiveScore(score, kills);

    [ClientRpc]
    public void HealthRpc(int playerIndex, int hp, int maxHp)
        => ArenaNetClientHud.ReceiveHealth(playerIndex, hp, maxHp);

    [ClientRpc]
    public void WeaponRpc(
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
        => ArenaNetClientHud.ReceiveWeapon(playerIndex, weaponName, magazine, magazineSize, pool, reloading,
            activeSlot, ownedWeapons, ownedMagazines, ownedMagazineSizes, ownedAmmoTypes, ownedAmmoPools);

    [ClientRpc]
    public void RosterRpc(int playerCount, int maxPlayers, string statusText)
        => ArenaNetClientHud.ReceiveRoster(playerCount, statusText);

    [ClientRpc]
    public void PlayerDownRpc(int playerIndex, int aliveCount)
        => ArenaNetClientHud.ReceivePlayerDown(playerIndex, aliveCount);

    [ClientRpc]
    public void PlayerRespawnedRpc(int playerIndex)
        => ArenaNetClientHud.ReceivePlayerRespawned(playerIndex);

    [ClientRpc]
    public void GameOverRpc()
        => ArenaNetClientHud.ReceiveGameOver();

    // ====================================================
    // Server → clients: world effects (skipped on the host, see class doc)
    // ====================================================

    /// <summary>One-shot sound by ArenaSounds key (reload clicks, score chimes).</summary>
    [ClientRpc]
    public void SfxRpc(string soundKey)
    {
        var scene = gameObject?.ContextScene;
        if(ArenaNetClientHud.SkipLocalEffects(scene))
            return;
        ArenaSounds.Play(scene, soundKey);
    }

    /// <summary>A player fired: muzzle flash + shot sound at the muzzle position.</summary>
    [ClientRpc]
    public void FireRpc(int playerIndex, float x, float y, float aimX, float aimY, string soundKey)
    {
        var scene = gameObject?.ContextScene;
        if(ArenaNetClientHud.SkipLocalEffects(scene))
            return;
        var aim = new Vector2(aimX, aimY);
        if(aim.LengthSquared() > 0.0001f)
            aim = Vector2.Normalize(aim);
        ArenaParticles.SpawnMuzzleFlash(scene, new Vector2(x, y), aim);
        ArenaSounds.Play(scene, soundKey);
    }

    /// <summary>Enemy death / bomber detonation: explosion effect at the position.</summary>
    [ClientRpc]
    public void ExplosionRpc(float x, float y, string particleKey, string soundKey)
    {
        var scene = gameObject?.ContextScene;
        if(ArenaNetClientHud.SkipLocalEffects(scene))
            return;
        ArenaParticles.Spawn(scene, particleKey, new Vector2(x, y));
        ArenaSounds.Play(scene, soundKey);
    }

    /// <summary>A pickup was consumed by a player (sound; the entity despawn replicates).</summary>
    [ClientRpc]
    public void PickupRpc(int playerIndex, string message, string soundKey)
    {
        var scene = gameObject?.ContextScene;
        if(ArenaNetClientHud.SkipLocalEffects(scene))
            return;
        ArenaSounds.Play(scene, soundKey);
    }

    /// <summary>Wave spawn portals: comma-separated "x,y" points replace the client's portal set.</summary>
    [ClientRpc]
    public void PortalSetRpc(string encodedPoints)
    {
        var scene = gameObject?.ContextScene;
        if(ArenaNetClientHud.SkipLocalEffects(scene))
            return;
        var points = new List<Vector2>();
        foreach(var raw in (encodedPoints ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split(',');
            if(parts.Length == 2
               && float.TryParse(parts[0], out var x)
               && float.TryParse(parts[1], out var y))
                points.Add(new Vector2(x, y));
        }
        ArenaParticles.SyncSpawnPortals(scene, points);
    }

    [ClientRpc]
    public void PortalClearRpc()
    {
        var scene = gameObject?.ContextScene;
        if(ArenaNetClientHud.SkipLocalEffects(scene))
            return;
        ArenaParticles.ClearSpawnPortals(scene);
    }
}
