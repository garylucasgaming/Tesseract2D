#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>
/// First-person player controller for the Doomlike template: turns the
/// raycast view yaw (resolved scene-wide from the integrated camera child —
/// plan doc 35 D1), slides through the tile map with circle checks,
/// fires hitscan shots with ammo/cooldown, activates the exit switch, drives
/// the HUD status/message/end-screen state, carries the spatial audio
/// listener, applies the Doomlike settings (sensitivity multiplier, FOV,
/// pathfinding budget) and yields to the pause controller.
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

    // Health flows through the engine <see cref="HealthComponent"/> (plan doc
    // 35 §4.3): the shared component owns current/max, damage/heal clamping
    // and the one-shot death notification; the HUD presentation below is the
    // only template-local part. Getter-only current state keeps the int HUD
    // contract the template shipped with.
    public int Health => _healthComponent != null ? (int)_healthComponent.CurrentHealth : Math.Max(1, StartHealth);
    public int MaxHealth => _healthComponent != null ? (int)_healthComponent.MaxHealth : Math.Max(1, StartHealth);
    public int Ammo => _initialized ? _ammo : StartAmmo;
    public int Kills => _kills;
    public int TotalEnemies => _totalEnemies;
    public bool IsDead => _isDead;
    public bool HasWon => _hasWon;
    public float Yaw => _yaw;
    public string PromptText => _promptText;

    private float FrameDt => DeltaTime;
    private const float HitHalfWidth = 18f;
    private const float AlertCloseRadius = 300f;
    private const float AlertSightRadius = 700f;

    private TransformComponent? _transform;
    private IRaycastView? _raycastView;
    private DoomHud? _hud;

    private bool _initialized;
    private bool _paused;
    private bool _spawnCaptured;
    private Vector2 _spawnPosition;
    private HealthComponent? _healthComponent;
    private int _ammo;
    private int _kills;
    private int _totalEnemies;
    private bool _isDead;
    private bool _hasWon;
    private float _yaw;
    private GameObject? _flashlight;
    private SpotLight2D? _flashlightLight;
    private TransformComponent? _flashlightTransform;
    private bool _flashlightResolved;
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

        // Plan doc 35 §6.3: adopt the engine facilities — the spatial audio
        // listener rides the player transform and the per-frame pathfinding
        // request budget comes from DoomSettings. Pause/menu + settings live
        // in this script (ScriptComponentSystem caches one script per entity,
        // so a second script component on the player would never tick).
        if (gameObject != null && gameObject.GetComponent<AudioListenerComponent>() == null)
            gameObject.AddComponent<AudioListenerComponent>();
        DoomRuntimeUtil.ApplyPathfindingBudget(scene);
        DoomRuntimeUtil.ApplyAudioBusSettings(scene);
        DoomRuntimeUtil.SetPaused(scene, false);

        _totalEnemies = DoomRuntimeUtil.CountRemainingEnemies(scene);

        if (_raycastView != null)
        {
            _yaw = WrapAngle(_raycastView.ViewYawRadians);
            _raycastView.ViewYawRadians = _yaw;
        }
        SyncFlashlightCone();

        CaptureSpawnIfNeeded();
        SyncRaycastCameraElevation();
        UpdateHud();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
        {
            // Play ended: never leave the pause context pushed across a
            // scene change or editor stop.
            if (DoomRuntimeUtil.IsPaused(scene))
                Unpause(scene);
            return;
        }

        EnsureReferences();
        EnsureInitialized();
        ApplyLiveSettings();

        // Pause/menu ownership (plan doc 35 §6.3): the Menu action or window
        // focus loss pauses gameplay through the scene runtime flag; while
        // paused this script doubles as the settings readout.
        UpdatePauseState(scene);

        if (DoomRuntimeUtil.IsPaused(scene))
            return;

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
        float mouseTurn = Input.MouseDelta.X * MouseSensitivity * DoomSettings.MouseSensitivityMultiplier;

        _yaw = WrapAngle(_yaw + turn * TurnSpeed * FrameDt + mouseTurn);
        if (_raycastView != null)
            _raycastView.ViewYawRadians = _yaw;
        SyncFlashlightCone();

        if (_transform != null)
        {
            float cos = MathF.Cos(_yaw);
            float sin = MathF.Sin(_yaw);
            Vector2 dir = new Vector2(cos, sin) * forward + new Vector2(-sin, cos) * strafe;
            if (dir.LengthSquared() > 0.000001f)
                dir.Normalize();
            else
                dir = Vector2.Zero;

            Vector2 delta = dir * (MoveSpeed * FrameDt);

            // Doc 36 R4: the engine collider path owns the span-gated rule and
            // step-up Z tween (MaxStepUp is configured on the raycast view);
            // flat 2D scenes keep the legacy circle check.
            if (TileMapColliderSystem.IsRaycastScene(scene) && scene != null)
            {
                float maxStepUp = _raycastView?.MaxStepUp ?? 8f;
                TileMapColliderSystem.TryMoveRaycastCircle(
                    scene, _transform, delta, CollisionRadius, maxStepUp, FrameDt);
            }
            else if (delta.LengthSquared() > 0.000001f)
            {
                Vector2 pos = _transform.WorldPosition;
                DoomRuntimeUtil.TryMoveCircle(scene, ref pos, delta, CollisionRadius);
                _transform.WorldPosition = pos;
            }

            SyncRaycastCameraElevation();
        }

        if (Input.WasPressed("Fire") && _fireCooldown <= 0f)
            TryFire(scene);

        UpdateInteract(scene);
        UpdateHud();
    }

    public override void OnDisable()
    {
        if (DoomRuntimeUtil.IsPaused(gameObject?.ContextScene))
            Unpause(gameObject?.ContextScene);
    }

    // ------------------------------------------------------------------
    // Pause / menu + minimal settings (plan doc 35 §6.3)
    // ------------------------------------------------------------------

    /// <summary>True while the pause overlay owns gameplay (Menu action or focus loss).</summary>
    public bool IsPaused => _paused;

    private void UpdatePauseState(GameScene? scene)
    {
        bool canPause = !_isDead && !_hasWon;

        if (!DoomRuntimeUtil.IsPaused(scene))
        {
            if (canPause && (Input.WasPressed("Menu") || !Input.HasFocus))
                Pause(scene);
            return;
        }

        if (!canPause)
        {
            // Player died/won while paused: the end screen owns the HUD.
            Unpause(scene);
            return;
        }

        // Menu resumes unless the shell is mid-rebind-capture (Esc cancels
        // the capture instead of resuming — DoomHud.TickShell owns that edge).
        if (Input.WasPressed("Menu") && _hud?.PendingRebindAction == null)
        {
            Unpause(scene);
            return;
        }

        ApplySettingsHotkeys();
        DoomRuntimeUtil.ApplyAudioBusSettings(scene);
        _hud?.SetPrompt(string.Empty);
        _hud?.SetShellHotkeys(BuildPausePrompt());
        _hud?.RefreshShellLabels();
        _hud?.TickShell(scene!);
    }

    private void Pause(GameScene? scene)
    {
        _paused = true;
        DoomRuntimeUtil.SetPaused(scene, true);
        DoomRuntimeUtil.ApplyAudioBusSettings(scene);

        // Engine input context (plan doc 35 §7): only the menu action stays
        // enabled, so no gameplay press edge can fire while the overlay is up.
        Input.PushContext("DoomPause", "Menu");

        _hud?.SetPrompt(string.Empty);
        _hud?.PauseShell(scene);
    }

    private void Unpause(GameScene? scene)
    {
        _paused = false;
        DoomRuntimeUtil.SetPaused(scene, false);
        Input.PopContext(); // Unbalanced pops are safe no-ops in the engine.
        _hud?.ResumeShell(scene);
        _hud?.SetPrompt(string.Empty);
    }

    /// <summary>Shell hook: the RESUME/QUIT buttons route through the player's own unpause.</summary>
    public void ResumeFromShell()
    {
        var scene = gameObject?.ContextScene;
        if (DoomRuntimeUtil.IsPaused(scene))
            Unpause(scene);
    }

    private void ApplySettingsHotkeys()
    {
        // FOV: 1 = narrower, 2 = wider (5° steps).
        if (Input.WasPressed(Keys.D1))
            DoomSettings.AdjustFovDegrees(-5f);
        if (Input.WasPressed(Keys.D2))
            DoomSettings.AdjustFovDegrees(5f);

        // Mouse sensitivity: 3 = lower, 4 = higher (10% steps).
        if (Input.WasPressed(Keys.D3))
            DoomSettings.AdjustMouseSensitivityMultiplier(-0.1f);
        if (Input.WasPressed(Keys.D4))
            DoomSettings.AdjustMouseSensitivityMultiplier(0.1f);

        // SFX / Music bus volumes: 5/6 and 7/8 (10% steps).
        if (Input.WasPressed(Keys.D5))
            DoomSettings.AdjustSfxVolume(-0.1f);
        if (Input.WasPressed(Keys.D6))
            DoomSettings.AdjustSfxVolume(0.1f);
        if (Input.WasPressed(Keys.D7))
            DoomSettings.AdjustMusicVolume(-0.1f);
        if (Input.WasPressed(Keys.D8))
            DoomSettings.AdjustMusicVolume(0.1f);
    }

    private string BuildPausePrompt()
    {
        string resume = DoomRuntimeUtil.PromptPrefix("Menu", "ESC");
        return
            $"PAUSED  {resume} RESUME\n" +
            $"FOV {MathF.Round(DoomSettings.FovDegrees)}  1/2   " +
            $"SENS {MathF.Round(DoomSettings.MouseSensitivityMultiplier * 100f)}%  3/4\n" +
            $"SFX {MathF.Round(DoomSettings.SfxVolume * 100f)}%  5/6   " +
            $"MUSIC {MathF.Round(DoomSettings.MusicVolume * 100f)}%  7/8";
    }

    /// <summary>
    /// Pushes DoomSettings into the player's own components (FOV). Sensitivity
    /// and bus volumes are consumed live by the turn math and AudioSystem; the
    /// FOV needs this explicit write.
    /// </summary>
    private void ApplyLiveSettings()
    {
        var view = _raycastView ?? gameObject?.GetComponent<RaycastViewComponent>();
        if (view != null && MathF.Abs(view.FovDegrees - DoomSettings.FovDegrees) > 0.01f)
            view.FovDegrees = DoomSettings.FovDegrees;
    }

    public void TakeDamage(int amount)
    {
        EnsureReferences();
        EnsureInitialized();

        // Template-local gating (win/death end the run before the shared
        // component would change anything); the component itself owns clamp
        // and the one-shot death notification.
        if (_isDead || _hasWon)
            return;

        _healthComponent?.Damage(Math.Max(0, amount));
    }

    /// <summary>
    /// Presentation of the shared <see cref="HealthComponent.Damaged"/> event:
    /// hurt sting + status message for every applied blow (zero/overkill
    /// amounts are clamped by the component, so this fires only on real hits).
    /// </summary>
    private void OnHealthDamaged(float applied)
    {
        var scene = gameObject?.ContextScene;
        var hurtTransform = gameObject?.GetComponent<TransformComponent>();
        if (hurtTransform != null)
            DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxPlayerHurt", hurtTransform.WorldPosition);
        else
            DoomRuntimeUtil.PlayNamedSfx(scene, "SfxPlayerHurt");

        ShowMessage("YOU TOOK DAMAGE");
        UpdateHud();
    }

    /// <summary>Presentation of the shared one-shot death notification: defeat sting + end screen.</summary>
    private void OnHealthDied()
    {
        _isDead = true;
        _endedElapsed = 0f;
        _promptText = string.Empty;

        var scene = gameObject?.ContextScene;
        DoomRuntimeUtil.PlayNamedSfx(scene, "SfxLose");
        EnsureHud();
        _hud?.SetPrompt(string.Empty);
        _hud?.ShowEndScreen(false);
        UpdateHud();
    }

    public void AddHealth(int amount)
    {
        EnsureReferences();
        EnsureInitialized();

        if (amount <= 0)
            return;

        _healthComponent?.Heal(amount);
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
        _raycastView ??= ResolveRaycastView();
        EnsureFlashlight();
        EnsureHud();
    }

    /// <summary>
    /// Plan doc 35 D1: the raycast view lives on the camera entity — the
    /// player's <c>PlayerCamera</c> child carrying the integrated
    /// <see cref="RaycastCameraComponent"/> (<c>EnableLighting = true</c>) — so
    /// it is resolved scene-wide, following the template's
    /// <c>DoomRuntimeUtil.FindComponent</c> pattern. The legacy on-entity
    /// <see cref="RaycastViewComponent"/> stays as the fallback;
    /// <c>ViewYawRadians</c> writes are syntax-identical through
    /// <see cref="IRaycastView"/>.
    /// </summary>
    private IRaycastView? ResolveRaycastView()
    {
        var camera = DoomRuntimeUtil.FindComponent<RaycastCameraComponent>(gameObject?.ContextScene);
        if (camera != null)
            return camera;
        return gameObject?.GetComponent<RaycastViewComponent>();
    }

    /// <summary>
    /// Plan doc 35 D5: the handheld flashlight is a <c>Flashlight</c> entity
    /// childed to <c>PlayerCamera</c> carrying a <see cref="SpotLight2D"/>; the
    /// cone direction conventions align exactly with the view yaw
    /// (<c>ConeFactor</c> uses <c>(cos rot, sin rot)</c>, the camera plane uses
    /// <c>(cos yaw, sin yaw)</c>), so the transform rotation is the wrapped
    /// yaw with no offset or sign flip. Resolved once through the template's
    /// <see cref="DoomRuntimeUtil.FindEntity"/> pattern; scenes without a
    /// flashlight skip the sync silently.
    /// </summary>
    private void EnsureFlashlight()
    {
        if (_flashlightResolved)
            return;
        _flashlightResolved = true;

        var entity = DoomRuntimeUtil.FindEntity(gameObject?.ContextScene, "Flashlight");
        if (entity == null)
            return;
        _flashlight = entity;
        _flashlightLight = entity.GetComponent<SpotLight2D>();
        _flashlightTransform = entity.GetComponent<TransformComponent>();
    }

    private void SyncFlashlightCone()
    {
        if (_flashlightLight == null || _flashlightTransform == null)
            return;
        _flashlightTransform.Rotation = _yaw;
    }

    /// <summary>
    /// Doc 36 R4: the raycast eye adds the camera entity's TransformComponent.Z
    /// to EyeHeight; mirror the player's step-up Z onto the camera child so
    /// stepping onto raised sectors raises the view.
    /// </summary>
    private void SyncRaycastCameraElevation()
    {
        if (_transform == null || _raycastView is not Engine.Core.ECS.GameComponent viewComponent)
            return;
        var cameraTransform = viewComponent.gameObject?.GetComponent<TransformComponent>();
        if (cameraTransform == null || ReferenceEquals(cameraTransform, _transform))
            return;
        if (MathF.Abs(cameraTransform.Z - _transform.Z) > 0.0001f)
            cameraTransform.Z = _transform.Z;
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
        _ammo = Math.Max(0, StartAmmo);
        _kills = 0;
        _isDead = false;
        _hasWon = false;
        _promptText = string.Empty;
        _fireCooldown = 0f;
        _endedElapsed = 0f;
        _totalEnemies = DoomRuntimeUtil.CountRemainingEnemies(gameObject?.ContextScene);

        // Engine health adoption (plan doc 35 §4.3): the shared component is
        // added once (script-driven, like the sibling Pathfinder adoption) and
        // owns the numeric contract; death is presented by the Died handler.
        // AddComponent enables the component, so its OnEnabled grants full
        // health — the non-generic overload is used so MaxHealth is authored
        // before that first enable.
        if (gameObject != null && _healthComponent == null)
        {
            _healthComponent = new HealthComponent { MaxHealth = Math.Max(1, StartHealth) };
            gameObject.AddComponent(_healthComponent);
            _healthComponent.Damaged += OnHealthDamaged;
            _healthComponent.Died += OnHealthDied;
        }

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
        var playerTransform = gameObject?.GetComponent<TransformComponent>();
        if (_ammo <= 0)
        {
            ShowMessage("OUT OF AMMO");
            if (playerTransform != null)
                DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxDenied", playerTransform.WorldPosition);
            else
                DoomRuntimeUtil.PlayNamedSfx(scene, "SfxDenied");
            return;
        }

        _ammo--;
        _fireCooldown = Math.Max(0f, FireCooldown);

        Vector2 origin = playerTransform?.WorldPosition ?? Vector2.Zero;
        Vector2 dir = new Vector2(MathF.Cos(_yaw), MathF.Sin(_yaw));
        DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxShot", origin);
        AlertNearby(scene, origin);

        if (scene?.Entities == null)
            return;

        float limit = Math.Min(Math.Max(0f, WeaponRange), DoomRuntimeUtil.RayWallDistance(scene, origin, dir, WeaponRange));
        DoomEnemy? bestEnemy = null;
        float bestProjection = float.MaxValue;

        // Cached hot enemy lookup (plan doc 35 §6.3): one shared per-scene
        // list instead of a full scene scan per shot.
        var enemies = DoomRuntimeUtil.GetEnemies(scene);
        for (int i = 0; i < enemies.Count; i++)
        {
            var enemy = enemies[i].Enemy;
            if (enemy == null || enemy.IsDead)
                continue;

            var enemyTransform = enemies[i].Transform ?? enemy.gameObject?.GetComponent<TransformComponent>();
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
        DoomRuntimeUtil.PlaySpatialSfx(scene, "SfxHit", origin + dir * bestProjection);
    }

    private void AlertNearby(GameScene? scene, Vector2 origin)
    {
        if (scene?.Entities == null)
            return;

        float closeSq = AlertCloseRadius * AlertCloseRadius;
        float sightSq = AlertSightRadius * AlertSightRadius;

        var enemies = DoomRuntimeUtil.GetEnemies(scene);
        for (int i = 0; i < enemies.Count; i++)
        {
            var enemy = enemies[i].Enemy;
            if (enemy == null || enemy.IsDead)
                continue;

            var enemyTransform = enemies[i].Transform ?? enemy.gameObject?.GetComponent<TransformComponent>();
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

        // Trigger volume adoption (plan doc 35 §4.4): each DoomExit reports
        // player presence through its own engine TriggerVolumeComponent
        // (filtered enter/exit events); this loop only picks the nearest
        // in-range exit for the prompt and handles the Interact press.
        DoomExit? nearestExit = null;
        float bestDistSq = float.MaxValue;

        // Cached hot exit lookup (plan doc 35 §6.3).
        var exits = DoomRuntimeUtil.GetExits(scene);
        for (int i = 0; i < exits.Count; i++)
        {
            var exitEntity = exits[i].Entity;
            var exit = exits[i].Exit;
            if (exit == null || !exit.IsPlayerInRange)
                continue;

            var exitTransform = exitEntity.GetComponent<TransformComponent>();
            if (exitTransform == null)
                continue;

            float distSq = Vector2.DistanceSquared(_transform.WorldPosition, exitTransform.WorldPosition);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                nearestExit = exit;
            }
        }

        if (nearestExit == null)
            return;

        // Prompt text derives from the ACTIVE action-map bindings (plan doc
        // 35 §6.3): rebinding "Interact" re-labels the prompt automatically.
        _promptText = DoomRuntimeUtil.PromptPrefix("Interact", "E") + " Activate Exit Switch";
        if (Input.WasPressed("Interact"))
            nearestExit.TryActivate(this);
    }

    private void UpdateHud()
    {
        EnsureHud();
        if (_hud == null)
            return;

        _hud.SetStatus(Health, MaxHealth, _ammo, _kills, _totalEnemies);
        _hud.SetPrompt(_promptText);
    }

    private static float WrapAngle(float radians)
    {
        if (float.IsNaN(radians) || float.IsInfinity(radians))
            return 0f;

        return MathF.Atan2(MathF.Sin(radians), MathF.Cos(radians));
    }
}
