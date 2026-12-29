#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Owns every live projectile, moves them, and resolves hits against enemies
/// (circle overlap on transform sizes — the arena has no colliders/tilemaps).
/// Lives on the <see cref="ArenaGameCoordinator"/> entity as a plain
/// GameComponent ticked by the coordinator; exposes a fire API to WeaponSystem.
/// Upgrade modifier behavior constants are documented below as phase-3 data
/// candidates (the UpgradeModifier strings themselves come from the databases).
/// </summary>
public class ProjectileSystem : GameComponent
{
    /// <summary>Projectile collision radius before modifiers.</summary>
    public const float BaseRadius = 4f;

    /// <summary>Projectile flight lifetime before despawn (feel constant).</summary>
    public const float BaseLifetime = 1.6f;

    // Explosive modifier tuning (feel constants; data-driven from a future
    // weapon row or upgrade table is a phase-3 candidate).
    public const float ExplosiveRadius = 110f;
    public const float ExplosiveDamageFraction = 0.6f;

    // Enlarged modifier tuning.
    public const float EnlargedRadiusMultiplier = 2f;
    public const float EnlargedDamageMultiplier = 1.25f;

    // Pierce modifier tuning.
    public const int PierceMaxHits = 3;

    /// <summary>Base body radius for an enemy archetype (before row Scale).</summary>
    public const float EnemyBaseRadius = 12f;

    public int LiveCount => _projectiles.Count;

    private readonly List<Projectile> _projectiles = new();

    /// <summary>Fires one projectile (per pellet) for the owning player.</summary>
    public void SpawnProjectile(
        int ownerPlayerId,
        Vector2 origin,
        Vector2 direction,
        ArenaWeaponDataComponent row,
        string modifier)
    {
        var scene = gameObject?.ContextScene;
        if(scene == null || row == null)
            return;

        var entity = scene.Spawn($"Projectile_{row.DisplayName}_{ownerPlayerId}", origin.X, origin.Y, true);
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(ArenaVisuals.ProjectileSize, ArenaVisuals.ProjectileSize);
            transform.WorldPosition = origin;
        }

        var projectile = entity.AddComponent<Projectile>();
        projectile.OwnerPlayerId = ownerPlayerId;
        projectile.Position = origin;
        projectile.Velocity = direction * MathF.Max(1f, row.ProjectileSpeed);
        projectile.Damage = Math.Max(1, row.Damage);

        ApplyModifier(projectile, modifier);
        EnemySpawner.BindSprite(entity, row.ProjectileSprite, scene, DrawLayer.Background, ArenaVisuals.DepthProjectile);
        // Networking: projectiles are server-authoritative — the replica moves
        // via transform snapshots (no client-side simulation) and carries the
        // synced sprite sheet/slice.
        ArenaNetIdentity.AttachReplication(
            entity, ArenaNetIdentity.KindProjectile, ownerPlayerId, 1f,
            nameof(TransformComponent), nameof(ArenaNetIdentity), nameof(SpriteComponent));

        _projectiles.Add(projectile);
    }

    private static void ApplyModifier(Projectile projectile, string? modifier)
    {
        switch((modifier ?? string.Empty).Trim())
        {
            case WeaponSystem.ModifierPierce:
                projectile.Pierce = true;
                projectile.PierceHitsLeft = PierceMaxHits;
                break;

            case WeaponSystem.ModifierExplosive:
                projectile.Explosive = true;
                projectile.ExplosionRadius = ExplosiveRadius;
                projectile.ExplosionDamageFraction = ExplosiveDamageFraction;
                break;

            case WeaponSystem.ModifierEnlarged:
                projectile.Enlarged = true;
                projectile.Radius = BaseRadius * EnlargedRadiusMultiplier;
                projectile.Damage = (int)MathF.Round(projectile.Damage * EnlargedDamageMultiplier);
                break;
        }
    }

    /// <summary>Moves projectiles, resolves hits, despawns expired ones.
    /// Ticked by ArenaGameCoordinator.</summary>
    public void Tick(float deltaTime, IReadOnlyList<ArenaEnemyBrain> enemies)
    {
        var scene = gameObject?.ContextScene;
        if(!ArenaRuntimeUtil.IsPlaying(scene))
            return;

        for(var i = _projectiles.Count - 1; i >= 0; i--)
        {
            var projectile = _projectiles[i];
            if(projectile.gameObject == null || projectile.gameObject._isDestroyed)
            {
                _projectiles.RemoveAt(i);
                continue;
            }

            projectile.Lifetime -= deltaTime;
            projectile.Position += projectile.Velocity * deltaTime;

            var transform = projectile.gameObject.GetComponent<TransformComponent>();
            if(transform != null)
                transform.WorldPosition = projectile.Position;

            if(projectile.Lifetime <= 0f)
            {
                if(projectile.Explosive)
                    Detonate(projectile, enemies);
                Despawn(i);
                continue;
            }

            if(ResolveHits(projectile, enemies))
                Despawn(i);
        }
    }

    /// <summary>Returns true when the projectile must despawn after resolving.</summary>
    private bool ResolveHits(Projectile projectile, IReadOnlyList<ArenaEnemyBrain> enemies)
    {
        var despawn = false;
        for(var i = 0; i < enemies.Count; i++)
        {
            var enemy = enemies[i];
            if(enemy == null || enemy.IsDead || enemy.gameObject == null || enemy.gameObject._isDestroyed)
                continue;

            var key = enemy.gameObject.Name ?? string.Empty;
            if(projectile.HitEnemies.Contains(key))
                continue;

            var enemyRadius = ProjectileSystem.EnemyBaseRadius * enemy.Scale;
            var reach = projectile.Radius + enemyRadius;
            var hitPosition = GetEnemyHitPosition(enemy, projectile.OwnerPlayerId);
            if(Vector2.DistanceSquared(projectile.Position, hitPosition) > reach * reach)
                continue;

            var applied = enemy.TakeDamage(projectile.Damage);
            projectile.HitEnemies.Add(key);
            if(applied <= 0)
                continue;

            despawn = true;
            ArenaParticles.Spawn(
                gameObject?.ContextScene,
                ArenaParticles.ImpactSparksKey,
                projectile.Position,
                MathF.Atan2(projectile.Velocity.Y, projectile.Velocity.X),
                0.5f);
            if(projectile.Explosive)
                Detonate(projectile, enemies, skipEnemy: enemy);

            if(projectile.Pierce && projectile.PierceHitsLeft > 0)
            {
                projectile.PierceHitsLeft--;
                if(projectile.PierceHitsLeft > 0)
                    despawn = false; // keep flying through
            }
        }

        return despawn;
    }

    /// <summary>Explosive modifier: damages every enemy in the blast radius.</summary>
    private void Detonate(Projectile projectile, IReadOnlyList<ArenaEnemyBrain> enemies, ArenaEnemyBrain? skipEnemy = null)
    {
        var radius = projectile.ExplosionRadius;
        if(radius <= 0f)
            return;
        for(var i = 0; i < enemies.Count; i++)
        {
            var enemy = enemies[i];
            if(enemy == null || enemy == skipEnemy || enemy.IsDead)
                continue;
            var hitPosition = GetEnemyHitPosition(enemy, projectile.OwnerPlayerId);
            if(Vector2.DistanceSquared(projectile.Position, hitPosition) > radius * radius)
                continue;
            enemy.TakeDamage((int)MathF.Round(projectile.Damage * projectile.ExplosionDamageFraction));
        }
    }

    /// <summary>
    /// Lag-compensated enemy position for hit tests: on a hosting session a
    /// remote client's projectile tests the enemy where that shooter saw it
    /// (rewound on the replication clock by ArenaNetDirector.GetHitPosition);
    /// offline, local-host shots and missing history use the live position.
    /// </summary>
    private static Vector2 GetEnemyHitPosition(ArenaEnemyBrain enemy, int ownerPlayerId)
    {
        var director = ArenaNetDirector.Active;
        if(director == null)
            return enemy.Position;
        var shooterConnection = director.ConnectionIdForPlayer(ownerPlayerId);
        return director.GetHitPosition(enemy.gameObject, shooterConnection);
    }

    private void Despawn(int index)
    {
        var projectile = _projectiles[index];
        _projectiles.RemoveAt(index);
        projectile.gameObject?.Destroy();
    }
}
