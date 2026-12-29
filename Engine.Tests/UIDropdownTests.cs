using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// SpriteFont dropdown and scrollbar behavior: serialized defaults/round-trip,
/// open/close/selection through pointer and focus input, popup hit-testing,
/// horizontal scroll bounds/offsets, draggable scrollbar thumbs and the
/// optional UIScrollbarComponent configuration.
/// </summary>
public sealed class UIDropdownTests
{
    private sealed class TestSink : global::Engine.Core.ECS.GameComponent
    {
        public int ChangedCalls;
        public int OpenedCalls;
        public int ClosedCalls;
        public int CanvasCancelCalls;

        public void OnChanged() => ChangedCalls++;
        public void OnOpened() => OpenedCalls++;
        public void OnClosed() => ClosedCalls++;
        public void OnCanvasCancel() => CanvasCancelCalls++;
    }

    private sealed class TestElement : UIElementComponent { }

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
        Vector2 mouse, bool leftDown, Keys[]? keys = null, int scrollWheel = 0)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        source.KeyboardState = keys is { Length: > 0 } ? new KeyboardState(keys) : new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, Buttons.None);
        source.ScrollWheelValue = scrollWheel;
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    private static (GameObject Go, T Component) SpawnWidget<T>(GameScene scene, GameObject parentNode, string name,
        float x, float y, float sizeX, float sizeY) where T : UIElementComponent, new()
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

    private static (GameObject Go, UIDropdownComponent Dropdown) SpawnDropdown(GameScene scene, GameObject canvasGo,
        float x = 100f, float y = 100f, float width = 200f, float height = 40f)
    {
        var (go, dropdown) = SpawnWidget<UIDropdownComponent>(scene, canvasGo, "Dropdown", x, y, width, height);
        dropdown.Options = new List<string> { "Alpha", "Beta", "Gamma" };
        dropdown.Placeholder = "Choose...";
        dropdown.OptionHeight = 30f;
        return (go, dropdown);
    }

    // --- dropdown ------------------------------------------------------------

    [Fact]
    public void DropdownDefaultsAreInertAndSerializable()
    {
        var component = new UIDropdownComponent();
        Assert.True(component.RaycastTarget);
        Assert.True(component.IsFocusable);
        Assert.False(component.IsOpen);
        Assert.Equal(-1, component.SelectedIndex);
        Assert.Equal("", component.Value);
        Assert.Empty(component.Options);

        // No options authored: opening is a no-op (inert).
        component.Open();
        Assert.False(component.IsOpen);

        component.Placeholder = "Pick one";
        Assert.Equal("Pick one", component.Text);

        var source = new UIDropdownComponent
        {
            Options = new List<string> { "One", "Two" },
            SelectedIndex = 1,
            Placeholder = "Pick",
            IsFocusable = false,
            OptionHeight = 18f,
        };
        source.SetSelectedValue("Two");
        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new UIDropdownComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal(new[] { "One", "Two" }, restored.Options);
        Assert.Equal(1, restored.SelectedIndex);
        Assert.Equal("Two", restored.Value);
        Assert.Equal("Two", restored.Text);
        Assert.Equal("Pick", restored.Placeholder);
        Assert.False(restored.IsFocusable);
        Assert.Equal(18f, restored.OptionHeight);
        Assert.False(restored.IsOpen);
    }

    [Fact]
    public void DropdownSelectionUpdatesValueTextAndFiresOncePerChange()
    {
        var dropdown = new UIDropdownComponent
        {
            Options = new List<string> { "A", "B", "C" },
            Placeholder = "none",
        };
        var (scene, _, _, _) = CreateScene();
        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();
        dropdown.ValueChanged = new GameEvent
        {
            TargetGameObject = sinkGo,
            TargetComponentTypeName = "TestSink",
            MethodName = "OnChanged",
        };

        Assert.Equal("none", dropdown.Text);
        Assert.Equal("", dropdown.Value);

        dropdown.SelectedIndex = 1;
        Assert.Equal("B", dropdown.Value);
        Assert.Equal("B", dropdown.Text);
        Assert.Equal(1, sink.ChangedCalls);

        // Same selection again: no duplicate event.
        dropdown.SelectedIndex = 1;
        Assert.Equal(1, sink.ChangedCalls);

        // Value-based selection resolves the index.
        dropdown.Value = "C";
        Assert.Equal(2, dropdown.SelectedIndex);
        Assert.Equal(2, sink.ChangedCalls);

        // Unknown value clears selection back to the placeholder.
        dropdown.Value = "missing";
        Assert.Equal(-1, dropdown.SelectedIndex);
        Assert.Equal("", dropdown.Value);
        Assert.Equal("none", dropdown.Text);
        Assert.Equal(3, sink.ChangedCalls);

        // Invalid index also clears.
        dropdown.SelectedIndex = 99;
        Assert.Equal(-1, dropdown.SelectedIndex);
    }

    [Fact]
    public void DropdownClickHeaderOpensClickOptionSelectsAndCloses()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, dropdown) = SpawnDropdown(scene, canvas.gameObject);
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();
        dropdown.Opened = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnOpened" };
        dropdown.Closed = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnClosed" };
        dropdown.ValueChanged = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnChanged" };

        // Press the header: opens.
        Tick(scene, source, session, new Vector2(120f, 110f), true);
        Assert.True(dropdown.IsOpen);
        Assert.Equal(1, sink.OpenedCalls);
        Tick(scene, source, session, new Vector2(120f, 110f), false);

        // Popup rows start at header bottom (y = 140), 30px tall.
        // Row 1 ("Beta") spans y 170..200.
        Tick(scene, source, session, new Vector2(120f, 185f), true);
        Assert.False(dropdown.IsOpen);
        Assert.Equal(1, dropdown.SelectedIndex);
        Assert.Equal("Beta", dropdown.Value);
        Assert.Equal("Beta", dropdown.Text);
        Assert.Equal(1, sink.ChangedCalls);
        Assert.Equal(1, sink.ClosedCalls);
        Tick(scene, source, session, new Vector2(120f, 185f), false);

        // Reopen and click outside: closes without changing selection.
        Tick(scene, source, session, new Vector2(120f, 110f), true);
        Assert.True(dropdown.IsOpen);
        Tick(scene, source, session, new Vector2(120f, 110f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), true);
        Assert.False(dropdown.IsOpen);
        Assert.Equal("Beta", dropdown.Value);
        Assert.Equal(1, sink.ChangedCalls);
    }

    [Fact]
    public void DropdownFocusKeyboardOpensHighlightsSelectsAndCloses()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, dropdown) = SpawnDropdown(scene, canvas.gameObject);
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();
        canvas.Cancelled = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnCanvasCancel" };
        dropdown.ValueChanged = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnChanged" };

        // Tab enters focus on the dropdown; Enter opens.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(dropdown, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.True(dropdown.IsOpen);

        // Down moves highlight (0 -> 1) without changing selection yet.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Equal(1, dropdown.HighlightedIndex);
        Assert.Equal(-1, dropdown.SelectedIndex);

        // Enter commits the highlighted option and closes.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.False(dropdown.IsOpen);
        Assert.Equal(1, dropdown.SelectedIndex);
        Assert.Equal("Beta", dropdown.Value);
        Assert.Equal(1, sink.ChangedCalls);

        // Closed arrow steps selection directly.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Equal(2, dropdown.SelectedIndex);
        Assert.Equal("Gamma", dropdown.Value);

        // Open then Escape closes without firing canvas cancel.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.True(dropdown.IsOpen);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Escape });
        Assert.False(dropdown.IsOpen);
        Assert.Equal(0, sink.CanvasCancelCalls);

        // Release Escape, then a fresh Edge on the closed dropdown falls
        // through to the canvas cancel event.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Escape });
        Assert.Equal(1, sink.CanvasCancelCalls);
    }

    [Fact]
    public void DropdownPopupHitTestMatchesRowLayout()
    {
        var dropdown = new UIDropdownComponent
        {
            Options = new List<string> { "A", "B", "C" },
            OptionHeight = 20f,
        };
        dropdown.Open();

        var topLeft = new Vector2(10f, 10f);
        var size = new Vector2(100f, 30f); // popup starts at y=40

        Assert.False(dropdown.TryHitTestOption(new Vector2(20f, 20f), topLeft, size, 20f, out _)); // header
        Assert.True(dropdown.TryHitTestOption(new Vector2(20f, 45f), topLeft, size, 20f, out var index0));
        Assert.Equal(0, index0);
        Assert.True(dropdown.TryHitTestOption(new Vector2(20f, 85f), topLeft, size, 20f, out var index2));
        Assert.Equal(2, index2);
        Assert.False(dropdown.TryHitTestOption(new Vector2(20f, 105f), topLeft, size, 20f, out _));
        Assert.False(dropdown.TryHitTestOption(new Vector2(150f, 45f), topLeft, size, 20f, out _));

        dropdown.Close();
        Assert.False(dropdown.TryHitTestOption(new Vector2(20f, 45f), topLeft, size, 20f, out _));
    }

    // --- scrollbar / horizontal scroll --------------------------------------

    [Fact]
    public void ScrollViewHorizontalBoundsOffsetAndWheel()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 400f, 10f, 64f, 64f);
        canvas.ReloadChildren();

        Assert.False(scroll.HorizontalScrollEnabled);
        Assert.Equal(0f, scroll.ScrollX);
        Assert.Equal(264f, scroll.MaxScrollX); // (400 + 64) - 200
        Assert.Equal(0f, scroll.MaxScroll);    // content 10..74 fits vertically

        scroll.ScrollToX(10000f);
        Assert.Equal(264f, scroll.ScrollX);
        scroll.ScrollByX(-1000f);
        Assert.Equal(0f, scroll.ScrollX);
        scroll.ScrollTo(120f, 0f);
        Assert.Equal(120f, scroll.ScrollX);

        var layout = UICanvasScreenLayout.Legacy(new Rectangle(0, 0, 400, 300));
        Assert.Equal(new Vector2(120f, 0f), UIScrollViewComponent.GetContentOffset(scroll, layout));

        // Horizontal wheel requires the opt-in flag.
        scroll.ScrollToX(100f);
        Tick(scene, source, session, new Vector2(50f, 50f), false, scrollWheel: 240);
        Assert.Equal(100f, scroll.ScrollX);

        scroll.HorizontalScrollEnabled = true;
        scroll.WheelScrollAmount = 0.5f;
        // Previous wheel value was 240; 0 makes a negative delta (scroll right).
        Tick(scene, source, session, new Vector2(50f, 50f), false, scrollWheel: 0);
        Assert.Equal(220f, scroll.ScrollX);

        // Shift+wheel scrolls horizontally even when vertical overflow exists.
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Tall", 10f, 400f, 64f, 64f);
        Assert.True(scroll.MaxScroll > 0f);
        Tick(scene, source, session, new Vector2(50f, 50f), false, new[] { Keys.LeftShift }, scrollWheel: 120);
        Assert.Equal(160f, scroll.ScrollX);
    }

    [Fact]
    public void ScrollViewHorizontalHitTestFollowsScrolledContent()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        var (_, content) = SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 400f, 10f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.HorizontalScrollEnabled = true;

        // Content is scrolled out to the right; click inside viewport misses.
        Tick(scene, source, session, new Vector2(50f, 30f), true);
        Assert.False(content.isClicked);

        // Scroll right so content left edge lands at 150: click lands on it.
        scroll.ScrollToX(250f);
        Tick(scene, source, session, new Vector2(50f, 30f), false);
        Tick(scene, source, session, new Vector2(170f, 30f), true);
        Assert.True(content.isClicked);
    }

    [Fact]
    public void ScrollbarDefaultsAndComponentSerialization()
    {
        var bar = new UIScrollbarComponent();
        Assert.Equal(UIScrollbarOrientation.Vertical, bar.Orientation);
        Assert.Equal(4f, bar.Thickness);
        Assert.True(bar.Draggable);
        Assert.False(bar.ShowTrack);

        var source = new UIScrollbarComponent
        {
            Orientation = UIScrollbarOrientation.Both,
            Thickness = 12f,
            MinThumbSize = 20f,
            Draggable = false,
            ShowTrack = true,
            ThumbColor = new Vector3(10f, 20f, 30f),
        };
        var exported = ComponentSerializer.ExportComponent(source);
        var restored = new UIScrollbarComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal(UIScrollbarOrientation.Both, restored.Orientation);
        Assert.Equal(12f, restored.Thickness);
        Assert.Equal(20f, restored.MinThumbSize);
        Assert.False(restored.Draggable);
        Assert.True(restored.ShowTrack);
        Assert.Equal(new Vector3(10f, 20f, 30f), restored.ThumbColor);

        var view = new UIScrollViewComponent { HorizontalScrollEnabled = true, ShowHorizontalScrollbar = false };
        var viewExported = ComponentSerializer.ExportComponent(view);
        var viewRestored = new UIScrollViewComponent();
        ComponentSerializer.ImportComponent(viewRestored, viewExported);
        Assert.True(viewRestored.HorizontalScrollEnabled);
        Assert.False(viewRestored.ShowHorizontalScrollbar);
        Assert.Equal(0f, viewRestored.ScrollX);
        Assert.False(viewRestored.IsDraggingScrollbar);
    }

    [Fact]
    public void ScrollbarComponentConfiguresOrientationAndThickness()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (scrollGo, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 400f, 400f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.HorizontalScrollEnabled = true;

        var topLeft = Vector2.Zero;
        var size = new Vector2(200f, 100f);

        // Legacy defaults: vertical thumb uses ScrollbarWidth; horizontal opt-in shows too.
        Assert.True(scroll.TryGetVerticalThumbRect(topLeft, size, out var vLegacy));
        Assert.Equal(4, vLegacy.Width);
        Assert.True(scroll.TryGetHorizontalThumbRect(topLeft, size, out var hLegacy));
        Assert.Equal(4, hLegacy.Height);

        var bar = scrollGo.AddComponent<UIScrollbarComponent>();
        bar.Orientation = UIScrollbarOrientation.Vertical;
        bar.Thickness = 12f;

        Assert.True(scroll.TryGetVerticalThumbRect(topLeft, size, out var vConfigured));
        Assert.Equal(12, vConfigured.Width);
        Assert.False(scroll.TryGetHorizontalThumbRect(topLeft, size, out _));

        bar.Orientation = UIScrollbarOrientation.Both;
        Assert.True(scroll.TryGetHorizontalThumbRect(topLeft, size, out var hConfigured));
        Assert.Equal(12, hConfigured.Height);

        // Disabled config falls back to legacy behavior.
        bar.isEnabled = false;
        Assert.True(scroll.TryGetVerticalThumbRect(topLeft, size, out var vFallback));
        Assert.Equal(4, vFallback.Width);
    }

    [Fact]
    public void ScrollbarThumbDragScrollsVerticallyAndHorizontally()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 400f, 400f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.ScrollbarWidth = 12f;
        scroll.HorizontalScrollEnabled = true;

        Assert.Equal(364f, scroll.MaxScroll);
        Assert.Equal(264f, scroll.MaxScrollX);

        // Vertical drag: press on the top thumb at x=195, drag to the bottom.
        Tick(scene, source, session, new Vector2(195f, 5f), true);
        Assert.True(scroll.IsDraggingScrollbar);
        Tick(scene, source, session, new Vector2(195f, 100f), true);
        Assert.Equal(364f, scroll.ScrollY);
        Tick(scene, source, session, new Vector2(195f, 100f), false);
        Assert.False(scroll.IsDraggingScrollbar);

        // Release froze the value.
        Tick(scene, source, session, new Vector2(10f, 10f), false);
        Assert.Equal(364f, scroll.ScrollY);

        // Vertical drag back up to the top (bottom 12px is the horizontal bar,
        // so the vertical thumb lives in y 0..88).
        Tick(scene, source, session, new Vector2(195f, 80f), true);
        Assert.True(scroll.IsDraggingScrollbar);
        Tick(scene, source, session, new Vector2(195f, 0f), true);
        Assert.Equal(0f, scroll.ScrollY);
        Tick(scene, source, session, new Vector2(195f, 0f), false);

        // Horizontal drag along the bottom track (y=95, thumb starts at x=0).
        scroll.ScrollToX(0f);
        Tick(scene, source, session, new Vector2(5f, 95f), true);
        Assert.True(scroll.IsDraggingScrollbar);
        Tick(scene, source, session, new Vector2(190f, 95f), true);
        Assert.Equal(264f, scroll.ScrollX);
        Tick(scene, source, session, new Vector2(190f, 95f), false);
        Assert.False(scroll.IsDraggingScrollbar);
    }

    [Fact]
    public void ScrollbarTrackClickJumpsThumbAndNonDraggableIgnores()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (go, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 10f, 400f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.ScrollbarWidth = 12f;

        // Click near the bottom of the track (not on the small top thumb):
        // jumps the scroll position toward the end.
        Tick(scene, source, session, new Vector2(195f, 95f), true);
        Assert.True(scroll.IsDraggingScrollbar);
        Assert.True(scroll.ScrollY > 0f);
        Tick(scene, source, session, new Vector2(195f, 95f), false);
        Assert.False(scroll.IsDraggingScrollbar);

        // Non-draggable scrollbar: press does not start a drag.
        var bar = go.AddComponent<UIScrollbarComponent>();
        bar.Draggable = false;
        float before = scroll.ScrollY;
        Tick(scene, source, session, new Vector2(195f, 5f), true);
        Assert.False(scroll.IsDraggingScrollbar);
        Assert.Equal(before, scroll.ScrollY);
        Tick(scene, source, session, new Vector2(195f, 95f), true);
        Assert.Equal(before, scroll.ScrollY);
    }
}
