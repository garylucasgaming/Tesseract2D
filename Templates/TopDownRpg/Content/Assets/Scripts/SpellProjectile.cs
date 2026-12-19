#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Spell projectile spawned from the authored SpellProjectile prefab by
/// <see cref="HeroController.CastSpell"/>. Moves along its configured
/// direction with a swept solid-tile check (no tunneling), damages the first
/// live <see cref="ChaseEnemy"/> within 14px and destroys itself on hit or
/// when its range-derived lifetime expires.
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

    private float FrameDt => DeltaTime;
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

        // Doc 35 §8: frozen while the shell pause menu owns the scene.
        if (RpgRuntimeUtil.IsPaused(scene))
            return;

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;

        var direction = new Vector2(DirectionX, DirectionY);
        if (direction.LengthSquared() > 0.0001f)
            direction.Normalize();

        // Swept wall check first (doc 35 §6.1): a fast projectile must not
        // tunnel through a thin solid tile, so the whole per-frame segment is
        // tested at half-tile steps before the transform moves.
        var previous = transform.WorldPosition;
        var next = previous + direction * Speed * FrameDt;
        if (RpgRuntimeUtil.SegmentCrossesSolid(scene, previous, next))
        {
            gameObject.Destroy();
            return;
        }

        transform.WorldPosition = next;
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
