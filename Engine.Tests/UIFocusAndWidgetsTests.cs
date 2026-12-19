using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// Doc 35 sec. 3.4/3.5: focus navigation (directional + Tab-ordered, through
/// the existing action-map facilities with keyboard/gamepad fallbacks,
/// mouse-to-focus sync, Submit activating the focused button, the canvas
/// Cancel event, and the opt-in invariance), and the standard widgets'
/// value semantics (progress fill math, slider clamp/step/keyboard/drag,
/// toggle click/submit, scroll view bounds, wheel and hit-test offsets).
/// The render pass cannot run headless (SpriteBatch/GPU), so its side is
/// pinned through the pure helpers it routes through.
/// </summary>
public sealed class UIFocusAndWidgetsTests
{
    private sealed class TestElement : UIElementComponent { }

    /// <summary>GameEvent receiver standing in for a scene script wired in YAML.</summary>
    private sealed class TestEventSink : global::Engine.Core.ECS.GameComponent
    {
        public int ClickCalls;
        public int ReleaseCalls;
        public int CancelCalls;
        public int ValueChanges;
        public int ToggledCalls;

        public void OnUiClick() => ClickCalls++;
        public void OnUiRelease() => ReleaseCalls++;
        public void OnUiCancel() => CancelCalls++;
        public void OnSliderValueChanged() => ValueChanges++;
        public void OnToggleChanged() => ToggledCalls++;
    }

    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, NullInputSource Source, SessionGlobals Session, UICanvasComponent Canvas) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        return (scene, source, session, canvas);
    }

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session,
        Vector2 mouse, bool leftDown, Keys[]? keys = null, Buttons padButtons = Buttons.None, int scrollWheel = 0)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        source.KeyboardState = keys is { Length: > 0 } ? new KeyboardState(keys) : new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, padButtons);
        source.ScrollWheelValue = scrollWheel;
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    private static (GameObject Go, ButtonComponent Button) SpawnButton(GameScene scene, GameObject parentNode, string name, float x, float y)
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parentNode);
        var button = go.AddComponent<ButtonComponent>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, button);
    }

    private static (GameObject Go, T Component) SpawnWidget<T>(GameScene scene, GameObject parentNode, string name, float x, float y, float sizeX, float sizeY)
        where T : UIElementComponent, new()
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parentNode);
        var component = go.AddComponent<T>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = sizeX;
        transform.SizeY = sizeY;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, component);
    }

    private static (GameObject Go, TestEventSink Sink) SpawnSink(GameScene scene)
    {
        var go = scene.Spawn("Sink", 0f, 0f);
        return (go, go.AddComponent<TestEventSink>());
    }

    // --- §3.4: directional focus navigation ----------------------------------

    [Fact]
    public void DirectionalDownEntersFocusAndSkipsHiddenThenDisabled()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        var (_, b3) = SpawnButton(scene, canvas.gameObject, "B3", 100f, 300f);
        canvas.ReloadChildren();

        // First edge enters focus at the first focusable element (draw order).
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);

        // Hidden middle: the next Down must skip it.
        b2.IsActive = false;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b3, canvas.FocusedElement);

        // Disabled focused element: focus clears, the next Down re-enters at b1.
        b3.isEnabled = false;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);
    }

    [Fact]
    public void DirectionalLeftRightMovesBetweenSideBySideRects()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 300f, 100f);
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Right });
        Assert.Same(b2, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Left });
        Assert.Same(b1, canvas.FocusedElement);
    }

    [Fact]
    public void GamepadDpadFallbackNavigates()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(400f, 300f), false, padButtons: Buttons.DPadDown);
        Assert.Same(b1, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, padButtons: Buttons.DPadDown);
        Assert.Same(b2, canvas.FocusedElement);
    }

    [Fact]
    public void AuthoredActionMapActionOwnsNavigationAndSubmit()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        b1.Clicked = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiClick" };
        b1.Released = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiRelease" };

        // An authored action map fully owns the UI inputs it names.
        session.InputManager.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Button("NavigateDown", InputBinding.Pad(Buttons.DPadDown)),
            InputActionBinding.Button("Submit", InputBinding.Key(Keys.Enter)),
        }));

        Tick(scene, source, session, new Vector2(400f, 300f), false, padButtons: Buttons.DPadDown);
        Assert.Same(b1, canvas.FocusedElement);

        // Enter here goes through the authored Submit action (no double-pulse
        // from the fallback, which is suppressed when the action exists).
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.Equal(1, sink.ClickCalls);
        Assert.Same(b1, canvas.FocusedElement);

        // The pulse frame closes with Released, like a real click.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(1, sink.ReleaseCalls);
    }

    [Fact]
    public void OrderedTabCyclesForwardAndShiftTabBackward()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        var (_, b3) = SpawnButton(scene, canvas.gameObject, "B3", 100f, 300f);
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(b1, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(b2, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(b3, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(b1, canvas.FocusedElement); // wraps

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab, Keys.LeftShift });
        Assert.Same(b3, canvas.FocusedElement);
    }

    [Fact]
    public void GenericElementBecomesFocusableThroughFocusTargetMarker()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var elementGo = scene.Spawn("Element", 100f, 100f);
        elementGo.SetParent(canvas.gameObject);
        var element = elementGo.AddComponent<TestElement>();
        elementGo.AddComponent<UIFocusTargetComponent>();
        var elementTransform = elementGo.GetComponent<TransformComponent>()!;
        elementTransform.SizeX = 64f;
        elementTransform.SizeY = 64f;
        elementTransform.ScaleX = 1f;
        elementTransform.ScaleY = 1f;
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(element, canvas.FocusedElement);
    }

    [Fact]
    public void NonFocusableElementIsSkipped()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        b1.IsFocusable = false;
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(b2, canvas.FocusedElement);
    }

    [Fact]
    public void SubmitActivatesFocusedButton()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        b1.Clicked = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiClick" };
        b1.Released = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiRelease" };

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.Equal(1, sink.ClickCalls);

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(1, sink.ReleaseCalls);
    }

    [Fact]
    public void CancelRaisesCanvasCancelledEventOncePerEdge()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        canvas.Cancelled = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiCancel" };

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Escape });
        Assert.Equal(1, sink.CancelCalls);

        // Holding the key across frames fires no further edges.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Escape });
        Assert.Equal(1, sink.CancelCalls);
    }

    [Fact]
    public void MouseHoverMovesFocusToHoveredFocusable()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        canvas.ReloadChildren();

        // Keyboard focus first…
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);

        // …then hovering b2 moves focus to it.
        Tick(scene, source, session, new Vector2(120f, 220f), false);
        Assert.Same(b2, canvas.FocusedElement);
        Assert.True(b2.isHovered);
    }

    [Fact]
    public void FocusNavigationOptInLeavesScenesUnchanged()
    {
        // No FocusNavigationEnabled: arrows, Tab, Enter and Escape are inert —
        // existing scenes' hover/click behavior is untouched.
        var (scene, source, session, canvas) = CreateScene();
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        canvas.Cancelled = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiCancel" };

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Null(canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Null(canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Escape });
        Assert.Equal(0, sink.CancelCalls);

        // Click still works exactly as before.
        Tick(scene, source, session, new Vector2(120f, 120f), true, new[] { Keys.Down });
        Assert.True(b1.isClicked);
        Assert.Null(canvas.FocusedElement);
    }

    // --- §3.5: standard widgets ----------------------------------------------

    [Fact]
    public void ProgressBarFillMathPerDirection()
    {
        // LeftToRight: grows from the left edge.
        UIProgressBarMath.ComputeFillRect(new Vector2(10f, 20f), new Vector2(100f, 50f), 0.25f,
            UIFillDirection.LeftToRight, out var topLeft, out var size);
        Assert.Equal(new Vector2(10f, 20f), topLeft);
        Assert.Equal(new Vector2(25f, 50f), size);

        // RightToLeft: grows from the right edge.
        UIProgressBarMath.ComputeFillRect(new Vector2(10f, 20f), new Vector2(100f, 50f), 0.25f,
            UIFillDirection.RightToLeft, out topLeft, out size);
        Assert.Equal(new Vector2(85f, 20f), topLeft);
        Assert.Equal(new Vector2(25f, 50f), size);

        // TopToBottom / BottomToTop.
        UIProgressBarMath.ComputeFillRect(new Vector2(10f, 20f), new Vector2(100f, 50f), 0.25f,
            UIFillDirection.TopToBottom, out topLeft, out size);
        Assert.Equal(new Vector2(10f, 20f), topLeft);
        Assert.Equal(new Vector2(100f, 12.5f), size);

        UIProgressBarMath.ComputeFillRect(new Vector2(10f, 20f), new Vector2(100f, 50f), 0.25f,
            UIFillDirection.BottomToTop, out topLeft, out size);
        Assert.Equal(new Vector2(10f, 57.5f), topLeft);
        Assert.Equal(new Vector2(100f, 12.5f), size);

        // Full and empty extremes.
        UIProgressBarMath.ComputeFillRect(new Vector2(0f, 0f), new Vector2(100f, 50f), 1f,
            UIFillDirection.LeftToRight, out _, out size);
        Assert.Equal(new Vector2(100f, 50f), size);
        UIProgressBarMath.ComputeFillRect(new Vector2(0f, 0f), new Vector2(100f, 50f), 0f,
            UIFillDirection.LeftToRight, out _, out size);
        Assert.Equal(new Vector2(0f, 50f), size);
    }

    [Fact]
    public void ProgressBarFractionClampsAndValueClamps()
    {
        var (scene, _, _, _) = CreateScene();
        var (_, progress) = SpawnWidget<UIProgressBarComponent>(scene, scene.Spawn("Root", 0f, 0f), "P", 0f, 0f, 100f, 32f);
        progress.Min = 0f;
        progress.Max = 100f;

        progress.Value = 150f;
        Assert.Equal(100f, progress.Value);
        Assert.Equal(1f, progress.Fraction);

        progress.Value = -50f;
        Assert.Equal(0f, progress.Value);
        Assert.Equal(0f, progress.Fraction);

        progress.Value = 25f;
        Assert.Equal(0.25f, progress.Fraction);

        // Degenerate range is empty.
        progress.Min = 5f;
        progress.Max = 5f;
        Assert.Equal(0f, progress.Fraction);
    }

    [Fact]
    public void SliderClampsSnapsAndFiresValueChangedOncePerChange()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, slider) = SpawnWidget<UISliderComponent>(scene, canvas.gameObject, "S", 100f, 100f, 100f, 32f);
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        slider.ValueChanged = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnSliderValueChanged" };

        slider.Min = 0f;
        slider.Max = 100f;
        slider.Step = 10f;

        slider.SetValue(95f); // snaps to the step grid
        Assert.Equal(100f, slider.Value);
        Assert.Equal(1, sink.ValueChanges);

        slider.SetValue(100f); // no change, no event
        Assert.Equal(1, sink.ValueChanges);

        slider.SetValue(-10f);
        Assert.Equal(0f, slider.Value);
        Assert.Equal(2, sink.ValueChanges);

        slider.SetValue(50f);
        Assert.Equal(50f, slider.Value);
        Assert.Equal(0.5f, slider.Fraction);
        Assert.Equal(3, sink.ValueChanges);
    }

    [Fact]
    public void FocusedSliderKeyboardAdjustConsumesItsAxis()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, above) = SpawnButton(scene, canvas.gameObject, "Above", 100f, 0f);
        var (_, slider) = SpawnWidget<UISliderComponent>(scene, canvas.gameObject, "S", 100f, 100f, 100f, 32f);
        slider.Min = 0f;
        slider.Max = 100f;
        slider.Step = 10f;
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        slider.ValueChanged = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnSliderValueChanged" };

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(above, canvas.FocusedElement);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(slider, canvas.FocusedElement);

        // Right/Left step along the horizontal fill axis; Up/Down still navigate.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Right });
        Assert.Equal(10f, slider.Value);
        Assert.Equal(1, sink.ValueChanges);
        Assert.Same(slider, canvas.FocusedElement); // the edge was consumed

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Left });
        Assert.Equal(0f, slider.Value);
        Assert.Equal(2, sink.ValueChanges);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Up });
        Assert.Equal(0f, slider.Value); // vertical axis is not the slider's
        Assert.Equal(2, sink.ValueChanges);
        Assert.Same(above, canvas.FocusedElement); // Up navigated instead
    }

    [Fact]
    public void SliderDragMapsPointerToValue()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, slider) = SpawnWidget<UISliderComponent>(scene, canvas.gameObject, "S", 100f, 100f, 100f, 32f);
        slider.Min = 0f;
        slider.Max = 100f; // continuous (no step)
        canvas.ReloadChildren();

        // Press at the horizontal midpoint of the track (100..200).
        Tick(scene, source, session, new Vector2(150f, 110f), true);
        Assert.Equal(50f, slider.Value);

        // Drag toward the right end.
        Tick(scene, source, session, new Vector2(195f, 110f), true);
        Assert.Equal(95f, slider.Value);

        // Release stops the drag: the value freezes.
        Tick(scene, source, session, new Vector2(40f, 300f), false);
        Assert.Equal(95f, slider.Value);
    }

    [Fact]
    public void ToggleFlipsOnClickAndOnSubmit()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, toggle) = SpawnWidget<UIToggleComponent>(scene, canvas.gameObject, "T", 100f, 100f, 64f, 64f);
        canvas.ReloadChildren();
        var (sinkGo, sink) = SpawnSink(scene);
        toggle.Toggled = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnToggleChanged" };

        // Click flips once.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.True(toggle.Checked);
        Assert.Equal(1, sink.ToggledCalls);
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(1, sink.ToggledCalls);

        // Focus (hover is on the toggle — leave the pointer there and press Down
        // with the pointer parked off-element) then Submit flips again.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.False(toggle.Checked);
        Assert.Equal(2, sink.ToggledCalls);
    }

    [Fact]
    public void ScrollViewBoundsClampToContent()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        var (_, content) = SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 10f, 400f, 64f, 64f);
        canvas.ReloadChildren();

        // Content bottom (400+64=464) minus the 100px viewport.
        Assert.Equal(364f, scroll.MaxScroll);

        scroll.ScrollTo(10000f);
        Assert.Equal(364f, scroll.ScrollY);

        scroll.ScrollTo(-50f);
        Assert.Equal(0f, scroll.ScrollY);

        scroll.ScrollTo(200f);
        scroll.ScrollBy(-1000f);
        Assert.Equal(0f, scroll.ScrollY);

        scroll.ScrollBy(5000f);
        Assert.Equal(364f, scroll.ScrollY);
    }

    [Fact]
    public void ScrollViewWheelScrollsWhilePointerInside()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 10f, 400f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.WheelScrollAmount = 1f; // 120 wheel units = 120px per notch

        scroll.ScrollTo(200f);

        // Wheel up outside the viewport: nothing happens.
        Tick(scene, source, session, new Vector2(400f, 300f), false, scrollWheel: 120);
        Assert.Equal(200f, scroll.ScrollY);

        // Wheel up inside (delta 120): scroll up.
        Tick(scene, source, session, new Vector2(100f, 50f), false, scrollWheel: 240);
        Assert.Equal(80f, scroll.ScrollY);

        // Wheel down inside (delta -120): scroll back down.
        Tick(scene, source, session, new Vector2(100f, 50f), false, scrollWheel: 120);
        Assert.Equal(200f, scroll.ScrollY);

        // Wheel down hard: clamped at the content end.
        Tick(scene, source, session, new Vector2(100f, 50f), false, scrollWheel: -100000);
        Assert.Equal(364f, scroll.ScrollY);

        // Wheel up hard: clamped at the beginning.
        Tick(scene, source, session, new Vector2(100f, 50f), false, scrollWheel: 200000);
        Assert.Equal(0f, scroll.ScrollY);
    }

    [Fact]
    public void ScrollViewHitTestFollowsScrolledContent()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        var (_, content) = SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 10f, 400f, 64f, 64f);
        canvas.ReloadChildren();

        // Content scrolled out of the viewport: a press inside the viewport
        // does not click the content.
        Tick(scene, source, session, new Vector2(20f, 20f), true);
        Assert.False(content.isClicked);

        // Scrolled so the content is visible: the same press region now clicks it.
        scroll.ScrollTo(350f);
        Tick(scene, source, session, new Vector2(20f, 20f), false);
        Tick(scene, source, session, new Vector2(20f, 60f), true);
        Assert.True(content.isClicked);
    }

    [Fact]
    public void SpriteCropMathCutsSourceProportionally()
    {
        var transform = new TransformComponent { SizeX = 64f, SizeY = 64f, ScaleX = 1f, ScaleY = 1f };
        var layout = UICanvasScreenLayout.Legacy(new Rectangle(0, 0, 400, 300));

        // Element rect (10,50,64,64) against a viewport ending at y=100:
        // the visible slice is (10,50,64,50) → source cut to the top 50px.
        var result = UIScrollViewComponent.CropSpriteToClip(transform, new Vector2(10f, 50f), layout,
            new Rectangle(0, 0, 200, 100), null, 64, 64, out var position, out var source);

        Assert.Equal(UIScrollViewComponent.UISpriteCropResult.Cropped, result);
        Assert.Equal(new Vector2(10f, 50f), position);
        Assert.Equal(new Rectangle(0, 0, 64, 50), source);

        // Fully outside: skip the draw.
        result = UIScrollViewComponent.CropSpriteToClip(transform, new Vector2(10f, 300f), layout,
            new Rectangle(0, 0, 200, 100), null, 64, 64, out _, out _);
        Assert.Equal(UIScrollViewComponent.UISpriteCropResult.Skip, result);
    }
}
