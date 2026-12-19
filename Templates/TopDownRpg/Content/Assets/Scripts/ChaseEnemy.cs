#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Chase/scan enemy driven by an <see cref="EnemyDataComponent"/> row and a
/// sibling <see cref="PathfinderComponent"/>. Keeps its sprite/tint and
/// move speed in sync with the row, requests A* paths toward the player while
/// within ChaseRadius, and deals contact damage inside AttackRange. Kinematic
/// pathfinding moves the transform, so enemies carry no physics body.
/// </summary>
public class ChaseEnemy : ScriptComponent
{
    public EnemyDataComponent? Row => _row;
    public int Health => _health;
    public int MaxHealth => _maxHealth;
    public bool IsDead => _isDead;
    public int LastDamageTaken => _lastDamageTaken;

    private float FrameDt => DeltaTime;
    private const string EnemySheetPath = "dungeon_tiles";

    private EnemyDataComponent? _row;
    private int _health;
    private int _maxHealth;
    private bool _isDead;
    private int _lastDamageTaken;
    private bool _initialized;
    private float _attackTimer;
    private float _repathTimer;
    private float _attackPulseTime;
    private const float AttackPulseDuration = 0.18f;

    // Cached presenter/actor references: the player entity is stable for the
    // lifetime of a scene, so it is looked up once instead of per frame.
    private HeroController? _hero;
    private TransformComponent? _playerTransform;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        _initialized = true;
        InitializeFromRow();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;
        InitializeFromRow();
    }

    private void InitializeFromRow()
    {
        if (gameObject == null)
            return;

        var slot = gameObject.GetComponent<DataLinkComponent>();
        _row = slot?.GetRow<EnemyDataComponent>();

        _maxHealth = _row?.MaxHealth ?? 0;
        _health = _maxHealth;
        _isDead = false;
        _lastDamageTaken = 0;
        _attackTimer = 0f;
        _repathTimer = 0f;

        if (_row != null)
        {
            var sprite = gameObject.GetComponent<SpriteComponent>();
            if (sprite != null)
            {
                sprite.SpriteSheetPath = string.IsNullOrWhiteSpace(_row.IconSheet) ? EnemySheetPath : _row.IconSheet;
                sprite.SliceIndex = _row.IconSlice;
                sprite.Colour = RpgRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
            }

            var pathfinder = gameObject.GetComponent<PathfinderComponent>();
            if (pathfinder != null)
                pathfinder.MoveSpeed = _row.MoveSpeed;
        }
    }

    /// <summary>Element damage multiplier: weakness 1.5x, resistance 0.5x; neutral elements are 1x.</summary>
    public float DamageMultiplierFor(string element)
    {
        EnsureInitialized();
        string incoming = string.IsNullOrWhiteSpace(element) ? "None" : element.Trim();
        if (_row == null || IsNeutral(incoming))
            return 1f;

        float multiplier = 1f;
        if (!IsNeutral(_row.Weakness) &&
            string.Equals(_row.Weakness.Trim(), incoming, StringComparison.OrdinalIgnoreCase))
        {
            multiplier *= 1.5f;
        }

        if (!IsNeutral(_row.Resistance) &&
            string.Equals(_row.Resistance.Trim(), incoming, StringComparison.OrdinalIgnoreCase))
        {
            multiplier *= 0.5f;
        }

        return multiplier;
    }

    /// <summary>Applies elemental damage (minimum 1), records the final value and dies at 0 health.</summary>
    public void TakeDamage(int amount, string element)
    {
        EnsureInitialized();
        if (_isDead)
            return;

        float multiplier = DamageMultiplierFor(element);
        int final = Math.Max(1, (int)Math.Round(amount * multiplier));
        _lastDamageTaken = final;
        _health -= final;

        var scene = gameObject?.ContextScene;
        var hitPosition = gameObject?.GetComponent<TransformComponent>()?.WorldPosition ?? Vector2.Zero;
        RpgRuntimeUtil.SpawnCombatFx(scene, "EnemyHit", hitPosition, 0f, 8, 4, 0.16f, 0.75f, 1.05f);

        if (_health <= 0)
            Die();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        // Doc 35 §8: frozen while the shell pause menu owns the scene.
        if (RpgRuntimeUtil.IsPaused(scene))
            return;

        if (_isDead)
            return;

        EnsureInitialized();
        if (gameObject == null)
            return;

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;

        var pathfinder = gameObject.GetComponent<PathfinderComponent>();

        if (_attackTimer > 0f)
            _attackTimer = Math.Max(0f, _attackTimer - FrameDt);
        if (_repathTimer > 0f)
            _repathTimer = Math.Max(0f, _repathTimer - FrameDt);
        if (_attackPulseTime > 0f)
        {
            _attackPulseTime = Math.Max(0f, _attackPulseTime - FrameDt);
            float pulse = 1f + 0.22f * (_attackPulseTime / AttackPulseDuration);
            transform.Scale = new Vector2(pulse, pulse);
        }
        else if (transform.Scale != Vector2.One)
        {
            transform.Scale = Vector2.One;
        }

        if (_hero == null || _hero.gameObject == null)
            _hero = RpgRuntimeUtil.FindHero(scene);
        if (_playerTransform == null || _playerTransform.gameObject == null)
            _playerTransform = RpgRuntimeUtil.FindEntity(scene, "Player")?.GetComponent<TransformComponent>();
        var hero = _hero;
        var playerTransform = _playerTransform;

        if (_row == null || hero == null || playerTransform == null || hero.IsDialogueOpen)
        {
            if (pathfinder != null && pathfinder.State != PathState.Idle)
                pathfinder.ClearTarget();
            return;
        }

        Vector2 enemyPosition = transform.WorldPosition;
        Vector2 playerPosition = playerTransform.WorldPosition;
        float distance = Vector2.Distance(enemyPosition, playerPosition);

        if (distance <= _row.AttackRange)
        {
            if (pathfinder != null && pathfinder.State != PathState.Idle)
                pathfinder.ClearTarget();

            if (_attackTimer <= 0f)
            {
                Vector2 towardPlayer = playerPosition - enemyPosition;
                if (towardPlayer.LengthSquared() > 0.0001f)
                    towardPlayer.Normalize();
                else
                    towardPlayer = new Vector2(0f, 1f);

                RpgRuntimeUtil.SpawnCombatFx(
                    scene,
                    "EnemyAttack",
                    enemyPosition + towardPlayer * 12f,
                    (float)Math.Atan2(towardPlayer.Y, towardPlayer.X),
                    4,
                    4,
                    0.22f,
                    1.0f,
                    1.22f);

                _attackPulseTime = AttackPulseDuration;
                hero.TakeDamage(_row.Damage, "None");
                _attackTimer = Math.Max(0f, _row.AttackCooldown);
            }

            return;
        }

        if (distance <= _row.ChaseRadius)
        {
            if (pathfinder != null &&
                (_repathTimer <= 0f ||
                 pathfinder.State == PathState.Idle ||
                 pathfinder.State == PathState.Completed))
            {
                pathfinder.RequestPath(playerPosition);
                _repathTimer = 0.5f;
            }

            return;
        }

        if (distance > _row.ChaseRadius + 40f)
        {
            if (pathfinder != null && pathfinder.State != PathState.Idle)
                pathfinder.ClearTarget();
        }
    }

    private void Die()
    {
        _isDead = true;
        var scene = gameObject?.ContextScene;
        var hero = RpgRuntimeUtil.FindHero(scene);
        hero?.NotifyEnemyDefeated(this);
        RpgRuntimeUtil.PlayNamedSfx(scene, hero?.SfxHit, "SfxHit");
        gameObject?.Destroy();
    }

    private static bool IsNeutral(string? element)
    {
        return string.IsNullOrWhiteSpace(element) ||
               string.Equals(element!.Trim(), "None", StringComparison.OrdinalIgnoreCase);
    }
}
