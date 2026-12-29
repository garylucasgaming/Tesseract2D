using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Static <see cref="Input"/> façade semantics over a <see cref="NullInputSource"/>:
/// action queries, raw device overloads, contexts, runtime rebinding and the
/// registration lifecycle. Test parallelization is disabled for this assembly, so
/// other tests creating <c>SessionGlobals</c> cannot race the registration slot.
/// </summary>
public sealed class InputFacadeTests
{
    private static InputActionMap FacadeMap() => new(new[]
    {
        new InputActionBinding("Jump", new[] { Keys.Space }),
        new InputActionBinding("Menu", new[] { Keys.Escape }),
        InputActionBinding.Axis(
            "Horizontal",
            InputBinding.SignedKey(Keys.A, -1f),
            InputBinding.SignedKey(Keys.D, 1f)),
    });

    private static GamePadState PadWithA() => new(
        new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
        new GamePadTriggers(),
        new GamePadButtons(Buttons.A),
        new GamePadDPad());

    private static (InputManager Manager, NullInputSource Source) RegisterFacade(InputActionMap? map = null)
    {
        Input.ClearRegistration();
        var source = new NullInputSource();
        var manager = new InputManager(source);
        Input.Register(manager);
        if(map is not null)
            manager.SetActionMap(map);
        return (manager, source);
    }

    [Fact]
    public void QueriesReturnDefaultsWhenNoSessionIsRegistered()
    {
        Input.ClearRegistration();

        Assert.Null(Input.Current);
        Assert.False(Input.HasFocus);
        Assert.Equal(Vector2.Zero, Input.MouseDelta);
        Assert.Equal(Vector2.Zero, Input.MousePosition);

        Assert.False(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));
        Assert.False(Input.WasReleased("Jump"));
        Assert.Equal(0f, Input.GetAxis("Jump"));
        Assert.Equal(0f, Input.GetAxisRaw("Jump"));

        Assert.False(Input.IsDown(Keys.Space));
        Assert.False(Input.WasPressed(Keys.Space));
        Assert.False(Input.WasReleased(Keys.Space));
        Assert.False(Input.IsDown(MouseButton.Left));
        Assert.Equal(0, Input.ScrollDelta);
        Assert.False(Input.IsDown(Buttons.A));
        Assert.Equal(0f, Input.GetGamepadAxis(GamepadAxis.LeftStickX));

        // Modal calls are no-ops, not throws.
        Input.PushContext("Menu");
        Input.PopContext();
        Input.PopContext();
    }

    [Fact]
    public void ActionQueriesDelegateToTheRegisteredSession()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        manager.Update();

        Assert.True(Input.IsDown("Jump"));
        Assert.True(Input.IsDown("jump"));
        Assert.True(Input.WasPressed("Jump"));
        Assert.False(Input.WasReleased("Jump"));
        Assert.True(Input.IsDown(Keys.Space));
        Assert.True(Input.WasPressed(Keys.Space));

        manager.Update();
        Assert.True(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));
        Assert.False(Input.WasPressed(Keys.Space));

        source.KeyboardState = new KeyboardState();
        manager.Update();

        Assert.False(Input.IsDown("Jump"));
        Assert.True(Input.WasReleased("Jump"));
        Assert.True(Input.WasReleased(Keys.Space));
        Assert.Equal(0f, Input.GetAxis("Jump"));
    }

    [Fact]
    public void GetAxisAndRawFlowThroughTheFacade()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.D);
        manager.Update();

        Assert.Equal(1f, Input.GetAxis("Horizontal"));
        Assert.Equal(1f, Input.GetAxisRaw("Horizontal"));

        source.KeyboardState = new KeyboardState(Keys.A);
        manager.Update();

        Assert.Equal(-1f, Input.GetAxis("Horizontal"));
        Assert.Equal(-1f, Input.GetAxisRaw("Horizontal"));

        source.KeyboardState = new KeyboardState(Keys.A, Keys.D);
        manager.Update();

        Assert.Equal(0f, Input.GetAxis("Horizontal"));
    }

    [Fact]
    public void RawGamepadAxisReadsAreUnfilteredByActionDeadzones()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.GamepadState = new GamePadState(
            new GamePadThumbSticks(new Vector2(0.5f, -0.25f), Vector2.Zero),
            new GamePadTriggers(0.75f, 0f),
            new GamePadButtons(),
            new GamePadDPad());
        manager.Update();

        Assert.Equal(0.5f, Input.GetGamepadAxis(GamepadAxis.LeftStickX), 3);
        Assert.Equal(-0.25f, Input.GetGamepadAxis(GamepadAxis.LeftStickY), 3);
        Assert.Equal(0.75f, Input.GetGamepadAxis(GamepadAxis.TriggerLeft), 3);
        Assert.Equal(0f, Input.GetGamepadAxis(GamepadAxis.TriggerRight));
    }

    [Fact]
    public void RawMouseButtonEdgesFlowThroughTheFacade()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.IsLeftButtonDown = true;
        manager.Update();

        Assert.True(Input.IsDown(MouseButton.Left));
        Assert.True(Input.WasPressed(MouseButton.Left));

        source.IsRightButtonDown = true;
        manager.Update();

        Assert.True(Input.IsDown(MouseButton.Left));
        Assert.False(Input.WasPressed(MouseButton.Left));
        Assert.True(Input.IsDown(MouseButton.Right));

        source.IsLeftButtonDown = false;
        source.IsRightButtonDown = false;
        manager.Update();

        Assert.True(Input.WasReleased(MouseButton.Left));
        Assert.True(Input.WasReleased(MouseButton.Right));
    }

    [Fact]
    public void ScrollDeltaFlowsThroughFacadeAndResetsPerFrame()
    {
        Input.ClearRegistration();
        var source = new NullInputSource();
        var manager = new InputManager(source);
        Input.Register(manager);

        manager.Update();
        Assert.Equal(0, Input.ScrollDelta);

        source.ScrollWheelValue = 120;
        manager.Update();
        Assert.Equal(120, Input.ScrollDelta);

        manager.Update();
        Assert.Equal(0, Input.ScrollDelta);

        source.ScrollWheelValue = 0;
        manager.Update();
        Assert.Equal(-120, Input.ScrollDelta);

        source.HasFocus = false;
        source.ScrollWheelValue = 240;
        manager.Update();
        Assert.Equal(0, Input.ScrollDelta);
    }

    [Fact]
    public void RawGamepadButtonEdgesFlowThroughTheFacade()
    {
        var (manager, source) = RegisterFacade(FacadeMap());
        source.GamepadState = PadWithA();
        manager.Update();

        Assert.True(Input.IsDown(Buttons.A));
        Assert.True(Input.WasPressed(Buttons.A));

        manager.Update();
        Assert.False(Input.WasPressed(Buttons.A));
    }

    [Fact]
    public void FocusLossSuppressesFacadeQueriesLikeTheActionPath()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        manager.Update();

        Assert.True(Input.WasPressed("Jump"));

        source.HasFocus = false;
        manager.Update();

        Assert.False(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));
        Assert.False(Input.WasReleased("Jump"));
        Assert.False(Input.IsDown(Keys.Space));
        Assert.Equal(0f, Input.GetAxis("Horizontal"));

        // Regain with the key still held: re-baseline, no fresh press edge.
        source.HasFocus = true;
        manager.Update();

        Assert.True(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));
        Assert.False(Input.WasPressed(Keys.Space));

        source.KeyboardState = new KeyboardState();
        manager.Update();

        Assert.True(Input.WasReleased("Jump"));
    }

    [Fact]
    public void PushContextDisablesUnlistedActionsWithoutEdges()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        manager.Update();
        Assert.True(Input.WasPressed("Jump"));

        Input.PushContext("MenuOpen", "Menu");
        Assert.False(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));

        manager.Update();
        Assert.False(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));
        Assert.False(Input.WasReleased("Jump"));

        // Popping with the key held the whole time: re-baselined, no fresh press.
        Input.PopContext();
        Assert.True(Input.IsDown("Jump"));
        Assert.False(Input.WasPressed("Jump"));
        Assert.False(Input.WasPressed(Keys.Space));
    }

    [Fact]
    public void EmptyContextDisablesEveryAction()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.Space, Keys.Escape);
        manager.Update();

        Input.PushContext("Loading");
        Assert.False(Input.IsDown("Jump"));
        Assert.False(Input.IsDown("Menu"));

        manager.Update();
        Assert.False(Input.IsDown("Jump"));
    }

    [Fact]
    public void NestedContextsIntersectAndUnbalancedPopsAreSafe()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.Space, Keys.Escape);
        manager.Update();

        Input.PushContext("Outer", "Jump", "Menu");
        Input.PushContext("Inner", "Menu");

        Assert.False(Input.IsDown("Jump"));
        Assert.True(Input.IsDown("Menu"));

        Input.PopContext();
        Assert.True(Input.IsDown("Jump"));

        Input.PopContext();
        Input.PopContext(); // Unbalanced: no-op, actions stay enabled.
        Assert.True(Input.IsDown("Jump"));
    }

    [Fact]
    public void RebindActionAppliesLiveAndPersistsToTheProfile()
    {
        var root = CreateTempProjectRoot();
        try
        {
            var (manager, source) = RegisterFacade(FacadeMap());
            manager.OverridesProfilePath = InputActionOverrides.GetProfilePath(root);

            Assert.True(Input.RebindAction("Jump", InputBinding.Key(Keys.E)));
            Assert.False(Input.IsDown("Jump"));

            source.KeyboardState = new KeyboardState(Keys.E);
            manager.Update();

            Assert.True(Input.IsDown("Jump"));
            Assert.True(Input.WasPressed("Jump"));

            var profilePath = InputActionOverrides.GetProfilePath(root);
            Assert.True(File.Exists(profilePath));
            var profile = InputActionOverrides.Load(profilePath);
            var entry = profile.Actions.Single();
            Assert.Equal("Jump", entry.Name);
            var binding = Assert.Single(entry.Bindings);
            Assert.Equal(InputDevice.Keyboard, binding.Device);
            Assert.Equal("E", binding.Code);

            Assert.False(Input.RebindAction("Missing", InputBinding.Key(Keys.Q)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void RebindActionWithoutProfilePathAppliesLiveOnly()
    {
        var (manager, source) = RegisterFacade(FacadeMap());
        manager.OverridesProfilePath = null;

        Assert.True(Input.RebindAction("Jump", InputBinding.Key(Keys.E)));
        source.KeyboardState = new KeyboardState(Keys.E);
        manager.Update();

        Assert.True(Input.IsDown("Jump"));
    }

    [Fact]
    public void RebindingAHeldActionDoesNotFireSpuriousEdges()
    {
        var (manager, source) = RegisterFacade(FacadeMap());

        source.KeyboardState = new KeyboardState(Keys.Space);
        manager.Update();
        Assert.True(Input.WasPressed("Jump"));

        Assert.True(Input.RebindAction("Jump", InputBinding.Key(Keys.E)));

        manager.Update();
        Assert.False(Input.IsDown("Jump"));
        Assert.False(Input.WasReleased("Jump"));
        Assert.False(Input.WasPressed("Jump"));
    }

    [Fact]
    public void RegistrationLifecycleTracksTheNewestSession()
    {
        Input.ClearRegistration();
        var first = new InputManager(new NullInputSource());
        var second = new InputManager(new NullInputSource());

        Input.Register(first);
        Assert.Same(first, Input.Current);

        Input.Register(second);
        Assert.Same(second, Input.Current);

        // A stale session disposing must not drop the newer registration.
        Assert.False(Input.Unregister(first));
        Assert.Same(second, Input.Current);

        Assert.True(Input.Unregister(second));
        Assert.Null(Input.Current);
    }

    private static string CreateTempProjectRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "t2d-input-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Temp cleanup is best-effort.
        }
    }
}
