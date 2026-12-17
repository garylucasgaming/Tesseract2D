#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Runtime-only spell projectile spawned by <see cref="HeroController.CastSpell"/>.
/// Moves along its configured direction, damages the first live
/// <see cref="ChaseEnemy"/> within 14px and destroys itself on hit or when its
/// range-derived lifetime expires.
/// </summary>
public class SpellProjectile : ScriptComponent
{
    // Serialized/configured motion and presentation values.
    public float DirectionX;
    public float DirectionY = 1f;
    public float Speed = 180f;
    public float Range = 160f;
    public float Lifetime = 1f;
    public string SheetPath = "dungeon_tiles";
    public int IconSlice;
    public float TintR = 1f;
    public float TintG = 1f;
    public float TintB = 1f;

    public int Damage => _damage;
    public string Element => _element;
    public bool HasHit => _hasHit;

    private const float FrameDt = 1f / 60f;
    private const float HitRadius = 14f;

    private int _damage;
    private string _element = "None";
    private bool _hasHit;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
    }

    /// <summary>Copies spell data into this projectile and derives Lifetime from Range/Speed.</summary>
    public void Configure(SpellDataComponent spell, Vector2 direction)
    {
        if (spell == null)
            return;

        Speed = spell.ProjectileSpeed;
        Range = spell.Range;
        _damage = spell.Damage;
        _element = string.IsNullOrWhiteSpace(spell.Element) ? "None" : spell.Element;
        IconSlice = spell.IconSlice;
        TintR = spell.TintR;
        TintG = spell.TintG;
        TintB = spell.TintB;

        if (direction.LengthSquared() <= 0.0001f)
            direction = new Vector2(0f, 1f);
        direction.Normalize();
        DirectionX = direction.X;
        DirectionY = direction.Y;

        Lifetime = Speed > 0f ? Range / Speed : 0f;
    }

    public override void Update()
    {
        if (gameObject == null)
            return;

        var scene = gameObject.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;

        var direction = new Vector2(DirectionX, DirectionY);
        if (direction.LengthSquared() > 0.0001f)
            direction.Normalize();

        transform.WorldPosition += direction * Speed * FrameDt;
        Lifetime -= FrameDt;

        Vector2 position = transform.WorldPosition;
        if (scene.Entities != null)
        {
            foreach (var entity in scene.Entities.GetSerializableEntities())
            {
                if (entity == null || !entity.isActive)
                    continue;

                var enemy = entity.GetComponent<ChaseEnemy>();
                if (enemy == null || enemy.IsDead)
                    continue;

                var enemyTransform = entity.GetComponent<TransformComponent>();
                if (enemyTransform == null)
                    continue;

                if (Vector2.DistanceSquared(position, enemyTransform.WorldPosition) > HitRadius * HitRadius)
                    continue;

                enemy.TakeDamage(Damage, Element);
                _hasHit = true;
                gameObject.Destroy();
                return;
            }
        }

        if (Lifetime <= 0f)
            gameObject.Destroy();
    }
}
