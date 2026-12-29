using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// UI-click-versus-world pointer routing (doc 35 §2.5): <c>UIInputSystem</c>
/// hit-tests pointer press edges against enabled canvas elements and marks the
/// consumed ones on the session's <see cref="InputManager"/>; world/gameplay
/// consumers query <see cref="Input.WasPointerConsumedByUI"/> and skip the
/// consumed edge. A click over UI must not reach the world; a click over empty
/// space must. The world side here is a <see cref="ScriptComponent"/> standing
/// in for Survival's ClickMoveController click reader, exercised through the
/// real systems ordering (UI band before ScriptComponentSystem).
/// </summary>
public sealed class UIPointerCaptureTests
{
    private sealed class TestElement : UIElementComponent { }

    private sealed class TestEventSink : Engine.Core.ECS.GameComponent
    {
        public int Clicked;
        public int Released;
        public int Hovered;
        public int HoverExit;

        public void OnClicked() => Clicked++;
        public void OnReleased() => Released++;
        public void OnHovered() => Hovered++;
        public void OnHoverExit() => HoverExit++;
    }

    private static TestEventSink AttachSink(GameScene scene, UIElementComponent element)
    {
        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestEventSink>();
        element.Clicked = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = nameof(TestEventSink), MethodName = nameof(TestEventSink.OnClicked) };
        element.Released = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = nameof(TestEventSink), MethodName = nameof(TestEventSink.OnReleased) };
        element.Hovered = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = nameof(TestEventSink), MethodName = nameof(TestEventSink.OnHovered) };
        element.HoverExit = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = nameof(TestEventSink), MethodName = nameof(TestEventSink.OnHoverExit) };
        return sink;
    }

    private static (GameObject Go, TestElement Element) SpawnElement(GameScene scene, GameObject parent, string name, float x, float y, float width, float height)
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parent);
        var element = go.AddComponent<TestElement>();
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = width;
        transform.SizeY = height;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, element);
    }

    /// <summary>World-side stand-in for ClickMoveController's click reader: acts on every unconsumed left press.</summary>
    private sealed class WorldClickScript : ScriptComponent
    {
        public int WorldClicks;
        public bool LastPressWasConsumed;

        public override void Start()
        {
            if(!IsActive)
                IsActive = true;
        }

        public override void Update()
        {
            if(!Input.WasPressed(MouseButton.Left))
                return;

            LastPressWasConsumed = Input.WasPointerConsumedByUI(MouseButton.Left);
            if(!LastPressWasConsumed)
                WorldClicks++;
        }
    }

    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, NullInputSource Source, SessionGlobals Session, UICanvasComponent Canvas, UIElementComponent Element, WorldClickScript World) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source); // registers the static Input façade
        var scene = new GameScene(context, session: session);

        // Screen-space canvas (PlayState is true), one element covering 100..164 × 100..164.
        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        var panelGo = scene.Spawn("Panel", 100f, 100f);
        panelGo.SetParent(canvasGo);
        var element = panelGo.AddComponent<TestElement>();
        var panelTransform = panelGo.GetComponent<TransformComponent>()!;
        panelTransform.SizeX = 64f;
        panelTransform.SizeY = 64f;
        canvas.ReloadChildren();

        var worldGo = scene.Spawn("WorldListener", 0f, 0f);
        var world = worldGo.AddComponent<WorldClickScript>();

        return (scene, source, session, canvas, element, world);
    }

    /// <summary>Mirrors the host frame: InputManager capture first, then the system loop.</summary>
    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session, Vector2 mouse, bool leftDown)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    [Fact]
    public void ClickOverUiIsConsumedAndNeverReachesTheWorld()
    {
        var (scene, source, session, _, element, world) = CreateScene();

        // Press inside the panel rect (100..164 × 100..164).
        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.True(element.isClicked); // UI owned the click
        Assert.Equal(0, world.WorldClicks); // world never saw it
        Assert.True(world.LastPressWasConsumed);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
    }

    [Fact]
    public void ClickOverEmptySpaceReachesTheWorld()
    {
        var (scene, source, session, _, element, world) = CreateScene();

        // Press outside every element rect.
        Tick(scene, source, session, new Vector2(400f, 300f), true);

        Assert.False(element.isClicked);
        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
    }

    [Fact]
    public void ConsumptionIsFrameScopedAndDoesNotBlockTheNextUnconsumedPress()
    {
        var (scene, source, session, _, _, world) = CreateScene();

        // Frame N: press over UI — consumed, world silent.
        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(0, world.WorldClicks);
        Assert.True(world.LastPressWasConsumed);

        // Frame N+1: release (no new press edge; the consumed flag was cleared
        // by the frame's InputManager capture before any system ran).
        Tick(scene, source, session, new Vector2(120f, 120f), false);
        Assert.Equal(0, world.WorldClicks);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));

        // Frame N+2: a fresh press over empty space still reaches the world.
        Tick(scene, source, session, new Vector2(400f, 300f), true);
        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);
    }

    [Fact]
    public void PressOverADisabledElementIsNotConsumed()
    {
        var (scene, source, session, canvas, element, world) = CreateScene();

        element.isEnabled = false;

        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);

        // Inactive canvases are skipped entirely by the hit-test pass too.
        element.isEnabled = true;
        canvas.IsActive = false;
        world.WorldClicks = 0;

        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
        Tick(scene, source, session, new Vector2(120f, 120f), false); // release previous press
        Tick(scene, source, session, new Vector2(120f, 120f), true); // fresh press, canvas inactive

        Assert.Equal(1, world.WorldClicks);
        Assert.False(world.LastPressWasConsumed);
    }

    [Fact]
    public void OverlappingElementsOnlyTheTopmostReceivesHoverClickAndConsumption()
    {
        var (scene, source, session, canvas, lower, world) = CreateScene();
        var lowerSink = AttachSink(scene, lower);

        // Drawn after (on top of) the original panel, overlapping its rect.
        var (_, top) = SpawnElement(scene, canvas.gameObject, "Top", 120f, 120f, 64f, 64f);
        var topSink = AttachSink(scene, top);
        canvas.ReloadChildren(); // ChildElements: [lower, top]

        // Press in the overlap region (120..164 × 120..164).
        Tick(scene, source, session, new Vector2(130f, 130f), true);

        Assert.True(top.isHovered);
        Assert.True(top.isClicked);
        Assert.Equal(1, topSink.Hovered);
        Assert.Equal(1, topSink.Clicked);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));

        Assert.False(lower.isHovered);
        Assert.False(lower.isClicked);
        Assert.Equal(0, lowerSink.Hovered);
        Assert.Equal(0, lowerSink.Clicked);
        Assert.Equal(0, world.WorldClicks);

        Tick(scene, source, session, new Vector2(130f, 130f), false);

        Assert.Equal(1, topSink.Released);
        Assert.Equal(0, lowerSink.Released);
        Assert.False(top.isClicked);
        Assert.False(lower.isClicked);

        // Pointer moves into the lower-only strip (100..120): hover transfers,
        // the top element exits hover and neither fires click events.
        Tick(scene, source, session, new Vector2(105f, 105f), false);
        Assert.True(lower.isHovered);
        Assert.False(top.isHovered);
        Assert.Equal(1, lowerSink.Hovered);
        Assert.Equal(1, topSink.HoverExit);
    }

    [Fact]
    public void PointerCaptureKeepsReleaseOnThePressedElementOutsideItsRect()
    {
        var (scene, source, session, canvas, pressed, _) = CreateScene();
        var pressedSink = AttachSink(scene, pressed);

        // Another element under the pointer while the press is held.
        var (_, passerBy) = SpawnElement(scene, canvas.gameObject, "PasserBy", 380f, 380f, 64f, 64f);
        var passerSink = AttachSink(scene, passerBy);
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(120f, 120f), true);
        Assert.Equal(1, pressedSink.Clicked);
        Assert.True(pressed.isClicked);

        // Move outside the pressed rect and over the other element.
        Tick(scene, source, session, new Vector2(400f, 400f), true);
        Assert.True(pressed.isClicked); // still captured
        Assert.False(passerBy.isClicked); // never pressed / never clicked
        Assert.Equal(0, passerSink.Clicked);
        Assert.Equal(1, pressedSink.HoverExit);

        // Release outside the original rect: the captured element still gets it.
        Tick(scene, source, session, new Vector2(400f, 400f), false);
        Assert.False(pressed.isClicked);
        Assert.Equal(1, pressedSink.Released);
        Assert.Equal(0, passerSink.Released);
    }

    [Fact]
    public void ScrollViewHitTestRejectsPointsOutsideTheViewportClipRect()
    {
        var (scene, source, session, canvas, _, _) = CreateScene();

        var scrollGo = scene.Spawn("Scroll", 0f, 0f);
        scrollGo.SetParent(canvas.gameObject);
        var scroll = scrollGo.AddComponent<UIScrollViewComponent>();
        var scrollTransform = scrollGo.GetComponent<TransformComponent>()!;
        scrollTransform.SizeX = 200f;
        scrollTransform.SizeY = 100f;
        scrollTransform.ScaleX = 1f;
        scrollTransform.ScaleY = 1f;

        // Content rect 180..244 × 10..74: partly outside the 0..200 × 0..100
        // scroll viewport on the right.
        var (_, content) = SpawnElement(scene, scrollGo, "ClippedContent", 180f, 10f, 64f, 64f);
        canvas.ReloadChildren();

        // Point inside the content rect but right of the viewport clip edge.
        Tick(scene, source, session, new Vector2(220f, 30f), true);
        Assert.False(content.isClicked);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));

        Tick(scene, source, session, new Vector2(220f, 30f), false);

        // Same content, point inside both its rect and the viewport clip.
        Tick(scene, source, session, new Vector2(190f, 30f), true);
        Assert.True(content.isClicked);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
    }

    [Fact]
    public void SortCanvasesOrdersScreenAndWorldCanvasesBySortOrder()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        var screenHigh = scene.Spawn("ScreenHigh", 0f, 0f);
        var highCanvas = screenHigh.AddComponent<UICanvasComponent>();
        highCanvas.Space = UISpace.Screen;
        highCanvas.SortOrder = 10;

        var screenLow = scene.Spawn("ScreenLow", 0f, 0f);
        var lowCanvas = screenLow.AddComponent<UICanvasComponent>();
        lowCanvas.Space = UISpace.Screen;
        lowCanvas.SortOrder = -2;

        var screenMid = scene.Spawn("ScreenMid", 0f, 0f);
        var midCanvas = screenMid.AddComponent<UICanvasComponent>();
        midCanvas.Space = UISpace.Screen;
        midCanvas.SortOrder = 4;

        var worldHigh = scene.Spawn("WorldHigh", 0f, 0f);
        var worldHighCanvas = worldHigh.AddComponent<UICanvasComponent>();
        worldHighCanvas.Space = UISpace.World;
        worldHighCanvas.SortOrder = 3;

        var worldLow = scene.Spawn("WorldLow", 0f, 0f);
        var worldLowCanvas = worldLow.AddComponent<UICanvasComponent>();
        worldLowCanvas.Space = UISpace.World;
        worldLowCanvas.SortOrder = 1;

        var renderSystem = new Engine.Core.ECS.Systems.UIRenderSystem();
        renderSystem.SortCanvases(new HashSet<GameObject>
        {
            screenHigh, worldHigh, screenMid, worldLow, screenLow
        });

        Assert.Equal(new[] { screenLow, screenMid, screenHigh }, renderSystem.ScreenSpaceCanvases);
        Assert.Equal(new[] { worldLow, worldHigh }, renderSystem.WorldSpaceCanvases);
    }

    [Fact]
    public void LabelRaycastTargetDefaultsFalseAndDoesNotStealPointerInput()
    {
        Assert.False(new LabelComponent().RaycastTarget);
        Assert.True(new TestElement().RaycastTarget);

        var (scene, source, session, canvas, panel, world) = CreateScene();
        var panelSink = AttachSink(scene, panel);

        // Label drawn on top of the panel, same rect.
        var labelGo = scene.Spawn("Label", 100f, 100f);
        labelGo.SetParent(canvas.gameObject);
        var label = labelGo.AddComponent<LabelComponent>();
        var labelTransform = labelGo.GetComponent<TransformComponent>()!;
        labelTransform.SizeX = 64f;
        labelTransform.SizeY = 64f;
        labelTransform.ScaleX = 1f;
        labelTransform.ScaleY = 1f;
        var labelSink = AttachSink(scene, label);
        canvas.ReloadChildren(); // ChildElements: [panel, label]

        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.True(panel.isHovered);
        Assert.True(panel.isClicked);
        Assert.Equal(1, panelSink.Clicked);
        Assert.False(label.isHovered);
        Assert.False(label.isClicked);
        Assert.Equal(0, labelSink.Clicked);
        Assert.Equal(0, world.WorldClicks);

        Tick(scene, source, session, new Vector2(120f, 120f), false);

        // With the panel gone, the label alone neither consumes nor clicks.
        panel.isEnabled = false;
        Tick(scene, source, session, new Vector2(120f, 120f), true);

        Assert.Equal(1, world.WorldClicks);
        Assert.False(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
        Assert.False(label.isClicked);
        Assert.Equal(0, labelSink.Clicked);
    }
}
