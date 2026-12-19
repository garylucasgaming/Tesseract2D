using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;
using Vector3 = Microsoft.Xna.Framework.Vector3;

namespace Engine.Tests;

/// <summary>
/// Doc 35 sec.3.1: one shared "interactive &amp; visible" definition for UI
/// elements -- own state plus ancestor state -- used by both the canvas render
/// pass and the <c>UIInputSystem</c> hit-test, and the built-in
/// <see cref="ButtonComponent"/> visual state machine (base/hovered/pressed/
/// disabled) plus the events the input path fires per state. The render pass
/// cannot run headless (SpriteBatch/GPU), so its behavior is pinned through
/// the very helper <c>UICanvasComponent.Render</c> asks, while the hit-test
/// side is exercised end to end through the real <c>UIInputSystem</c>.
/// </summary>
public sealed class UiVisibilityAndButtonStateTests
{
    private sealed class TestElement : UIElementComponent { }

    /// <summary>GameEvent receiver standing in for a scene script wired in YAML.</summary>
    private sealed class TestEventSink : global::Engine.Core.ECS.GameComponent
    {
        public int HoverCalls;
        public int HoverExitCalls;
        public int ClickCalls;
        public int ReleaseCalls;

        public void OnUiHover() => HoverCalls++;
        public void OnUiHoverExit() => HoverExitCalls++;
        public void OnUiClick() => ClickCalls++;
        public void OnUiRelease() => ReleaseCalls++;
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

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session, Vector2 mouse, bool leftDown)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    /// <summary>64x64 element at (100,100) parented under <paramref name="parentNode"/>.</summary>
    private static (GameObject Go, TestElement Element) SpawnElement(GameScene scene, GameObject? parentNode, string name, float x = 100f, float y = 100f)
    {
        var go = scene.Spawn(name, x, y);
        if(parentNode != null)
            go.SetParent(parentNode);
        var element = go.AddComponent<TestElement>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        return (go, element);
    }

    private static void WireEvents(UIElementComponent element, GameObject sinkGo)
    {
        element.Hovered = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiHover" };
        element.HoverExit = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiHoverExit" };
        element.Clicked = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiClick" };
        element.Released = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestEventSink", MethodName = "OnUiRelease" };
    }

    private static (GameObject Go, ButtonComponent Button, SpriteComponent Sprite) SpawnButton(GameScene scene, GameObject? parentNode, string name, float x = 100f, float y = 100f)
    {
        var go = scene.Spawn(name, x, y);
        if(parentNode != null)
            go.SetParent(parentNode);
        var sprite = go.AddComponent<SpriteComponent>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = 64f;
        transform.SizeY = 64f;
        var button = go.AddComponent<ButtonComponent>(); // OnEnabled adopts the existing sprite
        return (go, button, sprite);
    }

    // --- Shared visibility definition (render + hit-test) -------------------

    [Fact]
    public void FullyActiveAncestryIsVisibleAndInteractive()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (parentGo, parent) = SpawnElement(scene, canvas.gameObject, "Parent");
        var (_, child) = SpawnElement(scene, parentGo, "Child");

        Assert.True(UIElementVisibility.IsVisible(parent));
        Assert.True(UIElementVisibility.IsInteractive(parent));
        Assert.True(UIElementVisibility.IsVisible(child));
        Assert.True(UIElementVisibility.IsInteractive(child));
        Assert.True(UIElementVisibility.IsVisible(canvas));
        Assert.True(UIElementVisibility.IsInteractive(canvas));
    }

    [Fact]
    public void OwnInactiveStateHidesTheElementFromRenderAndInput()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, element) = SpawnElement(scene, canvas.gameObject, "Element");

        Assert.True(UIElementVisibility.IsVisible(element));
        Assert.True(UIElementVisibility.IsInteractive(element));

        element.IsActive = false;
        Assert.False(UIElementVisibility.IsVisible(element));
        Assert.False(UIElementVisibility.IsInteractive(element));
    }

    [Fact]
    public void OwnDisabledStateBlocksInputButKeepsRendering()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, element) = SpawnElement(scene, canvas.gameObject, "Element");

        element.isEnabled = false;
        // Disabled-but-active elements still render (this is what makes a
        // disabled button's dimmed presentation real, and it preserves the
        // templates' presentation-only label/card-art idiom); they just take
        // no input.
        Assert.True(UIElementVisibility.IsVisible(element));
        Assert.False(UIElementVisibility.IsInteractive(element));
    }

    [Fact]
    public void AnInactiveAncestorHidesItsDescendantsFromRenderAndInput()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (parentGo, parent) = SpawnElement(scene, canvas.gameObject, "Parent");
        var (_, child) = SpawnElement(scene, parentGo, "Child");

        Assert.True(UIElementVisibility.IsVisible(child));

        // An invisible parent hides its children -- even though the child's own
        // state is fully enabled and active.
        parent.IsActive = false;
        Assert.False(UIElementVisibility.IsVisible(child));
        Assert.False(UIElementVisibility.IsInteractive(child));

        parent.IsActive = true;
        Assert.True(UIElementVisibility.IsVisible(child));
    }

    [Fact]
    public void ADisabledAncestorBlocksInputButDescendantsKeepRendering()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (parentGo, parent) = SpawnElement(scene, canvas.gameObject, "Parent");
        var (_, child) = SpawnElement(scene, parentGo, "Child");

        parent.isEnabled = false;
        Assert.True(UIElementVisibility.IsVisible(child));
        Assert.False(UIElementVisibility.IsInteractive(child));
    }

    [Fact]
    public void DeactivatedCanvasIsNotVisibleWhileElementsStayUnchanged()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, element) = SpawnElement(scene, canvas.gameObject, "Element");

        Assert.True(UIElementVisibility.IsVisible(element));

        canvas.IsActive = false;
        // The canvas-level gate is owned by the caller: UIRenderSystem and
        // UIInputSystem skip deactivated canvases (asserted end to end below
        // and in UIPointerCaptureTests). Elements under it stay "visible" so a
        // re-activated canvas needs no per-element rework.
        Assert.True(UIElementVisibility.IsVisible(element));
        Assert.False(UIElementVisibility.IsVisible(canvas));
    }

    // --- Hit-test honors the shared definition (real UIInputSystem) ---------

    [Fact]
    public void PressOverAChildHiddenByAnInactiveParentFiresNothingAndIsNotConsumed()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (parentGo, parent) = SpawnElement(scene, canvas.gameObject, "Parent");
        var (_, child) = SpawnElement(scene, parentGo, "Child");
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        WireEvents(child, sinkGo);

        // Sanity: press inside the shared rect reaches the child while visible.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(1, sink.ClickCalls);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));

        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(1, sink.ReleaseCalls);

        // Hide the parent: the same press now lands on nothing -- no child
        // events, no consumption (the world would see it).
        parent.IsActive = false;
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(1, sink.ClickCalls); // unchanged
        Assert.False(child.isClicked);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
    }

    [Fact]
    public void HoverEventsFireOnlyWhileVisible()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (parentGo, parent) = SpawnElement(scene, canvas.gameObject, "Parent");
        var (_, child) = SpawnElement(scene, parentGo, "Child");
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        WireEvents(child, sinkGo);

        // Hover while visible.
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.True(child.isHovered);
        Assert.Equal(1, sink.HoverCalls);

        // Hide the parent: the stale hover must end -- the child is neither
        // hovered nor event-sourced anymore.
        parent.IsActive = false;
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.False(child.isHovered);
        Assert.Equal(1, sink.HoverExitCalls);
    }

    // --- Button visual state machine ----------------------------------------

    [Fact]
    public void ButtonHoverAppliesHoverColorAndRestoreReturnsBaseTint()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, button, sprite) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        sprite.Colour = new Vector3(200f, 200f, 200f);
        button.HoverColor = new Vector3(0.5f, 0.5f, 0.5f);
        button.UpdateVisualState();
        Assert.Equal(ButtonVisualState.Base, button.CurrentVisualState);

        button.isHovered = true;
        button.UpdateVisualState();
        Assert.Equal(ButtonVisualState.Hovered, button.CurrentVisualState);
        Assert.Equal(100f, sprite.Colour.X, 3f);

        // Leaving hover restores the captured base tint; with no hover sprite
        // authored the override slot is cleared back to the base texture.
        button.isHovered = false;
        button.UpdateVisualState();
        Assert.Equal(ButtonVisualState.Base, button.CurrentVisualState);
        Assert.Equal(200f, sprite.Colour.X, 3f);
        Assert.Null(sprite.OverrideTexture);
    }

    [Fact]
    public void ButtonPressAppliesClickedColorAndBeatsHover()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, button, sprite) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        sprite.Colour = new Vector3(200f, 200f, 200f);
        button.HoverColor = new Vector3(1.2f, 1.2f, 1.2f);
        button.ClickedColor = new Vector3(0.5f, 0.5f, 0.5f);

        button.isHovered = true;
        button.isClicked = true;
        button.UpdateVisualState();

        Assert.Equal(ButtonVisualState.Pressed, button.CurrentVisualState);
        Assert.Equal(100f, sprite.Colour.X, 3f); // clicked tint wins over hovered
    }

    [Fact]
    public void ButtonDisabledStateDimsTheBaseTintAndBeatsHoverAndPress()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, button, sprite) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        sprite.Colour = new Vector3(200f, 200f, 200f);

        // Disabled wins even with stale hover/press flags (the serialized
        // contract has no disabled sprite/color slot, so disabled = dimmed).
        button.isHovered = true;
        button.isClicked = true;
        button.isEnabled = false;
        button.UpdateVisualState();

        Assert.Equal(ButtonVisualState.Disabled, button.CurrentVisualState);
        Assert.Equal(200f * ButtonComponent.DisabledTintMultiplier, sprite.Colour.X, 3f);
        Assert.Null(sprite.OverrideTexture);

        // Re-enabling returns to the base presentation.
        button.isEnabled = true;
        button.isHovered = false;
        button.isClicked = false;
        button.UpdateVisualState();
        Assert.Equal(ButtonVisualState.Base, button.CurrentVisualState);
        Assert.Equal(200f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void ButtonWithUnauthoredStateColorsKeepsItsBaseTint()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, button, sprite) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        sprite.Colour = new Vector3(200f, 200f, 200f);

        // The contract's zero vector means "no authored tint" -- hovering must
        // not darken the button (matches the authored RTT scenes).
        button.isHovered = true;
        button.UpdateVisualState();
        Assert.Equal(200f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void ButtonAdoptsExternalTintWritesWhileHovered()
    {
        var (scene, _, _, canvas) = CreateScene();
        var (_, button, sprite) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        sprite.Colour = new Vector3(200f, 200f, 200f);
        button.HoverColor = new Vector3(0.5f, 0.5f, 0.5f);
        button.isHovered = true;
        button.UpdateVisualState();
        Assert.Equal(100f, sprite.Colour.X, 3f);

        // A controller restyles the button while it is hovered (e.g. a map
        // node tint change): the new color becomes the base, still multiplied.
        sprite.Colour = new Vector3(220f, 220f, 220f);
        button.UpdateVisualState();
        Assert.Equal(110f, sprite.Colour.X, 3f);
    }

    [Fact]
    public void ButtonWithoutAGameObjectIsANoOp()
    {
        var button = new ButtonComponent(); // no gameObject, no sprite
        button.isEnabled = true; // OnEnabled is null-safe here
        button.isHovered = true;
        button.UpdateVisualState(); // must not throw
        Assert.Equal(ButtonVisualState.Hovered, button.CurrentVisualState);
    }

    // --- Button events per state --------------------------------------------

    [Fact]
    public void ButtonEventsFireOncePerEdgeWhileEnabled()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, button, _) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        WireEvents(button, sinkGo);

        // Hover.
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(1, sink.HoverCalls);
        Assert.True(button.isHovered);
        Assert.Equal(ButtonVisualState.Hovered, button.CurrentVisualState);

        // Press edge inside: Clicked fires exactly once, visual = pressed.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(1, sink.ClickCalls);
        Assert.True(button.isClicked);
        Assert.Equal(ButtonVisualState.Pressed, button.CurrentVisualState);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));

        // Hold: no repeat click.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(1, sink.ClickCalls);

        // Release: Released fires once.
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(1, sink.ReleaseCalls);

        // Leave: HoverExit fires once.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(1, sink.HoverExitCalls);
        Assert.Equal(ButtonVisualState.Base, button.CurrentVisualState);
    }

    [Fact]
    public void DisabledButtonFiresNoEventsAndIsNotConsumed()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, button, sprite) = SpawnButton(scene, canvas.gameObject, "Button");
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        WireEvents(button, sinkGo);

        button.isEnabled = false;

        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.Equal(0, sink.HoverCalls);
        Assert.Equal(0, sink.ClickCalls);
        Assert.False(button.isClicked);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
        Assert.Equal(ButtonVisualState.Disabled, button.CurrentVisualState);
        // Default (white) sprite tint dimmed by the disabled state.
        Assert.Equal(255f * ButtonComponent.DisabledTintMultiplier, sprite.Colour.X, 3f);
    }

    [Fact]
    public void ButtonHiddenByAnInactiveParentShowsNoHoverAndFiresNothing()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (parentGo, parent) = SpawnElement(scene, canvas.gameObject, "Parent");
        var (_, button, _) = SpawnButton(scene, parentGo, "Button");
        canvas.ReloadChildren();

        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        WireEvents(button, sinkGo);

        // Hover while visible.
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(ButtonVisualState.Hovered, button.CurrentVisualState);

        // Hide the parent: the button rests back to base presentation and the
        // next press is not its.
        parent.IsActive = false;
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(0, sink.ClickCalls);
        Assert.False(button.isClicked);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
        Assert.Equal(ButtonVisualState.Base, button.CurrentVisualState);
    }
}
