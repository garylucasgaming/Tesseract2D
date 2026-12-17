#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// First-person player controller for the Doomlike template: turns the
/// RaycastViewComponent yaw, slides through the tile map with circle checks,
/// fires hitscan shots with ammo/cooldown, activates the exit switch, and
/// drives the HUD status/message/end-screen state.
/// </summary>
public class DoomPlayer : ScriptComponent
{
    public float MoveSpeed = 210f;
    public float TurnSpeed = 2.4f;
    public float MouseSensitivity = 0.0026f;
    public float CollisionRadius = 16f;
    public int StartHealth = 100;
    public int StartAmmo = 24;
    public int MaxAmmo = 72;
    public int WeaponDamage = 24;
    public float WeaponRange = 900f;
    public float FireCooldown = 0.28f;
    public float RestartDelay = 0.4f;

    public int Health => _initialized ? _health : StartHealth;
    public int MaxHealth => _initialized ? _maxHealth : Math.Max(1, StartHealth);
    public int Ammo => _initialized ? _ammo : StartAmmo;
    public int Kills => _kills;
    public int TotalEnemies => _totalEnemies;
    public bool IsDead => _isDead;
    public bool HasWon => _hasWon;
    public float Yaw => _yaw;
    public string PromptText => _promptText;

    private const float FrameDt = 1f / 60f;
    private const float HitHalfWidth = 18f;
    private const float InteractRange = 64f;
    private const float AlertCloseRadius = 300f;
    private const float AlertSightRadius = 700f;

    private TransformComponent? _transform;
    private RaycastViewComponent? _raycastView;
    private DoomHud? _hud;

    private bool _initialized;
    private bool _spawnCaptured;
    private Vector2 _spawnPosition;
    private int _health;
    private int _maxHealth = 100;
    private int _ammo;
    private int _kills;
    private int _totalEnemies;
    private bool _isDead;
    private bool _hasWon;
    private float _yaw;
    private string _promptText = string.Empty;
    private float _fireCooldown;
    private float _endedElapsed;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;

        EnsureReferences();
        EnsureInitialized();

        var scene = gameObject?.ContextScene;
        _totalEnemies = DoomRuntimeUtil.CountRemainingEnemies(scene);

        if (_raycastView != null)
        {
            _yaw = WrapAngle(_raycastView.ViewYawRadians);
            _raycastView.ViewYawRadians = _yaw;
        }

        CaptureSpawnIfNeeded();
        UpdateHud();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        EnsureReferences();
        EnsureInitialized();

        if (_isDead || _hasWon)
        {
            _endedElapsed += FrameDt;
            UpdateHud();

            if (_endedElapsed >= Math.Max(0f, RestartDelay) &&
                (Input.WasPressed("Restart") || Input.WasPressed("Interact")))
            {
                RequestRestart();
            }

            return;
        }

        if (_fireCooldown > 0f)
            _fireCooldown = Math.Max(0f, _fireCooldown - FrameDt);

        float forward = Input.GetAxis("MoveForward");
        float strafe = Input.GetAxis("Strafe");
        float turn = Input.GetAxis("Turn");
        float mouseTurn = Input.MouseDelta.X * MouseSensitivity;

        _yaw = WrapAngle(_yaw + turn * TurnSpeed * FrameDt + mouseTurn);
        if (_raycastView != null)
            _raycastView.ViewYawRadians = _yaw;

        if (_transform != null)
        {
            float cos = MathF.Cos(_yaw);
            float sin = MathF.Sin(_yaw);
            Vector2 dir = new Vector2(cos, sin) * forward + new Vector2(-sin, cos) * strafe;
            if (dir.LengthSquared() > 0.000001f)
            {
                dir.Normalize();
                Vector2 pos = _transform.WorldPosition;
                DoomRuntimeUtil.TryMoveCircle(scene, ref pos, dir * (MoveSpeed * FrameDt), CollisionRadius);
                _transform.WorldPosition = pos;
            }
        }

        if (Input.WasPressed("Fire") && _fireCooldown <= 0f)
            TryFire(scene);

        UpdateInteract(scene);
        UpdateHud();
    }

    public void TakeDamage(int amount)
    {
        EnsureReferences();
        EnsureInitialized();

        if (_isDead || _hasWon)
            return;

        int damage = Math.Max(0, amount);
        _health -= damage;

        var scene = gameObject?.ContextScene;
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxPlayerHurt");

        if (_health <= 0)
        {
            _health = 0;
            _isDead = true;
            _endedElapsed = 0f;
            _promptText = string.Empty;
            DoomRuntimeUtil.PlayNamedSfx(scene, "SfxLose");
            EnsureHud();
            _hud?.SetPrompt(string.Empty);
            _hud?.ShowEndScreen(false);
            UpdateHud();
            return;
        }

        ShowMessage("YOU TOOK DAMAGE");
        UpdateHud();
    }

    public void AddHealth(int amount)
    {
        EnsureReferences();
        EnsureInitialized();

        if (amount <= 0)
            return;

        _health = Math.Min(_maxHealth, Math.Max(0, _health + amount));
        UpdateHud();
    }

    public void AddAmmo(int amount)
    {
        EnsureReferences();
        EnsureInitialized();

        if (amount <= 0)
            return;

        _ammo = Math.Min(Math.Max(0, MaxAmmo), Math.Max(0, _ammo + amount));
        UpdateHud();
    }

    public void NotifyEnemyKilled()
    {
        EnsureReferences();
        EnsureInitialized();
        _kills++;
        UpdateHud();
    }

    public void Win()
    {
        EnsureReferences();
        EnsureInitialized();

        if (_isDead || _hasWon)
            return;

        _hasWon = true;
        _endedElapsed = 0f;
        _promptText = string.Empty;

        var scene = gameObject?.ContextScene;
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxWin");
        EnsureHud();
        _hud?.SetPrompt(string.Empty);
        _hud?.ShowEndScreen(true);
        UpdateHud();
    }

    public void ShowMessage(string text)
    {
        EnsureReferences();
        EnsureHud();
        _hud?.ShowMessage(text);
    }

    public void RequestRestart()
    {
        var scene = gameObject?.ContextScene;
        if (scene == null)
            return;

        string sceneName = scene.SceneName;
        if (string.IsNullOrWhiteSpace(sceneName))
            sceneName = "Level1";

        scene.RequestSceneChange(sceneName);
    }

    private void EnsureReferences()
    {
        if (gameObject == null)
            return;

        _transform ??= gameObject.GetComponent<TransformComponent>();
        _raycastView ??= gameObject.GetComponent<RaycastViewComponent>();
        EnsureHud();
    }

    private void EnsureHud()
    {
        if (_hud != null && _hud.gameObject != null)
            return;

        _hud = DoomRuntimeUtil.FindComponent<DoomHud>(gameObject?.ContextScene);
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;
        _maxHealth = Math.Max(1, StartHealth);
        _health = _maxHealth;
        _ammo = Math.Max(0, StartAmmo);
        _kills = 0;
        _isDead = false;
        _hasWon = false;
        _promptText = string.Empty;
        _fireCooldown = 0f;
        _endedElapsed = 0f;
        _totalEnemies = DoomRuntimeUtil.CountRemainingEnemies(gameObject?.ContextScene);

        if (_raycastView != null)
            _yaw = WrapAngle(_raycastView.ViewYawRadians);

        CaptureSpawnIfNeeded();
    }

    private void CaptureSpawnIfNeeded()
    {
        if (_spawnCaptured || _transform == null)
            return;

        _spawnPosition = _transform.WorldPosition;
        _spawnCaptured = true;
    }

    private void TryFire(GameScene? scene)
    {
        if (_ammo <= 0)
        {
            ShowMessage("OUT OF AMMO");
            DoomRuntimeUtil.PlayNamedSfx(scene, "SfxDenied");
            return;
        }

        _ammo--;
        _fireCooldown = Math.Max(0f, FireCooldown);
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxShot");

        Vector2 origin = _transform?.WorldPosition ?? Vector2.Zero;
        Vector2 dir = new Vector2(MathF.Cos(_yaw), MathF.Sin(_yaw));
        AlertNearby(scene, origin);

        if (scene?.Entities == null)
            return;

        float limit = Math.Min(Math.Max(0f, WeaponRange), DoomRuntimeUtil.RayWallDistance(scene, origin, dir, WeaponRange));
        DoomEnemy? bestEnemy = null;
        float bestProjection = float.MaxValue;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive)
                continue;

            var enemy = entity.GetComponent<DoomEnemy>();
            if (enemy == null || enemy.IsDead)
                continue;

            var enemyTransform = entity.GetComponent<TransformComponent>();
            if (enemyTransform == null)
                continue;

            Vector2 toEnemy = enemyTransform.WorldPosition - origin;
            float projection = Vector2.Dot(toEnemy, dir);
            if (projection <= 0f || projection >= limit)
                continue;

            float perpendicular = MathF.Abs(toEnemy.X * dir.Y - toEnemy.Y * dir.X);
            if (perpendicular > HitHalfWidth)
                continue;

            if (projection < bestProjection)
            {
                bestProjection = projection;
                bestEnemy = enemy;
            }
        }

        float impactDistance = bestEnemy != null ? bestProjection : limit;
        float muzzleOffset = 20f;
        Vector2 muzzle = origin + dir * muzzleOffset;
        float visualRange = Math.Max(4f, impactDistance - muzzleOffset);
        if (DoomRuntimeUtil.IsSolidAt(scene, muzzle))
            muzzle = origin;
        DoomProjectile.SpawnPlayerShot(scene, muzzle, dir, visualRange);

        if (bestEnemy == null)
            return;

        bestEnemy.TakeDamage(WeaponDamage);
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxHit");
    }

    private void AlertNearby(GameScene? scene, Vector2 origin)
    {
        if (scene?.Entities == null)
            return;

        float closeSq = AlertCloseRadius * AlertCloseRadius;
        float sightSq = AlertSightRadius * AlertSightRadius;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive)
                continue;

            var enemy = entity.GetComponent<DoomEnemy>();
            if (enemy == null || enemy.IsDead)
                continue;

            var enemyTransform = entity.GetComponent<TransformComponent>();
            if (enemyTransform == null)
                continue;

            Vector2 enemyPos = enemyTransform.WorldPosition;
            float distSq = Vector2.DistanceSquared(origin, enemyPos);
            if (distSq <= closeSq ||
                (distSq <= sightSq && DoomRuntimeUtil.HasLineOfSight(scene, origin, enemyPos)))
            {
                enemy.Alert();
            }
        }
    }

    private void UpdateInteract(GameScene? scene)
    {
        _promptText = string.Empty;
        if (scene?.Entities == null || _transform == null)
            return;

        Vector2 playerPos = _transform.WorldPosition;
        DoomExit? nearestExit = null;
        float bestDistSq = InteractRange * InteractRange;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive)
                continue;

            var exit = entity.GetComponent<DoomExit>();
            if (exit == null)
                continue;

            var exitTransform = entity.GetComponent<TransformComponent>();
            if (exitTransform == null)
                continue;

            float distSq = Vector2.DistanceSquared(playerPos, exitTransform.WorldPosition);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                nearestExit = exit;
            }
        }

        if (nearestExit == null)
            return;

        _promptText = "[E] Activate Exit Switch";
        if (Input.WasPressed("Interact"))
            nearestExit.TryActivate(this);
    }

    private void UpdateHud()
    {
        EnsureHud();
        if (_hud == null)
            return;

        _hud.SetStatus(_health, _maxHealth, _ammo, _kills, _totalEnemies);
        _hud.SetPrompt(_promptText);
    }

    private static float WrapAngle(float radians)
    {
        if (float.IsNaN(radians) || float.IsInfinity(radians))
            return 0f;

        return MathF.Atan2(MathF.Sin(radians), MathF.Cos(radians));
    }
}
