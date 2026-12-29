#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Local twin-stick player controller for the ArenaShooter template. Reads the
/// project's GameplayInput.inputactions through the static Input facade
/// (MoveX/MoveY axes, AimX/AimY right-stick axes, absolute mouse aim via the
/// active camera) and drives the player's transform inside the hardcoded arena
/// rect. Aim is resolved once per tick after the camera update: the resolved
/// unit direction is stored in <see cref="AimX"/>/<see cref="AimY"/> (and
/// synced to remote viewers) while <see cref="AimPoint"/> is the matching
/// world-space reticle position consumed by <see cref="ArenaCrosshair"/>.
/// Ticked manually by <see cref="ArenaGameCoordinator"/> (runtime-created
/// entities with plain GameComponents are not ticked by the script system —
/// same reason Survival's EnemyBrain is ticked by WorldGen).
/// <para>
/// <b>Networking phase:</b> <see cref="AimX"/>/<see cref="AimY"/> carry the
/// <c>[Sync]</c>-marked aim (the component needs at least one syncable
/// property to be part of a replicated spawn at all — ReplicationSchema skips
/// components with zero <c>[Sync]</c> members), and the shoot/reload intents
/// travel as <c>[ServerRpc]</c> calls validated against the sender's
/// ownership (<see cref="ArenaNetDirector"/>). The controller itself never
/// spawns projectiles: on a client it only moves/aims (PlayerOwner writes),
/// and on the server the director resolves the intent through
/// <see cref="WeaponSystem.TryFireServer"/> in the authoritative world.
/// </para>
/// </summary>
public class PlayerController : GameComponent
{
    /// <summary>Arena playfield: the scene's 2000x1500 rect centered at the
    /// origin minus a 60-unit wall margin. Spawn points sit inside comfortably.</summary>
    public const float ArenaMinX = -940f;
    public const float ArenaMaxX = 940f;
    public const float ArenaMinY = -690f;
    public const float ArenaMaxY = 690f;

    /// <summary>Movement feel constant (px/s); not a database row.</summary>
    public const float MoveSpeed = 220f;

    /// <summary>Approximate body radius used for contact/explosion overlap.</summary>
    public const float BodyRadius = 14f;

    public int PlayerId { get; set; }

    /// <summary>Synchronized aim (unit length when set by the controller; the
    /// wire carries it so a replica's aim survives a spawn packet). Owner-writable:
    /// the locally-owned client writes its own aim through ClientSync.</summary>
    [Sync(OwnerWritable = true)]
    public float AimX { get; set; } = 1f;

    [Sync(OwnerWritable = true)]
    public float AimY { get; set; } = 0f;

    /// <summary>True on the server for a remote player's slot: the owning
    /// client drives it, so server-side loops skip its input-driven ticks
    /// (the director ticks the weapon cooldowns server-side instead).</summary>
    public bool IsServerGhost { get; set; }

    public HealthComponent? Health { get; set; }
    public WeaponSystem? Weapon { get; set; }

    /// <summary>Current aim direction from the synced aim pair (zero-safe).</summary>
    public Vector2 AimDirection
    {
        get
        {
            var aim = new Vector2(AimX, AimY);
            return aim.LengthSquared() > 0.0001f ? Vector2.Normalize(aim) : new Vector2(1f, 0f);
        }
    }

    /// <summary>Right-stick radial deadzone (matches the AimX/AimY action deadzone).</summary>
    public const float AimStickDeadzone = 0.2f;

    /// <summary>World-space reticle point from the last resolved aim source:
    /// the absolute mouse-to-world cursor or the gamepad stick reticle. The
    /// crosshair renders here so it can never disagree with the aim direction.</summary>
    public Vector2 AimPoint { get; private set; }

    /// <summary>True when the last tick resolved a usable aim point (mouse
    /// available or stick deflected past the deadzone).</summary>
    public bool HasAimPoint { get; private set; }

    /// <summary>True while the resolved aim came from the gamepad right stick.</summary>
    public bool IsGamepadAim { get; private set; }

    /// <summary>Sets the synced aim pair from a normalized direction.</summary>
    private void SetAim(Vector2 aim)
    {
        AimX = aim.X;
        AimY = aim.Y;
    }

    public Vector2 Position
        => gameObject?.GetComponent<TransformComponent>()?.WorldPosition ?? Vector2.Zero;

    /// <summary>
    /// Dead-state probe. Networked player replicas on foreign clients carry no
    /// HealthComponent (the server evented their HP through the hub instead),
    /// so "no health" means "unknown, treat as alive" — the only callers are
    /// local tick loops and the server's own AI, where health always exists.
    /// </summary>
    public bool IsDead => Health != null && Health.IsDead;

    /// <summary>Ticked by ArenaGameCoordinator every play frame (and on
    /// clients by the coordinator's client path for the locally-owned replica).</summary>
    public void Tick(float deltaTime)
    {
        var scene = gameObject?.ContextScene;
        if(!ArenaRuntimeUtil.IsPlaying(scene) || ArenaRuntimeUtil.IsPaused(scene))
        {
            ArenaParticles.UpdateDustTrail(this, false);
            return;
        }
        if(gameObject == null || gameObject._isDestroyed || IsDead)
        {
            ArenaParticles.UpdateDustTrail(this, false);
            ArenaGunVisual.UpdateFor(this);
            return;
        }

        var transform = gameObject.GetComponent<TransformComponent>();
        if(transform == null)
            return;

        // --- Movement (MoveX/MoveY, WASD + arrows + left stick) ---
        var move = new Vector2(Input.GetAxis("MoveX"), Input.GetAxis("MoveY"));
        if(move.LengthSquared() > 1f)
            move = Vector2.Normalize(move);
        var position = transform.WorldPosition + move * MoveSpeed * deltaTime;
        position.X = Math.Clamp(position.X, ArenaMinX + BodyRadius, ArenaMaxX - BodyRadius);
        position.Y = Math.Clamp(position.Y, ArenaMinY + BodyRadius, ArenaMaxY - BodyRadius);
        transform.WorldPosition = position;

        // Dust trail hook: persistent world-space looper that only emits while
        // the player is actually moving (ArenaParticles owns the entity).
        ArenaParticles.UpdateDustTrail(this, move.LengthSquared() > 0.01f);

        UpdateAim(position, scene);

        // Held weapon sprite follows the player + aim (see ArenaGunVisual).
        ArenaGunVisual.UpdateFor(this);
    }

    private void UpdateAim(Vector2 position, GameScene? scene)
    {
        // Gamepad: right stick only (AimX/AimY are right-stick actions; the
        // mouse no longer contributes deltas here). Raw stick values get a
        // radial deadzone so direction is preserved across the threshold.
        var stick = ReadAimStick();
        if(stick.LengthSquared() > 0f)
        {
            var direction = Vector2.Normalize(stick);
            IsGamepadAim = true;
            AimPoint = position + direction * ArenaVisuals.CrosshairGamepadDistance;
            HasAimPoint = true;
            SetAim(direction);
            return;
        }

        // Desktop primary: aim at the absolute mouse cursor projected through
        // the active camera (CameraSystem has already run this frame).
        var mouseWorld = ArenaRuntimeUtil.MouseWorldPosition(scene);
        if(mouseWorld.HasValue)
        {
            var delta = mouseWorld.Value - position;
            IsGamepadAim = false;
            AimPoint = mouseWorld.Value;
            HasAimPoint = true;
            if(delta.LengthSquared() > 1f)
                SetAim(Vector2.Normalize(delta));
            return;
        }

        HasAimPoint = false;
    }

    private static Vector2 ReadAimStick()
    {
        var raw = new Vector2(Input.GetAxisRaw("AimX"), Input.GetAxisRaw("AimY"));
        var magnitude = raw.Length();
        if(magnitude <= AimStickDeadzone)
            return Vector2.Zero;
        var rescaled = MathF.Min(1f, (magnitude - AimStickDeadzone) / (1f - AimStickDeadzone));
        return raw * (rescaled / magnitude);
    }

    // ====================================================
    // [ServerRpc] intents (client → server; validated by ArenaNetDirector)
    // ====================================================

    /// <summary>Client shoot intent: the server runs the authoritative fire
    /// check (cooldown/magazine/reload/ammo) and spawns the projectiles.</summary>
    [ServerRpc]
    public void RequestShootRpc(float aimX, float aimY)
        => ArenaNetDirector.Active?.ServerFire(this, new Vector2(aimX, aimY));

    /// <summary>Client reload intent: the server starts its authoritative reload timer.</summary>
    [ServerRpc]
    public void RequestReloadRpc()
        => ArenaNetDirector.Active?.ServerReload(this);

    /// <summary>Client inventory-slot switch intent: the server validates the
    /// slot is owned and switches the active weapon (cancelling reload).</summary>
    [ServerRpc]
    public void RequestSwitchRpc(int slotIndex)
        => ArenaNetDirector.Active?.ServerSwitch(this, slotIndex);

    /// <summary>Client scene-ready handshake + lobby name upload: the server
    /// stores the name for this slot and re-pushes full HUD state once the
    /// client's Arena scene/coordinator is live.</summary>
    [ServerRpc]
    public void NotifyArenaReadyRpc(string playerName)
        => ArenaNetDirector.Active?.ServerClientArenaReady(this, playerName);
}
