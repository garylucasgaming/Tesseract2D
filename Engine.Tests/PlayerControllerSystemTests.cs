using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

public sealed class PlayerControllerSystemTests
{
    private static InputActionMap MovementMap() => new(new[]
    {
        InputActionBinding.Axis("Horizontal",
            InputBinding.SignedKey(Keys.A, -1f),
            InputBinding.SignedKey(Keys.D, 1f)),
        InputActionBinding.Axis("Vertical",
            InputBinding.SignedKey(Keys.W, -1f),
            InputBinding.SignedKey(Keys.S, 1f)),
        InputActionBinding.Button("Jump", InputBinding.Key(Keys.Space)),
    });

    private static GamePadState MakeGamepad(float leftX, float leftY) => new(
        new GamePadThumbSticks(new Vector2(leftX, leftY), Vector2.Zero),
        new GamePadTriggers(),
        new GamePadButtons(),
        new GamePadDPad());

    private static (GameScene scene, NullInputSource source, SessionGlobals session) CreateScene(
        out GameObject entity,
        out PlayerControllerComponent player,
        EngineContext? context = null)
    {
        context ??= new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);
        entity = scene.Spawn("Player", 0f, 0f);
        player = entity.AddComponent<PlayerControllerComponent>();
        return (scene, source, session);
    }

    [Fact]
    public void HorizontalAxisMovesTransformDirectly()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        player.HorizontalAction = "Horizontal";
        player.Speed = 100f;
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.D);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.Equal(10f, transform.X, 3f); // Speed * dt
        Assert.Equal(0f, transform.Y, 3f);
        Assert.Equal(1f, player.MoveInput.X, 3f);
    }

    [Fact]
    public void DiagonalKeyboardInputIsNormalized()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        player.HorizontalAction = "Horizontal";
        player.VerticalAction = "Vertical";
        player.Speed = 100f;
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.D, Keys.S);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        var transform = entity.GetComponent<TransformComponent>()!;
        var axisDistance = player.Speed * 0.1f;
        var expected = axisDistance * (1f / MathF.Sqrt(2f));
        Assert.Equal(expected, transform.X, 3f);
        Assert.Equal(expected, transform.Y, 3f);

        // Raw per-axis input would travel axisDistance on EACH axis; normalization
        // caps the frame's total travel at Speed * dt.
        Assert.Equal(axisDistance, MathF.Sqrt(transform.X * transform.X + transform.Y * transform.Y), 3f);
        Assert.Equal(1f, player.MoveInput.Length(), 3f);
    }

    [Fact]
    public void AxisInputDrivesCharacterControllerVelocityAndStopsOnRelease()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        var character = entity.AddComponent<CharacterControllerComponent>();
        player.HorizontalAction = "Horizontal";
        player.Speed = 200f;
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.A);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(-200f, character.VelocityX, 3f);

        // The character controller integrates on top: X moves 200 * 0.1; gravity's
        // first frame builds 980 * 0.1 of fall velocity, moving Y by 98 * 0.1.
        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.Equal(-20f, transform.X, 3f);
        Assert.Equal(9.8f, transform.Y, 2f);
        Assert.Equal(98f, character.VelocityY, 2f);

        // Releasing zeroes horizontal velocity; the entity stops accelerating.
        source.KeyboardState = new KeyboardState();
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(0f, character.VelocityX, 3f);
        Assert.Equal(-20f, transform.X, 3f);
    }

    [Fact]
    public void GamepadAxisBelowActionDeadzoneProducesNoMovement()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        player.HorizontalAction = "Horizontal";
        player.Speed = 100f;
        session.InputManager.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Axis("Horizontal", InputBinding.PadAxis(InputBinding.GamepadStickAxis(0))),
        }));

        // 0.1 deflection sits under the action's default 0.2 deadzone → zero.
        source.GamepadState = MakeGamepad(0.1f, 0f);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(0f, player.MoveInput.X, 3f);
        Assert.Equal(0f, entity.GetComponent<TransformComponent>()!.X, 3f);

        // 0.5 deflection rescales to (0.5 - 0.2) / (1 - 0.2) = 0.375.
        source.GamepadState = MakeGamepad(0.5f, 0f);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(0.375f, player.MoveInput.X, 3f);
    }

    [Fact]
    public void ButtonActionFiresGameEventOnPressEdgeOnly()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        var listener = entity.AddComponent<ListenerComponent>();
        player.JumpAction = "Jump";
        player.OnJumpPressed.TargetGameObject = entity;
        player.OnJumpPressed.TargetComponentTypeName = typeof(ListenerComponent).Name;
        player.OnJumpPressed.MethodName = nameof(ListenerComponent.Pressed);
        session.InputManager.SetActionMap(MovementMap());

        // Press.
        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, listener.PressCount);

        // Held: no new press edge.
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, listener.PressCount);

        // Release: press-edge-only wiring fires nothing.
        source.KeyboardState = new KeyboardState();
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, listener.PressCount);

        // Re-press fires again.
        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(2, listener.PressCount);
    }

    [Fact]
    public void DoesNotRunWhileEditing()
    {
        var context = new EngineContext { PlayState = false };
        var (scene, source, session) = CreateScene(out var entity, out var player, context);
        player.HorizontalAction = "Horizontal";
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.D);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: false);

        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.Equal(0f, transform.X, 3f);
        Assert.Equal(0f, transform.Y, 3f);
    }

    [Fact]
    public void ResolveMoveVectorAppliesDeadzoneAndNormalization()
    {
        var component = new PlayerControllerComponent();
        component.Deadzone = 0.15f;

        // Under the radial deadzone: snap to zero.
        Assert.Equal(Vector2.Zero, component.ResolveMoveVector(0.1f, 0f));
        Assert.Equal(Vector2.Zero, component.ResolveMoveVector(0.1f, 0.1f));

        // Between deadzone and full deflection: passes through unscaled.
        Assert.Equal(0.5f, component.ResolveMoveVector(0.5f, 0f).X, 3f);

        // Keyboard diagonal: each axis is 1, so the raw magnitude is sqrt(2) and is
        // scaled back to unit length — the diagonal is not faster.
        var diagonal = component.ResolveMoveVector(1f, 1f);
        Assert.Equal(1f / MathF.Sqrt(2f), diagonal.X, 4f);
        Assert.Equal(1f / MathF.Sqrt(2f), diagonal.Y, 4f);
        Assert.Equal(1f, diagonal.Length(), 3f);

        // Anything above 1 clamps to unit length.
        Assert.Equal(1f, component.ResolveMoveVector(1.5f, 0f).X, 3f);
    }

    [Fact]
    public void ButtonPressWithStateBindingTransitionsStateComponent()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        var state = entity.AddComponent<StateComponent>();
        state.AddState("Ground");
        state.AddState("Air");
        player.JumpAction = "Jump";
        player.JumpState = "Air";
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal("Air", state.CurrentState);

        // Held: SetState no-ops on the already-current state; no event churn.
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("Air", state.CurrentState);

        // Landing back to Ground, a re-press re-enters Air.
        state.SetState("Ground");
        source.KeyboardState = new KeyboardState();
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("Ground", state.CurrentState);

        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("Air", state.CurrentState);
    }

    [Fact]
    public void ButtonPressWithUnregisteredStateBindingIsANoOp()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        var state = entity.AddComponent<StateComponent>();
        state.AddState("Ground");
        player.JumpAction = "Jump";
        player.JumpState = "Air"; // declared on the controller, never registered
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        // Strict SetState: no silent registration, no transition.
        Assert.Null(state.CurrentState);
        Assert.Single(state.States);
    }

    [Fact]
    public void EmptyStateBindingsAreANoOp()
    {
        var (scene, source, session) = CreateScene(out var entity, out var player);
        var state = entity.AddComponent<StateComponent>();
        state.AddState("Ground");
        player.JumpAction = "Jump";
        // No JumpState/FireState/InteractState binding: press must not touch state.
        session.InputManager.SetActionMap(MovementMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);

        Assert.Null(state.CurrentState);

        // A binding with no StateComponent on the entity is equally inert.
        player.JumpState = "Ground";
        entity.RemoveComponent(state);
        source.KeyboardState = new KeyboardState();
        session.InputManager.Update();
        scene.Update(0.1f, playModeActive: true);
    }

    private sealed class ListenerComponent : GameComponent
    {
        public int PressCount { get; private set; }

        public void Pressed() => PressCount++;
    }
}
