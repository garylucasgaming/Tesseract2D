#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.Utilities;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Generic damageable HP block shared by players and enemies (Survival uses a
/// dedicated StatsController instead; the arena needs a uniform interface for
/// projectiles, contact damage and explosions). Added at runtime by the
/// <see cref="ArenaGameCoordinator"/> (players) and <see cref="EnemySpawner"/>
/// (enemies); it is not serialized.
/// </summary>
public class HealthComponent : GameComponent
{
    /// <summary>Owner tag used by HUD/log plumbing ("Player", enemy row name).</summary>
    public string OwnerName { get; set; } = "";

    public int MaxHp { get; private set; } = 1;
    public int CurrentHp { get; private set; }
    public bool IsDead { get; private set; }

    /// <summary>Fires exactly once when HP reaches 0 (before Revive resets it).</summary>
    public event Action<HealthComponent>? Died;

    public void Configure(int maxHp, string ownerName)
    {
        MaxHp = Math.Max(1, maxHp);
        OwnerName = ownerName ?? string.Empty;
        Revive();
    }

    public void Revive()
    {
        IsDead = false;
        CurrentHp = MaxHp;
    }

    /// <summary>Applies damage; returns the amount actually taken (0 when dead).
    /// Central damage-sound hook: player blocks use OwnerName "Player" so one
    /// place covers contact damage, projectiles and explosions.</summary>
    public int TakeDamage(int amount)
    {
        if(IsDead || amount <= 0)
            return 0;

        CurrentHp = Math.Max(0, CurrentHp - amount);
        ArenaSounds.Play(gameObject?.ContextScene,
            string.Equals(OwnerName, "Player", StringComparison.Ordinal)
                ? ArenaSounds.HurtPlayer
                : ArenaSounds.HurtEnemy);

        if(CurrentHp > 0)
            return amount;

        IsDead = true;
        Died?.Invoke(this);
        return amount;
    }

    /// <summary>Heals up to MaxHp; returns the amount actually restored.</summary>
    public int Heal(int amount)
    {
        if(IsDead || amount <= 0)
            return 0;
        var before = CurrentHp;
        CurrentHp = Math.Min(MaxHp, CurrentHp + amount);
        return CurrentHp - before;
    }
}
