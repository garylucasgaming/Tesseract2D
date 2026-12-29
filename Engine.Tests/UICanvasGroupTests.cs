using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Canvas groups (alpha / interactable / raycast blocking / ignore parent
/// groups) and toggle groups (mutual exclusion, AllowSwitchOff), including
/// serialization round-trips and pointer/focus integration.
/// </summary>
public sealed class UICanvasGroupTests
{
    private sealed class TestElement : UIElementComponent { }

    private sealed class TestEventSink : global::Engine.Core.ECS.GameComponent
    {
        public int ClickCalls;
        public int ToggledCalls;

        public void OnUiClick() => ClickCalls++;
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
        Vector2 mouse, bool leftDown, Keys[]? keys = null)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        source.KeyboardState = keys is { Length: > 0 } ? new KeyboardState(keys) : new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, Buttons.None);
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    private static (GameObject Go, T Component) SpawnWidget<T>(GameScene scene, GameObject parentNode, string name,
        float x, float y, float sizeX, float sizeY)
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

    private static void Click(GameScene scene, NullInputSource source, SessionGlobals session, Vector2 point)
    {
        Tick(scene, source, session, point, true);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
    }

    [Fact]
    public void CanvasGroupSerializesAllFlags()
    {
        var group = new UICanvasGroupComponent
        {
            Alpha = 0.5f,
            Interactable = false,
            BlocksRaycasts = false,
            IgnoreParentGroups = true
        };

        var exported = ComponentSerializer.ExportComponent(group);
        var restored = new UICanvasGroupComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal(0.5f, restored.Alpha);
        Assert.False(restored.Interactable);
        Assert.False(restored.BlocksRaycasts);
        Assert.True(restored.IgnoreParentGroups);
    }

    [Fact]
    public void ToggleGroupSerializesAllowSwitchOff()
    {
        var group = new UIToggleGroupComponent { AllowSwitchOff = true };
        var exported = ComponentSerializer.ExportComponent(group);
        var restored = new UIToggleGroupComponent();
        ComponentSerializer.ImportComponent(restored, exported);
        Assert.True(restored.AllowSwitchOff);

        var defaults = new UIToggleGroupComponent();
        Assert.False(defaults.AllowSwitchOff);
    }

    [Fact]
    public void CanvasGroupDefaultsAreInert()
    {
        var group = new UICanvasGroupComponent();
        Assert.Equal(1f, group.Alpha);
        Assert.True(group.Interactable);
        Assert.True(group.BlocksRaycasts);
        Assert.False(group.IgnoreParentGroups);

        var (scene, _, _, canvas) = CreateScene();
        var (_, element) = SpawnWidget<TestElement>(scene, canvas.gameObject, "E", 0f, 0f, 32f, 32f);

        Assert.Equal(1f, UICanvasGroupComponent.GetEffectiveAlpha(element));
        Assert.True(UICanvasGroupComponent.IsInteractable(element));
        Assert.True(UICanvasGroupComponent.AllowsRaycasts(element));
        Assert.True(UIElementVisibility.IsInteractive(element));
    }

    [Fact]
    public void CanvasGroupFoldsNestedAlphaInteractableAndRaycasts()
    {
        var (scene, _, _, canvas) = CreateScene();
        var outerGo = scene.Spawn("Outer", 0f, 0f);
        outerGo.SetParent(canvas.gameObject);
        var outer = outerGo.AddComponent<UICanvasGroupComponent>();
        outer.Alpha = 0.5f;
        outer.Interactable = false;
        outer.BlocksRaycasts = false;

        var innerGo = scene.Spawn("Inner", 0f, 0f);
        innerGo.SetParent(outerGo);
        var inner = innerGo.AddComponent<UICanvasGroupComponent>();
        inner.Alpha = 0.5f;

        var (_, element) = SpawnWidget<TestElement>(scene, innerGo, "E", 0f, 0f, 32f, 32f);

        Assert.Equal(0.25f, UICanvasGroupComponent.GetEffectiveAlpha(element), 4);
        Assert.False(UICanvasGroupComponent.IsInteractable(element));
        Assert.False(UICanvasGroupComponent.AllowsRaycasts(element));
        Assert.False(UIElementVisibility.IsInteractive(element));
        // Visibility (render inclusion) is unaffected by interactable/raycasts.
        Assert.True(UIElementVisibility.IsVisible(element));
    }

    [Fact]
    public void IgnoreParentGroupsCutsOffAncestorGroups()
    {
        var (scene, _, _, canvas) = CreateScene();
        var outerGo = scene.Spawn("Outer", 0f, 0f);
        outerGo.SetParent(canvas.gameObject);
        var outer = outerGo.AddComponent<UICanvasGroupComponent>();
        outer.Alpha = 0.5f;
        outer.Interactable = false;
        outer.BlocksRaycasts = false;

        var innerGo = scene.Spawn("Inner", 0f, 0f);
        innerGo.SetParent(outerGo);
        var inner = innerGo.AddComponent<UICanvasGroupComponent>();
        inner.Alpha = 0.25f;
        inner.IgnoreParentGroups = true;

        var (_, element) = SpawnWidget<TestElement>(scene, innerGo, "E", 0f, 0f, 32f, 32f);

        Assert.Equal(0.25f, UICanvasGroupComponent.GetEffectiveAlpha(element), 4);
        Assert.True(UICanvasGroupComponent.IsInteractable(element));
        Assert.True(UICanvasGroupComponent.AllowsRaycasts(element));
        Assert.True(UIElementVisibility.IsInteractive(element));
    }

    [Fact]
    public void ApplyAlphaScalesAllColorChannels()
    {
        var color = new Color(200, 100, 50, 255);
        var faded = UICanvasGroupComponent.ApplyAlpha(color, 0.5f);

        Assert.Equal((byte)100, faded.R);
        Assert.Equal((byte)50, faded.G);
        Assert.Equal((byte)25, faded.B);
        Assert.Equal((byte)128, faded.A);

        var discarded = UICanvasGroupComponent.ApplyAlpha(color, 0f);
        Assert.Equal(0, discarded.A);
        Assert.Equal((byte)200, UICanvasGroupComponent.ApplyAlpha(color, 1f).R);
    }

    [Fact]
    public void NonInteractableCanvasGroupBlocksClickAndFocus()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;

        var groupGo = scene.Spawn("Group", 0f, 0f);
        groupGo.SetParent(canvas.gameObject);
        var group = groupGo.AddComponent<UICanvasGroupComponent>();
        group.Interactable = false;

        var (_, toggle) = SpawnWidget<UIToggleComponent>(scene, groupGo, "T", 100f, 100f, 64f, 64f);
        canvas.ReloadChildren();

        Click(scene, source, session, new Vector2(120f, 120f));
        Assert.False(toggle.Checked);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Null(canvas.FocusedElement);
    }

    [Fact]
    public void BlocksRaycastsFalseSkipsPointerButAllowsUnderlyingElement()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;

        var (_, button) = SpawnWidget<ButtonComponent>(scene, canvas.gameObject, "Under", 100f, 100f, 64f, 64f);
        button.IsFocusable = false;
        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        button.Clicked = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiClick" };

        var groupGo = scene.Spawn("Group", 0f, 0f);
        groupGo.SetParent(canvas.gameObject);
        var group = groupGo.AddComponent<UICanvasGroupComponent>();
        group.BlocksRaycasts = false;

        var (_, toggle) = SpawnWidget<UIToggleComponent>(scene, groupGo, "T", 100f, 100f, 64f, 64f);
        canvas.ReloadChildren();

        Click(scene, source, session, new Vector2(120f, 120f));
        Assert.False(toggle.Checked);
        Assert.Equal(1, sink.ClickCalls);

        // Focus navigation still reaches the element (it is interactive and
        // merely raycast-transparent), unlike Interactable = false.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(toggle, canvas.FocusedElement);
    }

    [Fact]
    public void ToggleGroupKeepsOnlyOneCheckedToggle()
    {
        var (scene, source, session, canvas) = CreateScene();
        var groupGo = scene.Spawn("Group", 0f, 0f);
        groupGo.SetParent(canvas.gameObject);
        var group = groupGo.AddComponent<UIToggleGroupComponent>();

        var (_, t1) = SpawnWidget<UIToggleComponent>(scene, canvas.gameObject, "T1", 100f, 100f, 64f, 64f);
        var (_, t2) = SpawnWidget<UIToggleComponent>(scene, canvas.gameObject, "T2", 300f, 100f, 64f, 64f);
        t1.Group = group;
        t2.Group = group;
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        t1.Toggled = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnToggleChanged" };
        t2.Toggled = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnToggleChanged" };

        Click(scene, source, session, new Vector2(120f, 120f));
        Assert.True(t1.Checked);
        Assert.False(t2.Checked);
        Assert.Equal(1, sink.ToggledCalls);
        Assert.Same(t1, group.ActiveToggle);

        Click(scene, source, session, new Vector2(320f, 120f));
        Assert.False(t1.Checked);
        Assert.True(t2.Checked);
        Assert.Equal(3, sink.ToggledCalls); // t2 on + t1 off
        Assert.Same(t2, group.ActiveToggle);

        // AllowSwitchOff = false: clicking the checked toggle leaves it on.
        Click(scene, source, session, new Vector2(320f, 120f));
        Assert.True(t2.Checked);
        Assert.Equal(3, sink.ToggledCalls);

        // AllowSwitchOff = true: the active toggle can now be switched off.
        group.AllowSwitchOff = true;
        Click(scene, source, session, new Vector2(320f, 120f));
        Assert.False(t2.Checked);
        Assert.Equal(4, sink.ToggledCalls);
        Assert.Null(group.ActiveToggle);
    }

    [Fact]
    public void FocusSubmitOnGroupedToggleRespectsExclusivity()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var groupGo = scene.Spawn("Group", 0f, 0f);
        groupGo.SetParent(canvas.gameObject);
        var group = groupGo.AddComponent<UIToggleGroupComponent>();

        var (_, t1) = SpawnWidget<UIToggleComponent>(scene, canvas.gameObject, "T1", 100f, 100f, 64f, 64f);
        var (_, t2) = SpawnWidget<UIToggleComponent>(scene, canvas.gameObject, "T2", 100f, 200f, 64f, 64f);
        t1.Group = group;
        t2.Group = group;
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Tab });
        Assert.Same(t1, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.True(t1.Checked);

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(t2, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Enter });
        Assert.False(t1.Checked);
        Assert.True(t2.Checked);
    }
}
