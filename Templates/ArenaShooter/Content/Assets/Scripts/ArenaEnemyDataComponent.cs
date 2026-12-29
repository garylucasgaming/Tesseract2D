#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing an enemy archetype. Rows live in
/// <c>Enemies.database</c>; the ArenaShooter gameplay assembly prefixes the
/// type to avoid colliding with other templates.
/// </summary>
public class ArenaEnemyDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Enemy";

    public int MaxHp { get; set; } = 10;

    /// <summary>World units per second toward the nearest player.</summary>
    public float MoveSpeed { get; set; } = 50f;

    /// <summary>Damage per melee contact tick (or the explosion's base damage).</summary>
    public int Damage { get; set; } = 6;

    /// <summary>Score awarded when this enemy dies.</summary>
    public int ScoreValue { get; set; } = 10;

    /// <summary>"Melee" chips players on contact; "Explode" detonates when close
    /// (see <see cref="ExplodeRadius"/>).</summary>
    public string ContactBehavior { get; set; } = "Melee";

    /// <summary>Explosion damage radius in world units; only used when
    /// <see cref="ContactBehavior"/> is "Explode".</summary>
    public float ExplodeRadius { get; set; }

    /// <summary>Uniform sprite/world scale for this archetype.</summary>
    public float Scale { get; set; } = 1f;

    /// <summary>Enemy sprite asset key; empty until art lands.</summary>
    public string EnemySprite { get; set; } = "";

    /// <summary>Death particle effect key; empty until art lands.</summary>
    public string DeathParticles { get; set; } = "";
}
