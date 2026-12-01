using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

public sealed class InputActionSystemTests
{
    private static InputActionMap JumpMap() => new(new[]
    {
        new InputActionBinding("Jump", new[] { Keys.Space }, new[] { Buttons.A }),
    });

    [Fact]
    public void PressAndReleaseInvokeAuthoredGameEvents()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);
        var entity = new GameObject { Name = "Player" };
        var listener = entity.AddComponent<ListenerComponent>();
        var action = entity.AddComponent<InputActionComponent>();
        action.ActionName = "Jump";
        action.OnPressed.TargetGameObject = entity;
        action.OnPressed.TargetComponentTypeName = typeof(ListenerComponent).Name;
        action.OnPressed.MethodName = nameof(ListenerComponent.Pressed);
        action.OnReleased.TargetGameObject = entity;
        action.OnReleased.TargetComponentTypeName = typeof(ListenerComponent).Name;
        action.OnReleased.MethodName = nameof(ListenerComponent.Released);
        scene.AddGameObject(entity);
        session.InputManager.SetActionMap(JumpMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        session.InputManager.Update();
        scene.Update(0.016f, playModeActive: true);
        session.InputManager.Update();
        scene.Update(0.016f, playModeActive: true);

        Assert.True(action.IsDown);
        Assert.Equal(1, listener.PressCount);
        Assert.Equal(0, listener.ReleaseCount);

        source.KeyboardState = new KeyboardState();
        session.InputManager.Update();
        scene.Update(0.016f, playModeActive: true);

        Assert.False(action.IsDown);
        Assert.Equal(1, listener.PressCount);
        Assert.Equal(1, listener.ReleaseCount);
    }

    [Fact]
    public void StoppedSceneRebaselinesComponentStateWithoutFiring()
    {
        var context = new EngineContext { PlayState = false };
        var source = new NullInputSource { KeyboardState = new KeyboardState(Keys.Space) };
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);
        var entity = new GameObject { Name = "Player" };
        var listener = entity.AddComponent<ListenerComponent>();
        var action = entity.AddComponent<InputActionComponent>();
        action.ActionName = "Jump";
        action.OnPressed.TargetGameObject = entity;
        action.OnPressed.TargetComponentTypeName = typeof(ListenerComponent).Name;
        action.OnPressed.MethodName = nameof(ListenerComponent.Pressed);
        scene.AddGameObject(entity);
        session.InputManager.SetActionMap(JumpMap());

        session.InputManager.Update();
        scene.Update(0.016f, playModeActive: false);

        Assert.True(action.IsDown);
        Assert.Equal(0, listener.PressCount);

        context.PlayState = true;
        session.InputManager.Update();
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(0, listener.PressCount);
    }

    [Fact]
    public void KeyboardAndGamepadActionsDriveACustomMovementSystem()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);
        var entity = scene.Spawn("Player", 10f, 20f);
        var movement = new RightMovementSystem(session.InputManager);
        scene.Systems.AddSystem(movement);
        session.InputManager.SetActionMap(new InputActionMap(new[]
        {
            new InputActionBinding("MoveRight", new[] { Keys.D }, new[] { Buttons.A }),
        }));

        source.KeyboardState = new KeyboardState(Keys.D);
        session.InputManager.Update();
        scene.Update(0.5f, playModeActive: true);

        var startX = entity.GetComponent<TransformComponent>()!.X;
        Assert.True(startX > 10f);

        source.KeyboardState = new KeyboardState();
        source.GamepadState = new GamePadState(
            new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
            new GamePadTriggers(),
            new GamePadButtons(Buttons.A),
            new GamePadDPad());
        session.InputManager.Update();
        scene.Update(0.5f, playModeActive: true);

        Assert.True(entity.GetComponent<TransformComponent>()!.X > startX);
    }

    private sealed class RightMovementSystem : GameSystem
    {
        private readonly InputManager _input;

        public RightMovementSystem(InputManager input)
        {
            _input = input;
            RequiredComponents = Query.Has<TransformComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override IComponentQuery RequiredComponents { get; set; }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if(!_input.IsActionDown("MoveRight"))
                return;

            foreach(var entity in gameObjects)
            {
                var transform = entity.GetComponent<TransformComponent>();
                if(transform is not null)
                    transform.X += 60f * deltaTime;
            }
        }
    }

    private sealed class ListenerComponent : GameComponent
    {
        public int PressCount { get; private set; }
        public int ReleaseCount { get; private set; }

        public void Pressed() => PressCount++;
        public void Released() => ReleaseCount++;
    }
}
