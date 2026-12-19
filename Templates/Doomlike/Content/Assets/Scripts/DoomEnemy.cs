#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Three-kind Doomlike enemy driven by serialized tuning fields and the
/// Kind string ("Chaser", "Ranged", "Tank"): line-of-sight pursuit with the
/// engine <see cref="PathfinderComponent"/>/<c>KinematicPathfindingSystem</c>
/// stack for no-LOS navigation (per-enemy per-frame BFS was removed; path
/// requests go through the engine's FIFO per-frame budget and overflow is
/// deferred), ranged spacing/strafing fireballs, melee attacks, aggro, hit
/// flash, spatial one-shot sfx and death notification to the player.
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

    /// <summary>Seconds between pathfinder re-requests toward a moving target.</summary>
    public float PathRepathInterval = 0.45f;

    /// <summary>Arrival distance (px) handed to the pathfinder component.</summary>
    public float PathStoppingDistance = 10f;

    /// <summary>Scale amplitudes applied to the CurveTweenComponent values.</summary>
    public float BreathAmplitude = 0.025f;
    public float HitStretchAmplitude = 0.35f;
    public float HitSquashAmplitude = 0.24f;
    public float AttackStretchAmplitude = 0.12f;
    public float AttackSquashAmplitude = 0.10f;

    public string EnemyKind => Kind;
    // Health flows through the engine <see cref="HealthComponent"/> (plan doc
    // 35 §4.3): the shared component owns current/max, damage clamping and
    // the one-shot death notification (hooked to Die); these properties keep
    // the int contract the template's HUD/tests read.
    public int CurrentHealth => _healthComponent != null ? (int)_healthComponent.CurrentHealth : Math.Max(1, MaxHealth);
    public int MaxHealthValue => _healthComponent != null ? (int)_healthComponent.MaxHealth : Math.Max(1, MaxHealth);
    public bool IsDead => _isDead;
    public bool IsAggro => _isAggro;
    public bool TweensReady =>
        _hitTween is { HasCurve: true } &&
        _attackTween is { HasCurve: true } &&
        _breathTween is { HasCurve: true };
    public bool CurvesLoaded => TweensReady;

    private float FrameDt => DeltaTime;
    private const float CollisionRadius = 14f;
    private const float FlashDuration = 0.08f;
    private const float CloseAggroRange = 130f;
    private const float RangedBand = 56f;
    private static readonly Vector3 FlashWhite = new Vector3(255f, 255f, 255f);

    private bool _initialized;
    private HealthComponent? _healthComponent;
    private bool _isDead;
    private bool _isAggro;
    private float _attackTimer;
    private float _repathTimer;
    private float _flashTimer;
    private float _strafeSign = 1f;
    private SpriteComponent? _sprite;
    private TransformComponent? _transform;
    private PathfinderComponent? _pathfinder;
    private CurveTweenComponent? _hitTween;
    private CurveTweenComponent? _attackTween;
    private CurveTweenComponent? _breathTween;
    private Vector3 _baseColour;
    private float _baseScaleX = 1f;
    private float _baseScaleY = 1f;

    /// <summary>Cached transform for the template's per-scene lookup cache (no per-access GetComponent walks).</summary>
    public TransformComponent? EnemyTransform => _transform;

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

        if (DoomRuntimeUtil.IsPaused(scene))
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

        // With line of sight the enemy steers directly; drop any path the
        // engine pathfinder is still following so the two movers never fight
        // over the transform on the same frame.
        if (hasLos && _pathfinder is { State: not PathState.Idle })
            _pathfinder.ClearTarget();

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
                MoveTowardPoint(scene, ref pos, playerPos, MoveSpeed, FrameDt);
        }
        else if (TryPathToward(scene, playerPos))
        {
            // Engine pathfinder steers this frame (or the request is queued
            // behind the per-frame budget); leave the transform untouched.
        }
        else
        {
            MoveTowardPoint(scene, ref pos, playerPos, MoveSpeed, FrameDt);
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
            DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxFireball", spawnPos);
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
                MoveTowardPoint(scene, ref pos, playerPos, MoveSpeed, FrameDt);
            else if (TryPathToward(scene, playerPos))
            {
                // Engine pathfinder steers this frame; leave the transform.
            }
            else
                MoveTowardPoint(scene, ref pos, playerPos, MoveSpeed, FrameDt);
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

    private static void MoveTowardPoint(GameScene? scene, ref Vector2 pos, Vector2 target, float speed, float dt)
    {
        Vector2 toTarget = target - pos;
        float length = toTarget.Length();
        if (length <= 0.0001f || speed <= 0f)
            return;

        Vector2 delta = (toTarget / length) * (speed * dt);
        DoomRuntimeUtil.TryMoveCircle(scene, ref pos, delta, CollisionRadius);
    }

    /// <summary>
    /// Engine pathfinding adoption (plan doc 35 §6.3): requests a path to
    /// <paramref name="target"/> through the sibling
    /// <see cref="PathfinderComponent"/> and lets
    /// <c>KinematicPathfindingSystem</c> steer the enemy along it. Requests
    /// are throttled to <see cref="PathRepathInterval"/> per enemy and the
    /// engine's FIFO <c>MaxPathRequestsPerFrame</c> budget defers overflow to
    /// later frames. Returns true when the pathfinder owns movement this
    /// frame (pending or following) and the caller must not also move the
    /// transform; false falls back to direct wall-sliding movement.
    /// </summary>
    private bool TryPathToward(GameScene? scene, Vector2 target)
    {
        var pathfinder = _pathfinder;
        if (pathfinder == null)
            return false;

        if (DoomRuntimeUtil.ResolveMap(scene) == null)
        {
            // No map/grid: the engine request would fail; move directly.
            if (pathfinder.State != PathState.Idle)
                pathfinder.ClearTarget();
            return false;
        }

        if (_repathTimer > 0f)
            _repathTimer = Math.Max(0f, _repathTimer - FrameDt);

        switch (pathfinder.State)
        {
            case PathState.Pending:
            case PathState.Following:
                return true;

            case PathState.Idle:
            case PathState.Completed:
            case PathState.Failed:
                if (_repathTimer > 0f)
                    return false; // Between re-requests: direct movement keeps motion fluid.

                pathfinder.RequestPath(target);
                _repathTimer = Math.Max(0.05f, PathRepathInterval);
                return true;

            default:
                return false;
        }
    }

    public void TakeDamage(int amount)
    {
        EnsureInitialized();
        if (_isDead)
            return;

        // Template-local presentation (aggro on hit + hit flash); the shared
        // HealthComponent owns the numeric damage/clamp contract and fires
        // Died exactly once on the lethal blow → Die().
        if (!_isAggro)
            Alert();

        _flashTimer = FlashDuration;
        _hitTween?.Play();
        if (_sprite != null)
            _sprite.Colour = FlashWhite;

        _healthComponent?.Damage(Math.Max(1, amount));
    }

    public void Alert()
    {
        EnsureInitialized();
        if (_isDead || _isAggro)
            return;

        _isAggro = true;
        var alertTransform = gameObject?.GetComponent<TransformComponent>();
        if (alertTransform != null)
            DoomRuntimeUtil.PlaySpatialSfx(gameObject?.ContextScene, "SfxEnemyAlert", alertTransform.WorldPosition);
        else
            DoomRuntimeUtil.PlayNamedSfx(gameObject?.ContextScene, "SfxEnemyAlert");
    }

    /// <summary>
    /// One-shot death notification from the shared <see cref="HealthComponent"/>:
    /// template-local teardown (kill count, sting, destroy) rides the event, so
    /// it can never fire twice for the same enemy.
    /// </summary>
    private void Die()
    {
        if (_isDead)
            return;

        _isDead = true;

        var scene = gameObject?.ContextScene;
        var deathTransform = gameObject?.GetComponent<TransformComponent>();
        var player = DoomRuntimeUtil.FindPlayer(scene);
        player?.NotifyEnemyKilled();
        if (deathTransform != null)
            DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxEnemyDie", deathTransform.WorldPosition);
        else
            DoomRuntimeUtil.PlayNamedSfx(scene, "SfxEnemyDie");
        gameObject?.Destroy();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;
        _isDead = false;
        _isAggro = false;
        _attackTimer = 0f;
        _repathTimer = 0f;
        _flashTimer = 0f;

        if (gameObject != null)
        {
            // Engine health adoption (plan doc 35 §4.3): the shared component
            // is added once (non-generic overload so the kind's MaxHealth is
            // authored before the first enable grants full health) and owns
            // damage/clamp/death; Die is hooked to the one-shot Died event.
            if (_healthComponent == null)
            {
                _healthComponent = new HealthComponent { MaxHealth = Math.Max(1, MaxHealth) };
                gameObject.AddComponent(_healthComponent);
                _healthComponent.Died += Die;
            }

            // Engine pathfinding adoption: a sibling PathfinderComponent is
            // configured once and the kinematic pathfinding system steers the
            // enemy along A* waypoints whenever the enemy defers to it (no
            // line of sight). Requests flow through the engine's per-frame
            // FIFO budget (DoomRuntimeUtil.ApplyPathfindingBudget), so a
            // whole aggro wave cannot spike one frame.
            _pathfinder ??= gameObject.GetComponent<PathfinderComponent>() ?? gameObject.AddComponent<PathfinderComponent>();
            if (_pathfinder != null)
            {
                _pathfinder.MoveSpeed = Math.Max(0f, MoveSpeed);
                _pathfinder.MovementMode = PathMovementMode.Auto;
                _pathfinder.AllowDiagonals = true;
                // Billboard enemies hug cell centers (64px tiles, 14px radius):
                // raw cell-center waypoints stay clear of walls, so keep the
                // LOS string-pull smoothing off.
                _pathfinder.PathSmoothing = false;
                _pathfinder.StoppingDistance = Math.Max(1f, PathStoppingDistance);
                _pathfinder.NavMapName = string.Empty;
            }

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
