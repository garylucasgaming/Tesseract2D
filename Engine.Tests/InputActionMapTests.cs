using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

public sealed class InputActionMapTests
{
    private static InputActionMap JumpMap() => new(new[]
    {
        new InputActionBinding("Jump", new[] { Keys.Space }, new[] { Buttons.A }),
        new InputActionBinding("MoveLeft", new[] { Keys.A, Keys.Left }),
    });

    private static GamePadState PadWithA() => new(
        new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
        new GamePadTriggers(),
        new GamePadButtons(Buttons.A),
        new GamePadDPad());

    [Fact]
    public void KeyboardAndGamepadBindingsResolveByName()
    {
        var source = new NullInputSource { KeyboardState = new KeyboardState(Keys.Space) };
        var input = new InputManager(source);
        input.SetActionMap(JumpMap());

        input.Update();
        Assert.True(input.IsActionDown("Jump"));
        Assert.True(input.IsActionDown("jump"));
        Assert.False(input.IsActionDown("MoveLeft"));

        source.KeyboardState = new KeyboardState();
        source.GamepadState = PadWithA();
        input.Update();

        Assert.True(input.IsActionDown("Jump"));
    }

    [Fact]
    public void PressAndReleaseEdgesFireNameEventsOnce()
    {
        var source = new NullInputSource { KeyboardState = new KeyboardState(Keys.Space) };
        var input = new InputManager(source);
        input.SetActionMap(JumpMap());
        var pressed = 0;
        var released = 0;
        input.OnActionPressed += name => pressed += name == "Jump" ? 1 : 0;
        input.OnActionReleased += name => released += name == "Jump" ? 1 : 0;

        input.Update();

        Assert.True(input.WasActionPressed("Jump"));
        Assert.False(input.WasActionReleased("Jump"));
        Assert.Equal(1, pressed);
        Assert.Equal(0, released);

        input.Update();
        Assert.False(input.WasActionPressed("Jump"));
        Assert.False(input.WasActionReleased("Jump"));
        Assert.Equal(1, pressed);

        source.KeyboardState = new KeyboardState();
        input.Update();

        Assert.False(input.WasActionPressed("Jump"));
        Assert.True(input.WasActionReleased("Jump"));
        Assert.Equal(1, pressed);
        Assert.Equal(1, released);
    }

    [Fact]
    public void FlushActionsSuppressesAHeldKeyAcrossTheBoundary()
    {
        var source = new NullInputSource { KeyboardState = new KeyboardState(Keys.Space) };
        var input = new InputManager(source);
        input.SetActionMap(JumpMap());
        var pressed = 0;
        input.OnActionPressed += name => pressed += name == "Jump" ? 1 : 0;

        input.Update();
        Assert.Equal(1, pressed);

        input.FlushActions();
        input.Update();

        Assert.True(input.IsActionDown("Jump"));
        Assert.False(input.WasActionPressed("Jump"));
        Assert.Equal(1, pressed);
    }

    [Fact]
    public void SerializerRoundTripsKeyboardAndGamepadBindings()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"t2d-input-actions-{Guid.NewGuid():N}.inputactions");

        try
        {
            GameplayInputActionMapSerializer.Save(JumpMap(), path);
            var text = File.ReadAllText(path);
            Assert.Contains("Version: 1", text);
            Assert.Contains("Jump", text);

            var loaded = GameplayInputActionMapSerializer.Load(path);
            Assert.Equal(2, loaded.Actions.Count);
            Assert.True(loaded.TryGet("jump", out var jump));
            Assert.Contains(Keys.Space, jump.Keys);
            Assert.Contains(Buttons.A, jump.Buttons);
            Assert.True(loaded.TryGet("MoveLeft", out var left));
            Assert.Contains(Keys.A, left.Keys);
            Assert.Contains(Keys.Left, left.Keys);
            Assert.Empty(left.Buttons);
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRejectsFutureVersion()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"t2d-input-actions-{Guid.NewGuid():N}.inputactions");

        try
        {
            File.WriteAllText(path, "Version: 2\nActions: []\n");
            Assert.Throws<SerializationVersionException>(() => GameplayInputActionMapSerializer.Load(path));
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SessionLoadsTheProjectActionMapFromTheContentRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-input-project-{Guid.NewGuid():N}");
        var content = Path.Combine(root, "Content");
        Directory.CreateDirectory(content);
        var source = new NullInputSource { KeyboardState = new KeyboardState(Keys.Space) };
        var context = new EngineContext { CurrentProjectRoot = root };
        var session = new SessionGlobals(context, source);

        try
        {
            GameplayInputActionMapSerializer.Save(JumpMap(), Path.Combine(content, "GameplayInput.inputactions"));
            session.UpdateInput();

            Assert.NotNull(session.InputManager.ActionMap);
            Assert.True(session.InputManager.IsActionDown("Jump"));
        }
        finally
        {
            if(Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SessionWithoutAnActionMapLeavesActionsDisabled()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-input-project-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var context = new EngineContext { CurrentProjectRoot = root };
        var session = new SessionGlobals(context, new NullInputSource());

        try
        {
            session.UpdateInput();
            Assert.Null(session.InputManager.ActionMap);
            Assert.False(session.InputManager.IsActionDown("Jump"));
        }
        finally
        {
            if(Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SessionFlushesHeldActionsWhenPlayStateChanges()
    {
        var context = new EngineContext();
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        session.InputManager.SetActionMap(JumpMap());
        var pressed = 0;
        session.InputManager.OnActionPressed += name => pressed += name == "Jump" ? 1 : 0;

        source.KeyboardState = new KeyboardState(Keys.Space);
        session.UpdateInput();
        Assert.Equal(1, pressed);

        context.PlayState = true;
        session.UpdateInput();

        Assert.True(session.InputManager.IsActionDown("Jump"));
        Assert.False(session.InputManager.WasActionPressed("Jump"));
        Assert.Equal(1, pressed);
    }
}
