#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Arena enemy brain: binds its stats from an <c>Enemies.database</c> row
/// (<see cref="ArenaEnemyDataComponent"/>) and chases the nearest living player.
/// One script with a behavior switch, per the template's four archetypes:
/// Crawler (slow straight chase), Skitterer (fast chase with strafe jitter),
/// Bruiser (slow tank, melee contact damage), Bomber (arms and explodes when
/// within <see cref="ArenaEnemyDataComponent.ExplodeRadius"/> of a player).
/// Ticked by <see cref="WaveDirector"/> through the EnemySpawner registry
/// (plain GameComponent on a runtime entity — Survival's EnemyBrain pattern).
/// <para>TODO(phase 3): sprite placeholder — enemy entities are invisible
/// until art lands; EnemySprite rows then bind a SpriteComponent.</para>
/// </summary>
public class ArenaEnemyBrain : GameComponent
{
    /// <summary>Skitterer strafe jitter amplitude (feel constant).</summary>
    public const float SkittererJitterAmplitude = 26f;

    /// <summary>Skitterer strafe jitter frequency (Hz, feel constant).</summary>
    public const float SkittererJitterFrequency = 3.2f;

    /// <summary>Melee contact damage cooldown in seconds (feel constant; a
    /// per-row cooldown column is a phase-3 data candidate).</summary>
    public const float ContactCooldownSeconds = 0.8f;

    /// <summary>Bomber fuse between arming and detonating (feel constant).</summary>
    public const float BomberFuseSeconds = 0.5f;

    public string RowName { get; set; } = "";

    public ArenaEnemyDataComponent? Row { get; private set; }
    public HealthComponent? Health { get; private set; }
    public float Scale { get; private set; } = 1f;
    public bool IsDead { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    private float _contactCooldown;
    private float _jitterPhase;
    private float _fuseTimer = -1f; // -1 = not armed
    private bool _configured;
    private EnemySpawner? _spawner;

    public Vector2 Position
        => gameObject?.GetComponent<TransformComponent>()?.WorldPosition ?? Vector2.Zero;

    public void Configure(EnemySpawner spawner)
    {
        _spawner = spawner;
        var scene = gameObject?.ContextScene;
        var row = ArenaRuntimeUtil.FindRow<ArenaEnemyDataComponent>(scene, spawner.EnemiesDatabaseName, RowName);
        if(row == null || gameObject == null || gameObject._isDestroyed)
        {
            LastMessage = $"No Enemies row '{RowName}'";
            return;
        }

        Row = row;
        _configured = true;
        Scale = MathF.Max(0.1f, row.Scale);

        var transform = gameObject.GetComponent<TransformComponent>();
        if(transform != null)
        {
            var size = ProjectileSystem.EnemyBaseRadius * 2f * Scale;
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(size, size);
        }

        Health = gameObject.GetComponent<HealthComponent>();
        if(Health == null)
            Health = gameObject.AddComponent<HealthComponent>();
        Health.Configure(Math.Max(1, row.MaxHp), row.DisplayName);
        Health.Died += OnHealthDepleted;
    }

    /// <summary>Ticked by WaveDirector via the spawner registry.</summary>
    public void Tick(float deltaTime, IReadOnlyList<PlayerController> players)
    {
        var scene = gameObject?.ContextScene;
        if(!ArenaRuntimeUtil.IsPlaying(scene) || ArenaRuntimeUtil.IsPaused(scene))
            return;
        if(!_configured)
        {
            if(_spawner == null)
                return;
            Configure(_spawner);
        }
        if(IsDead || Row == null || gameObject == null || gameObject._isDestroyed)
            return;

        if(_contactCooldown > 0f)
            _contactCooldown = MathF.Max(0f, _contactCooldown - deltaTime);

        var target = FindNearestPlayer(players);
        if(target == null)
            return; // no living player: hold position (wave-complete still triggers)

        var transform = gameObject.GetComponent<TransformComponent>();
        if(transform == null)
            return;

        var behavior = (Row.ContactBehavior ?? string.Empty).Trim();
        if(string.Equals(behavior, "Explode", StringComparison.OrdinalIgnoreCase))
        {
            TickBomber(deltaTime, transform, target);
            return;
        }

        TickChase(deltaTime, transform, target);
    }

    private void TickChase(float deltaTime, TransformComponent transform, PlayerController target)
    {
        var toPlayer = target.Position - transform.WorldPosition;
        var distance = toPlayer.Length();
        if(distance < 0.001f)
            return;
        var direction = toPlayer / distance;

        // Skitterer archetype: add a small perpendicular strafe jitter.
        var rowName = Row!.DisplayName ?? string.Empty;
        if(string.Equals(rowName, "Skitterer", StringComparison.OrdinalIgnoreCase))
        {
            _jitterPhase += deltaTime * SkittererJitterFrequency * MathF.PI * 2f;
            var perpendicular = new Vector2(-direction.Y, direction.X);
            direction += perpendicular * MathF.Sin(_jitterPhase) * (SkittererJitterAmplitude / MathF.Max(1f, distance) * 2f);
            if(direction.LengthSquared() > 0.001f)
                direction = Vector2.Normalize(direction);
        }

        var speed = MathF.Max(1f, Row.MoveSpeed);
        transform.WorldPosition += direction * speed * deltaTime;

        // Melee contact damage (Crawler/Skitterer/Bruiser rows).
        var contactReach = ProjectileSystem.EnemyBaseRadius * Scale + PlayerController.BodyRadius;
        if(distance <= contactReach && _contactCooldown <= 0f)
        {
            var health = target.Health;
            health?.TakeDamage(Math.Max(1, Row.Damage));
            _contactCooldown = ContactCooldownSeconds;
            LastMessage = $"Chipped {target.gameObject?.Name} for {Row.Damage}";
        }
    }

    private void TickBomber(float deltaTime, TransformComponent transform, PlayerController target)
    {
        var explodeRadius = MathF.Max(1f, Row!.ExplodeRadius);
        var distanceToPlayer = Vector2.Distance(transform.WorldPosition, target.Position);

        if(_fuseTimer < 0f)
        {
            var speed = MathF.Max(1f, Row.MoveSpeed);
            var direction = distanceToPlayer > 0.001f ? (target.Position - transform.WorldPosition) / distanceToPlayer : Vector2.Zero;
            transform.WorldPosition += direction * speed * deltaTime;

            if(distanceToPlayer <= explodeRadius)
            {
                _fuseTimer = BomberFuseSeconds;
                LastMessage = "Armed";
                Log.Info($"[Arena] Bomber armed (fuse {BomberFuseSeconds:0.0}s)");
            }
            return;
        }

        // Armed: hold still, then detonate.
        _fuseTimer -= deltaTime;
        if(_fuseTimer > 0f)
            return;
        _fuseTimer = -1f;
        Explode(transform.WorldPosition, explodeRadius);
    }

    private void Explode(Vector2 center, float radius)
    {
        var scene = gameObject?.ContextScene;
        ArenaSounds.Play(scene, ArenaSounds.ExplosionLarge);
        ArenaParticles.Spawn(scene, ArenaParticles.DeathExplosionLarge, center);
        // Network mirror: bomber detonation effect on clients.
        ArenaNetRuntime.DirectorOf(scene)?.BroadcastEnemyDeath(center, ArenaParticles.DeathExplosionLarge, ArenaSounds.ExplosionLarge);

        var players = _spawner?.Players;
        if(players != null)
        {
            foreach(var player in players)
            {
                if(player == null || player.IsDead || player.Health == null)
                    continue;
                if(Vector2.DistanceSquared(center, player.Position) > radius * radius)
                    continue;
                player.Health.TakeDamage(Math.Max(1, Row?.Damage ?? 1));
            }
        }

        LastMessage = "Detonated";
        Log.Info($"[Arena] Bomber detonated at ({center.X:0},{center.Y:0}) r={radius:0}");
        Die(scoreAwarded: false);
    }

    private PlayerController? FindNearestPlayer(IReadOnlyList<PlayerController> players)
    {
        PlayerController? best = null;
        var bestDistance = float.MaxValue;
        var myPosition = Position;
        foreach(var player in players)
        {
            if(player == null || player.IsDead || player.gameObject == null || player.gameObject._isDestroyed)
                continue;
            var distance = Vector2.DistanceSquared(player.Position, myPosition);
            if(distance < bestDistance)
            {
                bestDistance = distance;
                best = player;
            }
        }
        return best;
    }

    /// <summary>Applies damage (projectiles/explosions); returns the amount taken.</summary>
    public int TakeDamage(int amount)
    {
        if(!_configured)
        {
            if(_spawner == null)
                return 0;
            Configure(_spawner);
        }
        if(IsDead || Health == null)
            return 0;
        return Health.TakeDamage(amount);
    }

    private void OnHealthDepleted(HealthComponent health)
    {
        if(IsDead)
            return;
        Die(scoreAwarded: true);
    }

    private void Die(bool scoreAwarded)
    {
        if(IsDead)
            return;
        IsDead = true;

        var scene = gameObject?.ContextScene;
        if(scoreAwarded)
        {
            ArenaParticles.Spawn(scene, Row?.DeathParticles, Position);
            ArenaSounds.Play(scene, ArenaSounds.DeathSoundFor(Row));
            // Network mirror: death effect on clients (the entity despawn
            // itself replicates through the session).
            ArenaNetRuntime.DirectorOf(scene)?.BroadcastEnemyDeath(Position, Row?.DeathParticles, ArenaSounds.DeathSoundFor(Row));
        }

        _spawner?.OnEnemyDied(this, scoreAwarded);
        gameObject?.Destroy();
    }

    public override void OnDestroy()
    {
        if(Health != null)
            Health.Died -= OnHealthDepleted;
        base.OnDestroy();
    }
}
