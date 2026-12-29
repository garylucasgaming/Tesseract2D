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
            Assert.Contains("Version: 2", text);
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
            File.WriteAllText(path, "Version: 3\nActions: []\n");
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

    [Fact]
    public void MouseBindingsTriggerFromSnapshotButtons()
    {
        var source = new NullInputSource { IsLeftButtonDown = true };
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Button("Attack", InputBinding.Mouse(MouseButton.Left)),
            InputActionBinding.Button("Block", InputBinding.Mouse(MouseButton.Right)),
            InputActionBinding.Button("Zoom", InputBinding.Mouse(MouseButton.Middle)),
        }));

        input.Update();
        Assert.True(input.IsActionDown("Attack"));
        Assert.False(input.IsActionDown("Block"));
        Assert.False(input.IsActionDown("Zoom"));

        source.IsLeftButtonDown = false;
        source.IsMiddleButtonDown = true;
        input.Update();

        Assert.False(input.IsActionDown("Attack"));
        Assert.True(input.IsActionDown("Zoom"));
    }

    [Fact]
    public void KeyboardChordsRequireTheModifierKeys()
    {
        var source = new NullInputSource();
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Button("Cut", InputBinding.Key(Keys.X, Keys.LeftControl)),
        }));

        source.KeyboardState = new KeyboardState(Keys.X);
        input.Update();
        Assert.False(input.IsActionDown("Cut"));

        source.KeyboardState = new KeyboardState(Keys.X, Keys.LeftControl);
        input.Update();
        Assert.True(input.IsActionDown("Cut"));

        source.KeyboardState = new KeyboardState(Keys.X);
        input.Update();
        Assert.False(input.IsActionDown("Cut"));
    }

    [Fact]
    public void SignedKeyboardKeysDriveAxisActions()
    {
        var source = new NullInputSource();
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Axis(
                "Horizontal",
                InputBinding.SignedKey(Keys.A, -1f),
                InputBinding.Key(Keys.D)),
        }));

        source.KeyboardState = new KeyboardState(Keys.A);
        input.Update();
        Assert.Equal(-1f, input.GetActionAxis("Horizontal"), 3);
        Assert.Equal(-1f, input.GetActionAxisRaw("Horizontal"), 3);
        Assert.True(input.IsActionDown("Horizontal"));

        source.KeyboardState = new KeyboardState(Keys.D);
        input.Update();
        Assert.Equal(1f, input.GetActionAxis("Horizontal"), 3);

        source.KeyboardState = new KeyboardState(Keys.A, Keys.D);
        input.Update();
        Assert.Equal(0f, input.GetActionAxis("Horizontal"), 3);
        Assert.False(input.IsActionDown("Horizontal"));
    }

    [Fact]
    public void GamepadStickAndTriggerAxesFeedAxisActions()
    {
        var source = new NullInputSource();
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Axis("Look", InputBinding.PadAxis(InputBinding.GamepadStickAxis(0))),
            InputActionBinding.Axis("Gas", InputBinding.PadAxis(InputBinding.GamepadTriggerRightCode)),
        }));

        source.GamepadState = PadWithThumbsticks(1f);
        input.Update();
        Assert.Equal(1f, input.GetActionAxis("Look"), 3);
        Assert.Equal(0f, input.GetActionAxis("Gas"), 3);

        source.GamepadState = PadWithThumbsticks(-1f);
        input.Update();
        Assert.Equal(-1f, input.GetActionAxis("Look"), 3);

        source.GamepadState = PadWithTriggers(0f, 0.5f);
        input.Update();
        Assert.Equal(0.5f, input.GetActionAxisRaw("Gas"), 3);
        Assert.Equal(0.375f, input.GetActionAxis("Gas"), 3);
    }

    [Fact]
    public void DeadzoneAndInvertAreAppliedToAxisActions()
    {
        Assert.Equal(0f, InputAxisMath.ApplyDeadzone(0.1f, 0.2f), 3);
        Assert.Equal(0.375f, InputAxisMath.ApplyDeadzone(0.5f, 0.2f), 3);
        Assert.Equal(-0.375f, InputAxisMath.ApplyDeadzone(-0.5f, 0.2f), 3);
        Assert.Equal(1f, InputAxisMath.ApplyDeadzone(1f, 0.2f), 3);
        Assert.Equal(0.5f, InputAxisMath.ApplyDeadzone(0.5f, 0f), 3);
        Assert.Equal(0f, InputAxisMath.ApplyDeadzone(0.5f, 1f), 3);

        var source = new NullInputSource();
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            new InputActionBinding(
                "Look",
                InputActionType.Axis,
                new[] { InputBinding.PadAxis(InputBinding.GamepadStickAxis(0)) },
                invert: true),
        }));

        source.GamepadState = PadWithThumbsticks(1f);
        input.Update();
        Assert.Equal(-1f, input.GetActionAxis("Look"), 3);
    }

    [Fact]
    public void MouseDeltaFeedsAxisActionsWithSensitivityAndBypassesDeadzone()
    {
        var source = new NullInputSource { MousePosition = new Vector2(10f, 0f) };
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            new InputActionBinding(
                "Pan",
                InputActionType.Axis,
                new[] { InputBinding.MouseAxis(InputBinding.MouseDeltaXCode) },
                sensitivity: 2f),
            new InputActionBinding(
                "Tilt",
                InputActionType.Axis,
                new[] { InputBinding.MouseAxis(InputBinding.MouseDeltaYCode) },
                invert: true),
        }));

        input.Update();
        Assert.Equal(0f, input.MouseDelta.X);
        Assert.Equal(0f, input.GetActionAxis("Pan"), 3);

        source.MousePosition = new Vector2(10.25f, 1f);
        input.Update();
        Assert.Equal(0.25f, input.MouseDelta.X);
        Assert.Equal(0.5f, input.GetActionAxis("Pan"), 3);
        Assert.Equal(0.5f, input.GetActionAxisRaw("Pan"), 3);
        Assert.Equal(-1f, input.GetActionAxis("Tilt"), 3);
    }

    [Fact]
    public void MouseWheelBindingsDriveButtonActionsAndEdges()
    {
        var source = new NullInputSource();
        var input = new InputManager(source);
        input.SetActionMap(new InputActionMap(new[]
        {
            new InputActionBinding("WeaponNext", InputActionType.Button, new[] { InputBinding.MouseWheelUp() }),
            new InputActionBinding("WeaponPrev", InputActionType.Button, new[] { InputBinding.MouseWheelDown() }),
        }));

        input.Update();
        Assert.False(input.IsActionDown("WeaponNext"));

        source.ScrollWheelValue = 120;
        input.Update();
        Assert.True(input.IsActionDown("WeaponNext"));
        Assert.True(input.WasActionPressed("WeaponNext"));
        Assert.False(input.IsActionDown("WeaponPrev"));

        input.Update();
        Assert.False(input.IsActionDown("WeaponNext"));
        Assert.True(input.WasActionReleased("WeaponNext"));

        source.ScrollWheelValue = 0;
        input.Update();
        Assert.True(input.IsActionDown("WeaponPrev"));
        Assert.True(input.WasActionPressed("WeaponPrev"));
    }

    [Fact]
    public void FocusLossClearsHeldAndEdgeStates()
    {
        var source = new NullInputSource { KeyboardState = new KeyboardState(Keys.Space) };
        var input = new InputManager(source);
        input.SetActionMap(JumpMap());
        var pressed = 0;
        var released = 0;
        input.OnActionPressed += name => pressed += name == "Jump" ? 1 : 0;
        input.OnActionReleased += name => released += name == "Jump" ? 1 : 0;

        input.Update();
        Assert.True(input.IsActionDown("Jump"));

        source.HasFocus = false;
        input.Update();
        Assert.False(input.IsActionDown("Jump"));
        Assert.False(input.WasActionPressed("Jump"));
        Assert.False(input.WasActionReleased("Jump"));
        Assert.Equal(1, pressed);
        Assert.Equal(0, released);

        // Key still held on the regain frame: state re-baselines without a press edge.
        source.HasFocus = true;
        input.Update();
        Assert.True(input.IsActionDown("Jump"));
        Assert.False(input.WasActionPressed("Jump"));
        Assert.Equal(1, pressed);
        Assert.Equal(0, released);
    }

    [Fact]
    public void BindingCompactStringsAndDisplayNamesRoundTrip()
    {
        Assert.True(InputBinding.TryParse("Gamepad:Axis0+", out var axisRight));
        Assert.Equal(InputDevice.Gamepad, axisRight.Device);
        Assert.Equal("Axis0", axisRight.Code);
        Assert.Equal(1f, axisRight.Sign, 3);
        Assert.Equal("Gamepad:Axis0+", axisRight.ToCompactString());
        Assert.Equal("Left Stick Right", axisRight.GetDisplayName());

        Assert.True(InputBinding.TryParse("Gamepad:Axis0-", out var axisLeft));
        Assert.Equal(-1f, axisLeft.Sign, 3);
        Assert.Equal("Left Stick Left", axisLeft.GetDisplayName());

        Assert.True(InputBinding.TryParse("Keyboard:LeftControl+X", out var chord));
        Assert.Equal(InputDevice.Keyboard, chord.Device);
        Assert.Equal(Keys.X, chord.KeyboardKey);
        Assert.Equal(new[] { Keys.LeftControl }, chord.Modifiers);
        Assert.Equal("Keyboard:LeftControl+X", chord.ToCompactString());
        Assert.Equal("Ctrl + X", chord.GetDisplayName());

        Assert.True(InputBinding.TryParse("Mouse:Left", out var mouseLeft));
        Assert.Equal(InputDevice.Mouse, mouseLeft.Device);
        Assert.Equal("Mouse Left", mouseLeft.GetDisplayName());

        Assert.True(InputBinding.TryParse("Mouse:WheelUp", out var wheelUp));
        Assert.Equal(InputBinding.MouseWheelUpCode, wheelUp.Code);
        Assert.Equal("Mouse:WheelUp", wheelUp.ToCompactString());
        Assert.Equal("Mouse Wheel Up", wheelUp.GetDisplayName());

        Assert.False(InputBinding.TryParse("Bogus", out _));
        Assert.False(InputBinding.TryParse(null, out _));
    }

    [Fact]
    public void OverridesReplaceBindingsAndIgnoreUnknownActions()
    {
        var map = JumpMap();
        var profile = new InputActionOverridesProfile();
        profile.Actions.Add(new InputActionOverrideEntry
        {
            Name = "jump",
            Bindings = new List<InputBinding> { InputBinding.Pad(Buttons.B) },
        });
        profile.Actions.Add(new InputActionOverrideEntry
        {
            Name = "Ghost",
            Bindings = new List<InputBinding> { InputBinding.Key(Keys.G) },
        });

        var applied = InputActionOverrides.Apply(map, profile);

        Assert.True(applied.TryGet("Jump", out var jump));
        Assert.Empty(jump.Keys);
        Assert.Contains(Buttons.B, jump.Buttons);
        Assert.True(applied.TryGet("MoveLeft", out var left));
        Assert.Contains(Keys.A, left.Keys);
        Assert.Equal(2, applied.Actions.Count);

        // The source map is not mutated.
        Assert.True(map.TryGet("Jump", out var authored));
        Assert.Contains(Keys.Space, authored.Keys);
    }

    [Fact]
    public void OverridesProfileRoundTripsThroughYaml()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"t2d-input-overrides-{Guid.NewGuid():N}.yaml");

        try
        {
            var profile = new InputActionOverridesProfile();
            profile.Actions.Add(new InputActionOverrideEntry
            {
                Name = "Look",
                Bindings = new List<InputBinding>
                {
                    InputBinding.MouseAxis(InputBinding.MouseDeltaYCode, -1f),
                    InputBinding.Key(Keys.X, Keys.LeftControl),
                    InputBinding.PadAxis(InputBinding.GamepadStickAxis(0)),
                },
            });
            InputActionOverrides.Save(profile, path);

            var loaded = InputActionOverrides.Load(path);
            Assert.Equal(InputActionOverrides.FormatVersion, loaded.Version);
            var entry = Assert.Single(loaded.Actions);
            Assert.Equal("Look", entry.Name);
            Assert.Equal(3, entry.Bindings.Count);
            Assert.Equal(InputDevice.Mouse, entry.Bindings[0].Device);
            Assert.Equal(InputBinding.MouseDeltaYCode, entry.Bindings[0].Code);
            Assert.Equal(-1f, entry.Bindings[0].Sign, 3);
            Assert.Equal(InputDevice.Keyboard, entry.Bindings[1].Device);
            Assert.Equal(new[] { Keys.LeftControl }, entry.Bindings[1].Modifiers);
            Assert.Equal(InputDevice.Gamepad, entry.Bindings[2].Device);
            Assert.Equal("Axis0", entry.Bindings[2].Code);
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRoundTripsV2DevicesTypesAndProperties()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"t2d-input-actions-{Guid.NewGuid():N}.inputactions");

        var map = new InputActionMap(new InputActionBinding[]
        {
            new(
                "Horizontal",
                InputActionType.Axis,
                new[]
                {
                    InputBinding.SignedKey(Keys.A, -1f),
                    InputBinding.Key(Keys.D),
                },
                deadzone: 0.3f,
                invert: true,
                sensitivity: 2.5f),
            new(
                "Attack",
                InputActionType.Button,
                new[]
                {
                    InputBinding.Key(Keys.X, Keys.LeftControl),
                    InputBinding.Mouse(MouseButton.Left),
                    InputBinding.Pad(Buttons.X),
                    InputBinding.PadAxis(InputBinding.GamepadStickAxis(2)),
                    InputBinding.PadAxis(InputBinding.GamepadTriggerRightCode),
                    InputBinding.MouseAxis(InputBinding.MouseDeltaYCode),
                }),
        });

        try
        {
            GameplayInputActionMapSerializer.Save(map, path);
            var text = File.ReadAllText(path);
            Assert.Contains("Version: 2", text);
            Assert.Contains("Type: Axis", text);
            Assert.Contains("Device: Gamepad", text);

            var loaded = GameplayInputActionMapSerializer.Load(path);
            Assert.True(loaded.TryGet("Horizontal", out var horizontal));
            Assert.Equal(InputActionType.Axis, horizontal.Type);
            Assert.Equal(0.3f, horizontal.Deadzone, 3);
            Assert.True(horizontal.Invert);
            Assert.Equal(2.5f, horizontal.Sensitivity, 3);
            Assert.Equal(2, horizontal.Bindings.Count);
            Assert.Equal(-1f, horizontal.Bindings[0].Sign, 3);
            Assert.Equal(Keys.A, horizontal.Bindings[0].KeyboardKey);

            Assert.True(loaded.TryGet("Attack", out var attack));
            Assert.Equal(InputActionType.Button, attack.Type);
            Assert.Equal(6, attack.Bindings.Count);
            Assert.Equal(new[] { Keys.LeftControl }, attack.Bindings[0].Modifiers);
            Assert.Equal(InputDevice.Mouse, attack.Bindings[1].Device);
            Assert.Equal(InputBinding.MouseLeftCode, attack.Bindings[1].Code);
            Assert.Equal(InputDevice.Gamepad, attack.Bindings[2].Device);
            Assert.Equal(Buttons.X, attack.Bindings[2].GamepadButton);
            Assert.Equal("Axis2", attack.Bindings[3].Code);
            Assert.Equal(InputBinding.GamepadTriggerRightCode, attack.Bindings[4].Code);
            Assert.Equal(InputBinding.MouseDeltaYCode, attack.Bindings[5].Code);
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SerializerLoadsLegacyV1FilesAssumingKeyboard()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"t2d-input-actions-{Guid.NewGuid():N}.inputactions");

        const string legacy =
@"Version: 1
Actions:
- Name: Jump
  Keys: [Space]
  Buttons: [A]
- Name: MoveLeft
  Keys: [A, Left]
  Buttons: []";

        try
        {
            File.WriteAllText(path, legacy);

            var loaded = GameplayInputActionMapSerializer.Load(path);
            Assert.Equal(2, loaded.Actions.Count);
            Assert.True(loaded.TryGet("Jump", out var jump));
            Assert.Equal(InputActionType.Button, jump.Type);
            Assert.Contains(Keys.Space, jump.Keys);
            Assert.Contains(Buttons.A, jump.Buttons);
            Assert.True(loaded.TryGet("MoveLeft", out var left));
            Assert.Contains(Keys.Left, left.Keys);
            Assert.Empty(left.Buttons);
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    private static GamePadState PadWithThumbsticks(float leftX) => new(
        new GamePadThumbSticks(new Vector2(leftX, 0f), Vector2.Zero),
        new GamePadTriggers(),
        new GamePadButtons(),
        new GamePadDPad());

    private static GamePadState PadWithTriggers(float left, float right) => new(
        new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
        new GamePadTriggers(left, right),
        new GamePadButtons(),
        new GamePadDPad());
}
