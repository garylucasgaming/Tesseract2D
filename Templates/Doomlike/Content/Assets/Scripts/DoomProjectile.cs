#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Runtime-only billboard projectile for the Doomlike template. Enemy
/// fireballs (<see cref="Friendly"/> false) travel in the raycast world plane,
/// damage the player on contact, and are destroyed by walls or lifetime.
/// Friendly player shots (<see cref="Friendly"/> true) are a visible plasma
/// bolt for the hitscan blaster: they deal no damage and vanish at the hitscan
/// wall/impact distance (or a wall in their path).
/// </summary>
public class DoomProjectile : ScriptComponent
{
    public float DirectionX;
    public float DirectionY = 1f;
    public float Speed = 380f;
    public int Damage = 10;
    public float HitRadius = 26f;
    public float Lifetime = 4f;
    public float MaxDistance;
    public bool Friendly;
    public string SpriteSheetPath = "doom_sprites";
    public int SliceIndex = 6;
    public float SpriteSize = 30f;

    public bool HasHitPlayer => _hasHitPlayer;
    public bool HitWall => _hitWall;
    public float RemainingLifetime => _lifetime;
    public float Traveled => _traveled;

    private float FrameDt => DeltaTime;
    private const float MaxSubStep = 8f;

    private bool _initialized;
    private bool _hasHitPlayer;
    private bool _hitWall;
    private float _lifetime;
    private float _traveled;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        EnsureInitialized();
    }

    /// <summary>
    /// Spawns a runtime enemy fireball billboard in <paramref name="scene"/>.
    /// Used by <see cref="DoomEnemy"/> ranged attacks and headless tests.
    /// </summary>
    public static DoomProjectile? Spawn(
        GameScene? scene,
        Vector2 position,
        Vector2 direction,
        int damage,
        float speed = 380f)
    {
        return CreateProjectile(scene, "DoomFireball", position, direction, damage, speed,
            sliceIndex: 6, spriteSize: 30f, hitRadius: 26f, friendly: false, maxDistance: 0f);
    }

    /// <summary>
    /// Spawns the visible plasma bolt for the player's hitscan blaster. It
    /// deals no damage (the hitscan already resolved the hit) and disappears
    /// when it reaches <paramref name="maxDistance"/> or a wall.
    /// </summary>
    public static DoomProjectile? SpawnPlayerShot(
        GameScene? scene,
        Vector2 position,
        Vector2 direction,
        float maxDistance,
        float speed = 1500f)
    {
        return CreateProjectile(scene, "PlayerShot", position, direction, damage: 0, speed,
            sliceIndex: 7, spriteSize: 24f, hitRadius: 0f, friendly: true, maxDistance: Math.Max(4f, maxDistance));
    }

    private static DoomProjectile? CreateProjectile(
        GameScene? scene,
        string name,
        Vector2 position,
        Vector2 direction,
        int damage,
        float speed,
        int sliceIndex,
        float spriteSize,
        float hitRadius,
        bool friendly,
        float maxDistance)
    {
        if (scene == null)
            return null;

        if (direction.LengthSquared() <= 0.000001f)
            direction = new Vector2(1f, 0f);
        else
            direction.Normalize();

        var entity = scene.Spawn(name, position.X, position.Y, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>();
        if (transform != null)
        {
            transform.X = position.X;
            transform.Y = position.Y;
            transform.XOffset = 0f;
            transform.YOffset = 0f;
            transform.SizeX = spriteSize;
            transform.SizeY = spriteSize;
            transform.ScaleX = 1f;
            transform.ScaleY = 1f;
        }

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = false;
        sprite.TexturePath = string.Empty;
        sprite.SpriteSheetPath = "doom_sprites";
        sprite.SliceIndex = sliceIndex;
        sprite.Colour = new Vector3(255f, 255f, 255f);
        sprite.LayerDepth = 0f;

        var projectile = entity.AddComponent<DoomProjectile>();
        projectile.DirectionX = direction.X;
        projectile.DirectionY = direction.Y;
        projectile.Speed = speed;
        projectile.Damage = Math.Max(0, damage);
        projectile.Friendly = friendly;
        projectile.MaxDistance = Math.Max(0f, maxDistance);
        projectile.HitRadius = hitRadius;
        projectile.SliceIndex = sliceIndex;
        projectile.SpriteSize = spriteSize;
        projectile._lifetime = friendly
            ? Math.Max(0.1f, (projectile.MaxDistance / Math.Max(1f, speed)) + 0.35f)
            : Math.Max(0.1f, projectile.Lifetime);
        projectile.EnsureInitialized();
        return projectile;
    }

    public override void Update()
    {
        if (gameObject == null)
            return;

        var scene = gameObject.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        if (DoomRuntimeUtil.IsPaused(scene))
            return;

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;

        EnsureInitialized();

        var direction = new Vector2(DirectionX, DirectionY);
        if (direction.LengthSquared() <= 0.000001f)
        {
            gameObject.Destroy();
            return;
        }
        direction.Normalize();

        var player = DoomRuntimeUtil.FindPlayer(scene);
        var playerTransform = player?.gameObject?.GetComponent<TransformComponent>();
        float stepSpeed = Math.Max(0f, Speed);
        float remaining = stepSpeed * FrameDt;
        Vector2 position = transform.WorldPosition;
        bool hasMaxDistance = MaxDistance > 0f;

        // Sub-step so fast friendly shots cannot tunnel through a wall or the
        // player between frames.
        while (remaining > 0.0001f)
        {
            float step = Math.Min(remaining, MaxSubStep);
            if (hasMaxDistance)
            {
                float remainingRange = MaxDistance - _traveled;
                if (remainingRange <= 0.0001f)
                {
                    gameObject.Destroy();
                    return;
                }
                step = Math.Min(step, remainingRange);
            }

            Vector2 next = position + direction * step;
            if (DoomRuntimeUtil.IsSolidAt(scene, next))
            {
                _hitWall = true;
                DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxHit", next);
                gameObject.Destroy();
                return;
            }

            position = next;
            _traveled += step;
            remaining -= step;

            if (!Friendly && player != null && playerTransform != null && !player.IsDead && !player.HasWon)
            {
                float radius = Math.Max(1f, HitRadius);
                if (Vector2.DistanceSquared(position, playerTransform.WorldPosition) <= radius * radius)
                {
                    _hasHitPlayer = true;
                    player.TakeDamage(Damage);
                    DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxHit", position);
                    gameObject.Destroy();
                    return;
                }
            }

            if (hasMaxDistance && _traveled >= MaxDistance - 0.0001f)
            {
                transform.WorldPosition = position;
                gameObject.Destroy();
                return;
            }
        }

        transform.WorldPosition = position;
        _lifetime -= FrameDt;

        if (_lifetime <= 0f)
            gameObject.Destroy();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;
        _initialized = true;
        if (_lifetime <= 0f)
            _lifetime = Math.Max(0.1f, Lifetime);

        var transform = gameObject?.GetComponent<TransformComponent>();
        var sprite = gameObject?.GetComponent<SpriteComponent>();
        if (transform != null && sprite != null)
        {
            float size = Math.Max(8f, SpriteSize);
            transform.SizeX = size;
            transform.SizeY = size;
            sprite.SpriteSheetPath = string.IsNullOrWhiteSpace(SpriteSheetPath) ? "doom_sprites" : SpriteSheetPath;
            sprite.SliceIndex = SliceIndex;
        }
    }
}
