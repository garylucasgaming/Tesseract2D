#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Per-projectile gameplay state on a runtime-spawned scene entity. Created by
/// <see cref="ProjectileSystem.SpawnProjectile"/>; moved and collided by that
/// system (plain GameComponents on runtime entities are not ticked by the
/// script system — Survival's EnemyBrain pattern).
/// <para>TODO(phase 3): sprite placeholder — projectile entities are invisible
/// until art lands; ProjectileSprite rows then bind a SpriteComponent.</para>
/// </summary>
public class Projectile : GameComponent
{
    public int OwnerPlayerId { get; set; }
    public Vector2 Position { get; set; }
    public Vector2 Velocity { get; set; }

    /// <summary>Seconds until despawn (feel constant default; overridable).</summary>
    public float Lifetime { get; set; } = ProjectileSystem.BaseLifetime;

    /// <summary>Collision radius in world units.</summary>
    public float Radius { get; set; } = ProjectileSystem.BaseRadius;

    public int Damage { get; set; }

    // --- Upgrade modifier state, applied at weapon level by WeaponSystem ---
    public bool Pierce { get; set; }

    /// <summary>Remaining enemies this projectile may hit with Pierce.</summary>
    public int PierceHitsLeft { get; set; }

    public bool Explosive { get; set; }
    public bool Enlarged { get; set; }
    public float ExplosionRadius { get; set; }
    public float ExplosionDamageFraction { get; set; }

    /// <summary>Enemies already hit (Pierce dedup).</summary>
    public readonly HashSet<string> HitEnemies = new(StringComparer.Ordinal);
}
