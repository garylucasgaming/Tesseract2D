#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Vector2 = Microsoft.Xna.Framework.Vector2;

/// <summary>
/// Platformer character driver for a physics-body player entity.
/// Reads the "Move" axis and "Jump" action, drives CharacterControllerComponent
/// velocities, and derives grounding from live physics contacts (tilemap and
/// one-way platform fixtures alike). Triggered by LevelFlow via MovementEnabled.
/// </summary>
public class PlatformerPlayer : ScriptComponent
{
    // Serialized tuning (public fields -> YAML keys match names).
    public float MoveSpeed = 112f;
    public float JumpSpeed = 255f;
    public float JumpCutMultiplier = 0.5f;
    public float CoyoteTime = 0.1f;
    public float JumpBuffer = 0.1f;
    public GameObject? JumpSfx;

    /// <summary>LevelFlow flips this; when false horizontal input/jump are ignored and X velocity is zeroed.</summary>
    public bool MovementEnabled { get; set; } = true;

    /// <summary>True while a supporting (non-sensor, upward-facing) contact touches the player collider.</summary>
    public bool IsGrounded => _isGrounded;

    /// <summary>Last non-zero horizontal input direction: 1 = right, -1 = left.</summary>
    public float Facing => _facing;

    /// <summary>Brief post-teleport window where stale physics contacts must not trigger hazards/goals.</summary>
    internal bool IsTeleportGraceActive => _teleportGraceFrames > 0;

    // ScriptComponent.Update has no deltaTime parameter; coyote/buffer timers use the fixed tick step.
    private float FrameDt => DeltaTime;
    private const float GroundNormalYThreshold = -0.5f; // world normal other->self points up (Y grows down)

    private TransformComponent? _transform;
    private CharacterControllerComponent? _controller;
    private BoxColliderComponent? _boxCollider;
    private ColliderComponent? _collider;
    private StateComponent? _stateComponent;
    private PhysicsBodyComponent? _physicsBody;
    private SpriteComponent? _sprite;

    private Vector2 _spawnPosition;
    private bool _spawnCaptured;
    private bool _isGrounded;
    private float _facing = 1f;
    private float _coyoteTimer;
    private float _jumpBufferTimer;
    private bool _jumpLockedUntilAirborne;
    private bool _canJumpCut;
    private bool _jumpCutApplied;
    private int _teleportGraceFrames;

    private void EnsureReferences()
    {
        if (gameObject == null)
            return;

        if (_transform == null)
            _transform = gameObject.GetComponent<TransformComponent>();
        if (_controller == null)
            _controller = gameObject.GetComponent<CharacterControllerComponent>();
        if (_boxCollider == null)
            _boxCollider = gameObject.GetComponent<BoxColliderComponent>();
        if (_collider == null)
            _collider = _boxCollider ?? gameObject.GetComponent<ColliderComponent>();
        if (_stateComponent == null)
            _stateComponent = gameObject.GetComponent<StateComponent>();
        if (_physicsBody == null)
            _physicsBody = gameObject.GetComponent<PhysicsBodyComponent>();
        if (_sprite == null)
            _sprite = gameObject.GetComponent<SpriteComponent>();
    }

    public override void Start()
    {
        EnsureReferences();
        CaptureSpawnIfNeeded();
        _isGrounded = ScanGroundContact();
        ApplyState();
    }

    public override void Update()
    {
        if (gameObject == null)
            return;

        EnsureReferences();
        CaptureSpawnIfNeeded();
        if (_controller == null)
        {
            TickTeleportGrace();
            return;
        }

        // Grounding from live touching contacts is robust to enter/exit callback
        // timing and works for tagless tilemap fixtures and one-way platforms.
        bool groundNow = ScanGroundContact();
        if (_jumpLockedUntilAirborne)
        {
            // Ignore the still-touching floor for the frame(s) before physics
            // separates the body after a jump; clears once truly airborne.
            if (!groundNow)
                _jumpLockedUntilAirborne = false;
            else
                groundNow = false;
        }
        _isGrounded = groundNow;

        float axis = MovementEnabled ? PlatformerInput.MoveAxis : 0f;
        if (Math.Abs(axis) > 0.01f)
        {
            _facing = axis > 0f ? 1f : -1f;
            ApplyFacing();
        }

        _controller.VelocityX = MovementEnabled ? axis * MoveSpeed : 0f;

        // Resting on a floor: clear accumulated gravity so walking off a ledge
        // does not start at terminal fall speed. Jump overwrites below.
        if (_isGrounded)
        {
            _controller.VelocityY = 0f;
            _coyoteTimer = Math.Max(0f, CoyoteTime);
            _canJumpCut = false;
            _jumpCutApplied = false;
        }
        else
        {
            _coyoteTimer = Math.Max(0f, _coyoteTimer - FrameDt);
        }

        // The body is frozen whenever LevelFlow disables movement (title card,
        // completion screens and the pause shell): gravity cannot accumulate
        // while gated, so pausing mid-air resumes from the frozen position.
        if (!MovementEnabled)
            _controller.VelocityY = 0f;

        if (MovementEnabled && PlatformerInput.JumpPressed)
            _jumpBufferTimer = Math.Max(0f, JumpBuffer);
        else
            _jumpBufferTimer = Math.Max(0f, _jumpBufferTimer - FrameDt);

        if (!MovementEnabled)
            _jumpBufferTimer = 0f;

        if (MovementEnabled && _jumpBufferTimer > 0f && _coyoteTimer > 0f)
        {
            _controller.VelocityY = -JumpSpeed;
            _jumpBufferTimer = 0f;
            _coyoteTimer = 0f;
            _isGrounded = false;
            _jumpLockedUntilAirborne = true;
            _canJumpCut = true;
            _jumpCutApplied = false;
            PlatformerAudio.Play(JumpSfx);
        }
        else if (MovementEnabled && _canJumpCut && !_jumpCutApplied &&
                 !PlatformerInput.JumpHeld && _controller.VelocityY < 0f)
        {
            // Variable jump height: releasing Jump while rising damps ascent once.
            _controller.VelocityY *= Math.Clamp(JumpCutMultiplier, 0f, 1f);
            _jumpCutApplied = true;
        }

        if (_controller.VelocityY >= 0f)
            _canJumpCut = false;

        ApplyState();
        TickTeleportGrace();
    }

    private void TickTeleportGrace()
    {
        if (_teleportGraceFrames > 0)
            _teleportGraceFrames--;
    }

    /// <summary>
    /// Restores the recorded spawn position (captured in Start), zeroes velocities,
    /// clears grounding/jump state, and resets StateComponent to idle.
    /// </summary>
    public void ResetToSpawn()
    {
        EnsureReferences();
        if (_transform != null)
        {
            if (!_spawnCaptured)
            {
                _spawnPosition = _transform.WorldPosition;
                _spawnCaptured = true;
            }
            _transform.WorldPosition = _spawnPosition;
        }

        if (_controller != null)
        {
            _controller.VelocityX = 0f;
            _controller.VelocityY = 0f;
        }

        var body = _physicsBody?.physicsBody;
        if (body != null)
        {
            body.LinearVelocity = Vector2.Zero;
            if (_transform != null)
            {
                float ppm = gameObject?.ContextScene?.Physics?.PixelsPerMeter ?? 64f;
                if (ppm <= 0f)
                    ppm = 64f;
                body.SetTransform(_spawnPosition / ppm, _transform.Rotation);
            }
        }

        _isGrounded = false;
        _facing = 1f;
        ApplyFacing();
        _coyoteTimer = 0f;
        _jumpBufferTimer = 0f;
        _jumpLockedUntilAirborne = false;
        _canJumpCut = false;
        _jumpCutApplied = false;
        // Aether drops stale contacts on the next step; ignore polled contacts
        // for a couple of frames so hazards/goals at the death spot cannot re-fire.
        _teleportGraceFrames = 2;

        if (_stateComponent != null && _stateComponent.HasState("idle"))
            _stateComponent.SetState("idle");
    }

    private void CaptureSpawnIfNeeded()
    {
        if (_spawnCaptured || _transform == null)
            return;

        _spawnPosition = _transform.WorldPosition;
        _spawnCaptured = true;
    }

    private void ApplyFacing()
    {
        if (_sprite == null)
            return;

        const SpriteEffects flip = SpriteEffects.FlipHorizontally;
        if (_facing < 0f)
            _sprite.Effects |= flip;
        else
            _sprite.Effects &= ~flip;
    }

    private void ApplyState()
    {
        if (_stateComponent == null)
            return;

        string desired;
        if (!_isGrounded)
            desired = _controller != null && _controller.VelocityY < 0f ? "jump" : "fall";
        else if (_controller != null && Math.Abs(_controller.VelocityX) > 0.1f)
            desired = "run";
        else
            desired = "idle";

        if (_stateComponent.HasState(desired))
            _stateComponent.SetState(desired);
    }

    /// <summary>
    /// Scans the player fixture's body contacts for a touching, enabled, non-sensor
    /// contact whose world normal (oriented other -> self) points up on screen
    /// (negative Y). Walls and ceilings fail the normal test; pass-through one-way
    /// underside contacts are disabled by the physics PreSolve filter and skipped.
    /// </summary>
    private bool ScanGroundContact()
    {
        var fixture = _collider?.collider;
        if (fixture == null || fixture.IsSensor)
            return false;

        var body = fixture.Body;
        var edge = body?.ContactList;
        int guard = 0;
        while (edge != null && guard++ < 64)
        {
            var contact = edge.Contact;
            edge = edge.Next;

            if (contact == null || !contact.IsTouching || !contact.Enabled)
                continue;

            var manifold = contact.Manifold;
            if (manifold.PointCount <= 0)
                continue;

            var fixtureA = contact.FixtureA;
            var fixtureB = contact.FixtureB;
            bool selfIsA = ReferenceEquals(fixtureA, fixture);
            bool selfIsB = ReferenceEquals(fixtureB, fixture);
            if (!selfIsA && !selfIsB)
                continue;

            var otherFixture = selfIsA ? fixtureB : fixtureA;
            if (otherFixture == null || otherFixture.IsSensor)
                continue;

            // LocalNormal lives in fixtureA's body frame and points A -> B.
            var localNormal = manifold.LocalNormal;
            var bodyA = fixtureA!.Body;
            float cos = MathF.Cos(bodyA.Rotation);
            float sin = MathF.Sin(bodyA.Rotation);
            var worldNormalAtoB = new Vector2(
                localNormal.X * cos - localNormal.Y * sin,
                localNormal.X * sin + localNormal.Y * cos);

            // Orient other -> self; ground is an upward-pointing support normal.
            var toSelf = selfIsA ? -worldNormalAtoB : worldNormalAtoB;
            if (toSelf.Y <= GroundNormalYThreshold)
                return true;
        }

        return false;
    }
}
