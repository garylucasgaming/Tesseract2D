#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.Utilities;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Per-player score and wave counter for the ArenaShooter template (local
/// placeholder: one player, id 0). Kills route in from
/// <see cref="WaveDirector.OnEnemyDied"/> via the coordinator; player deaths
/// schedule an immediate respawn after <see cref="RespawnDelaySeconds"/>
/// (single-life game-over checking arrives with the networking phase —
/// <see cref="GameOverReached"/> exists as the hook but is not fired locally).
/// Lives on the GameDirector entity as a plain GameComponent ticked by the
/// coordinator (only the respawn timer needs ticking).
/// </summary>
public class ScoreController : GameComponent
{
    /// <summary>Placeholder respawn delay in seconds (local only).</summary>
    public const float RespawnDelaySeconds = 2f;

    public int Score { get; private set; }
    public int WaveNumber { get; private set; }
    public int TotalKills { get; private set; }
    public bool PlayerDown { get; private set; }
    public float RespawnCountdown { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    /// <summary>Fires when every player is permanently dead. Gated by
    /// <see cref="GameOverEnabled"/> so the local placeholder respawn never
    /// ends the run; the networking phase sets the flag when lives are real.</summary>
    public event Action? GameOverReached;

    public bool GameOverEnabled { get; set; }

    private int _alivePlayers = 1;

    /// <summary>Called on an enemy kill (score from the row's ScoreValue).</summary>
    public void RegisterKill(ArenaEnemyDataComponent row)
    {
        if(row == null)
            return;
        Score += Math.Max(0, row.ScoreValue);
        TotalKills++;
        LastMessage = $"Killed {row.DisplayName} (+{row.ScoreValue})";
    }

    /// <summary>Wave counter update hook (called by the coordinator when the
    /// WaveDirector announces).</summary>
    public void SetWaveNumber(int waveNumber)
    {
        WaveNumber = Math.Max(0, waveNumber);
    }

    /// <summary>Player death hook; schedules the placeholder respawn.</summary>
    public void NotifyPlayerDeath(int playerId, int alivePlayers)
    {
        _alivePlayers = Math.Max(0, alivePlayers);
        PlayerDown = true;
        RespawnCountdown = RespawnDelaySeconds;
        LastMessage = $"Player {playerId} down";
        Log.Info($"[Arena] Player {playerId} died; respawning in {RespawnDelaySeconds:0.0}s (local placeholder)");

        if(GameOverEnabled && _alivePlayers <= 0)
        {
            Log.Info("[Arena] Game over: all players dead");
            ArenaSounds.Play(gameObject?.ContextScene, ArenaSounds.GameOver);
            GameOverReached?.Invoke();
        }
    }

    public void NotifyPlayerRespawned(int playerId)
    {
        PlayerDown = false;
        RespawnCountdown = 0f;
        LastMessage = $"Player {playerId} respawned";
    }

    /// <summary>Ticked by the coordinator; returns true while the respawn
    /// countdown elapsed and the player should be revived.</summary>
    public bool Tick(float deltaTime)
    {
        if(!PlayerDown)
            return false;
        RespawnCountdown -= deltaTime;
        if(RespawnCountdown > 0f)
            return false;
        RespawnCountdown = 0f;
        return true;
    }
}
