#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Three-kind Doomlike enemy driven by serialized tuning fields and the
/// Kind string ("Chaser", "Ranged", "Tank"): line-of-sight pursuit with BFS
/// fallback, ranged spacing/strafing fireballs, melee attacks, aggro, hit
/// flash and death notification to the player.
/// </summary>
public class DoomEnemy : ScriptComponent
{
    public string Kind = "Chaser";
    public int MaxHealth = 30;
    public float MoveSpeed = 90f;
    public int AttackDamage = 8;
    public float AttackRange = 40f;
    public float AttackCooldown = 1.0f;
    public float AggroRadius = 460f;
    public float PreferredRange = 320f;
    public float ProjectileSpeed = 380f;

    /// <summary>Scale amplitudes applied to the CurveTweenComponent values.</summary>
    public float BreathAmplitude = 0.025f;
    public float HitStretchAmplitude = 0.35f;
    public float HitSquashAmplitude = 0.24f;
    public float AttackStretchAmplitude = 0.12f;
    public float AttackSquashAmplitude = 0.10f;

    public string EnemyKind => Kind;
    public int CurrentHealth => _initialized ? _health : MaxHealthValue;
    public int MaxHealthValue => _initialized ? _maxHealth : Math.Max(1, MaxHealth);
    public bool IsDead => _isDead;
    public bool IsAggro => _isAggro;
    public bool TweensReady =>
        _hitTween is { HasCurve: true } &&
        _attackTween is { HasCurve: true } &&
        _breathTween is { HasCurve: true };
    public bool CurvesLoaded => TweensReady;

    private const float FrameDt = 1f / 60f;
    private const float CollisionRadius = 14f;
    private const float FlashDuration = 0.08f;
    private const float CloseAggroRange = 130f;
    private const float RangedBand = 56f;
    private static readonly Vector3 FlashWhite = new Vector3(255f, 255f, 255f);

    private bool _initialized;
    private int _health;
    private int _maxHealth;
    private bool _isDead;
    private bool _isAggro;
    private float _attackTimer;
    private float _flashTimer;
    private float _strafeSign = 1f;
    private SpriteComponent? _sprite;
    private TransformComponent? _transform;
    private CurveTweenComponent? _hitTween;
    private CurveTweenComponent? _attackTween;
    private CurveTweenComponent? _breathTween;
    private Vector3 _baseColour;
    private float _baseScaleX = 1f;
    private float _baseScaleY = 1f;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;

        EnsureInitialized();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        if (_isDead)
            return;

        EnsureInitialized();

        if (_attackTimer > 0f)
            _attackTimer = Math.Max(0f, _attackTimer - FrameDt);

        if (_flashTimer > 0f)
        {
            _flashTimer -= FrameDt;
            if (_flashTimer <= 0f)
            {
                _flashTimer = 0f;
                RestoreSpriteColour();
            }
        }

        UpdateScaleAnimation();

        if (gameObject == null)
            return;

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;

        var player = DoomRuntimeUtil.FindPlayer(scene);
        var playerTransform = player?.gameObject?.GetComponent<TransformComponent>();
        if (player == null || playerTransform == null || player.IsDead || player.HasWon)
            return;

        Vector2 enemyPos = transform.WorldPosition;
        Vector2 playerPos = playerTransform.WorldPosition;
        Vector2 toPlayer = playerPos - enemyPos;
        float distance = toPlayer.Length();
        bool hasLos = DoomRuntimeUtil.HasLineOfSight(scene, enemyPos, playerPos);

        if (!_isAggro)
        {
            if (distance <= AggroRadius && (hasLos || distance < CloseAggroRange))
                Alert();
            if (!_isAggro)
                return;
        }

        if (!float.IsFinite(distance))
            return;

        if (string.Equals(Kind?.Trim(), "Ranged", StringComparison.OrdinalIgnoreCase))
            transform.WorldPosition = UpdateRanged(scene, player, enemyPos, playerPos, toPlayer, distance, hasLos);
        else
            transform.WorldPosition = UpdateMelee(scene, player, enemyPos, playerPos, distance, hasLos);
    }

    private Vector2 UpdateMelee(
        GameScene? scene,
        DoomPlayer player,
        Vector2 enemyPos,
        Vector2 playerPos,
        float distance,
        bool hasLos)
    {
        if (hasLos && distance <= AttackRange)
        {
            if (_attackTimer <= 0f)
            {
                player.TakeDamage(AttackDamage);
                _attackTimer = Math.Max(0f, AttackCooldown);
                _attackTween?.Play();
            }

            return enemyPos;
        }

        Vector2 pos = enemyPos;
        if (hasLos)
        {
            if (distance > 0.0001f)
                MoveTowardPoint(scene, ref pos, playerPos, MoveSpeed);
        }
        else
        {
            MoveAlongPath(scene, ref pos, playerPos, MoveSpeed);
        }

        return pos;
    }

    private Vector2 UpdateRanged(
        GameScene? scene,
        DoomPlayer player,
        Vector2 enemyPos,
        Vector2 playerPos,
        Vector2 toPlayer,
        float distance,
        bool hasLos)
    {
        if (hasLos && distance > 0.001f && distance <= Math.Max(0f, AttackRange) && _attackTimer <= 0f)
        {
            Vector2 direction = toPlayer / distance;
            Vector2 spawnPos = enemyPos + direction * 26f;
            if (DoomRuntimeUtil.IsSolidAt(scene, spawnPos))
                spawnPos = enemyPos;
            DoomProjectile.Spawn(scene, spawnPos, direction, AttackDamage, ProjectileSpeed);
            DoomRuntimeUtil.PlayNamedSfx(scene, "SfxFireball");
            _attackTimer = Math.Max(0.05f, AttackCooldown);
            _attackTween?.Play();
            if (player.IsDead || player.HasWon)
                return enemyPos;
        }

        Vector2 pos = enemyPos;
        float preferred = Math.Max(0f, PreferredRange);

        if (distance > preferred + RangedBand)
        {
            if (hasLos)
                MoveTowardPoint(scene, ref pos, playerPos, MoveSpeed);
            else
                MoveAlongPath(scene, ref pos, playerPos, MoveSpeed);
        }
        else if (distance < preferred - RangedBand)
        {
            Vector2 away = enemyPos - playerPos;
            if (away.LengthSquared() <= 0.000001f)
                away = new Vector2(-1f, 0f);
            else
                away.Normalize();

            DoomRuntimeUtil.TryMoveCircle(scene, ref pos, away * (MoveSpeed * FrameDt), CollisionRadius);
        }
        else
        {
            Vector2 normal = distance > 0.0001f ? toPlayer / distance : new Vector2(1f, 0f);
            Vector2 strafe = new Vector2(-normal.Y, normal.X) * _strafeSign;
            Vector2 delta = strafe * (MoveSpeed * FrameDt);
            Vector2 before = pos;
            DoomRuntimeUtil.TryMoveCircle(scene, ref pos, delta, CollisionRadius);

            float desiredSq = delta.LengthSquared();
            if (desiredSq > 0.000001f && Vector2.DistanceSquared(before, pos) < desiredSq * 0.04f)
                _strafeSign = -_strafeSign;
        }

        return pos;
    }

    private static void MoveTowardPoint(GameScene? scene, ref Vector2 pos, Vector2 target, float speed)
    {
        Vector2 toTarget = target - pos;
        float length = toTarget.Length();
        if (length <= 0.0001f || speed <= 0f)
            return;

        Vector2 delta = (toTarget / length) * (speed * FrameDt);
        DoomRuntimeUtil.TryMoveCircle(scene, ref pos, delta, CollisionRadius);
    }

    private static void MoveAlongPath(GameScene? scene, ref Vector2 pos, Vector2 target, float speed)
    {
        var map = DoomRuntimeUtil.ResolveMap(scene);
        if (map == null)
        {
            MoveTowardPoint(scene, ref pos, target, speed);
            return;
        }

        DoomRuntimeUtil.WorldToCell(map, pos, out int fromX, out int fromY);
        DoomRuntimeUtil.WorldToCell(map, target, out int toX, out int toY);

        if (DoomRuntimeUtil.TryNextStep(scene, fromX, fromY, toX, toY, out Vector2 nextCenter))
            MoveTowardPoint(scene, ref pos, nextCenter, speed);
        else
            MoveTowardPoint(scene, ref pos, target, speed);
    }

    public void TakeDamage(int amount)
    {
        EnsureInitialized();
        if (_isDead)
            return;

        int damage = Math.Max(1, amount);
        _health -= damage;

        if (!_isAggro)
            Alert();

        _flashTimer = FlashDuration;
        _hitTween?.Play();
        if (_sprite != null)
            _sprite.Colour = FlashWhite;

        if (_health <= 0)
        {
            _health = 0;
            Die();
        }
    }

    public void Alert()
    {
        EnsureInitialized();
        if (_isDead || _isAggro)
            return;

        _isAggro = true;
        DoomRuntimeUtil.PlayNamedSfx(gameObject?.ContextScene, "SfxEnemyAlert");
    }

    private void Die()
    {
        _isDead = true;
        _health = 0;

        var scene = gameObject?.ContextScene;
        var player = DoomRuntimeUtil.FindPlayer(scene);
        player?.NotifyEnemyKilled();
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxEnemyDie");
        gameObject?.Destroy();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;
        _maxHealth = Math.Max(1, MaxHealth);
        _health = _maxHealth;
        _isDead = false;
        _isAggro = false;
        _attackTimer = 0f;
        _flashTimer = 0f;

        if (gameObject != null)
        {
            _hitTween = gameObject.GetComponent<CurveTweenComponent>();
            foreach (var child in gameObject.GetAllChildren())
            {
                if (child == null)
                    continue;
                var tween = child.GetComponent<CurveTweenComponent>();
                if (tween == null)
                    continue;
                string childName = child.Name ?? string.Empty;
                if (childName.EndsWith("AttackTween", StringComparison.Ordinal))
                    _attackTween = tween;
                else if (childName.EndsWith("BreathTween", StringComparison.Ordinal))
                    _breathTween = tween;
            }

            _sprite = gameObject.GetComponent<SpriteComponent>();
            if (_sprite != null)
                _baseColour = _sprite.Colour;
            _transform = gameObject.GetComponent<TransformComponent>();
            if (_transform != null)
            {
                _baseScaleX = _transform.ScaleX;
                _baseScaleY = _transform.ScaleY;
            }

            string name = gameObject.Name ?? string.Empty;
            int sum = 0;
            for (int i = 0; i < name.Length; i++)
                sum += name[i];
            _strafeSign = (sum & 1) == 0 ? 1f : -1f;
        }
    }

    private void RestoreSpriteColour()
    {
        if (_sprite != null)
            _sprite.Colour = _baseColour;
    }

    /// <summary>
    /// Billboard tween driven by CurveTweenComponents: the enemy entity owns
    /// the Once hit-wobble tween, and its children own the Once attack pulse
    /// and looping idle breath tweens. The system advances/clocks them before
    /// scripts; this script only reads each sampled Value and applies scale
    /// amplitudes (stretch wide/squash short on hits, puff on attacks, gentle
    /// idle breathing).
    /// </summary>
    private void UpdateScaleAnimation()
    {
        if (_transform == null)
            return;

        float wobble = _hitTween != null ? _hitTween.Value : 0f;
        float attackPulse = _attackTween != null ? _attackTween.Value : 0f;
        float breath = _breathTween != null ? _breathTween.Value * BreathAmplitude : 0f;

        _transform.ScaleX = _baseScaleX * (1f + HitStretchAmplitude * wobble + AttackStretchAmplitude * attackPulse);
        _transform.ScaleY = _baseScaleY * (1f - HitSquashAmplitude * wobble + AttackSquashAmplitude * attackPulse + breath);
    }
}
