using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// Focus navigation polish (opt-in wrap-around, first-focus selection, explicit
/// navigation links) and opt-in scroll-view physics (inertia, elastic
/// overscroll, spring return / clamp) on the SpriteFont-based UI. All new
/// behavior is inert unless authored.
/// </summary>
public sealed class UIScrollAndFocusPolishTests
{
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

    // --- opt-in scroll physics -----------------------------------------------

    [Fact]
    public void ScrollPhysicsIsInertByDefault()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 10f, 400f, 64f, 64f);
        canvas.ReloadChildren();

        Assert.False(scroll.ScrollPhysicsEnabled);
        Assert.Equal(Vector2.Zero, scroll.ScrollVelocity);

        // Wheel down huge: legacy hard clamp, no overscroll/velocity.
        Tick(scene, source, session, new Vector2(50f, 50f), false, scrollWheel: -100000);
        Assert.Equal(364f, scroll.ScrollY);
        Assert.Equal(0f, scroll.ScrollVelocity.Y);

        // Public inertia entry points are inert while disabled.
        scroll.ApplyScrollVelocity(0f, 1000f);
        Assert.Equal(Vector2.Zero, scroll.ScrollVelocity);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(364f, scroll.ScrollY);
    }

    [Fact]
    public void ScrollPhysicsInertiaGlidesBothAxesAndSettles()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 600f, 600f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.HorizontalScrollEnabled = true;
        scroll.ScrollPhysicsEnabled = true;
        scroll.ScrollMaxSpeed = 600f;
        scroll.ScrollInertiaDamping = 8f;
        scroll.ScrollMinInertiaSpeed = 8f;

        scroll.ApplyScrollVelocity(600f, 600f);
        Assert.Equal(new Vector2(600f, 600f), scroll.ScrollVelocity);

        // One frame advances both axes (600 px/s * 1/60 = 10px), decayed.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.True(scroll.ScrollX > 0f && scroll.ScrollX < 20f);
        Assert.True(scroll.ScrollY > 0f && scroll.ScrollY < 20f);
        float afterOne = scroll.ScrollY;
        Assert.True(scroll.ScrollVelocity.Y < 600f);

        // Inertia continues to glide then settles with zero velocity inside bounds.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.True(scroll.ScrollY > afterOne);
        for(int i = 0; i < 240; i++)
            Tick(scene, source, session, new Vector2(400f, 300f), false);

        Assert.Equal(Vector2.Zero, scroll.ScrollVelocity);
        Assert.InRange(scroll.ScrollY, 0f, scroll.MaxScroll);
        Assert.InRange(scroll.ScrollX, 0f, scroll.MaxScrollX);
    }

    [Fact]
    public void ScrollPhysicsWheelAddsInertiaAndRespectsClamp()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 10f, 1100f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.WheelScrollAmount = 1f;
        scroll.ScrollPhysicsEnabled = true;

        Tick(scene, source, session, new Vector2(50f, 50f), false, scrollWheel: -120);
        Assert.True(scroll.ScrollY > 0f);
        Assert.True(scroll.ScrollVelocity.Y > 0f);

        float afterWheel = scroll.ScrollY;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.True(scroll.ScrollY > afterWheel);

        // ScrollTo remains a hard clamp even with physics enabled.
        scroll.ScrollTo(100000f);
        Assert.Equal(scroll.MaxScroll, scroll.ScrollY);
        Assert.Equal(0f, scroll.ScrollVelocity.Y);
    }

    [Fact]
    public void ScrollPhysicsElasticOverscrollAndSpringBack()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (_, scroll) = SpawnWidget<UIScrollViewComponent>(scene, canvas.gameObject, "Scroll", 0f, 0f, 200f, 100f);
        SpawnWidget<TestElement>(scene, scroll.gameObject, "Content", 600f, 400f, 64f, 64f);
        canvas.ReloadChildren();
        scroll.HorizontalScrollEnabled = true;
        scroll.ScrollPhysicsEnabled = true;
        scroll.WheelScrollAmount = 1f;
        scroll.ElasticOverscrollResistance = 0.5f;
        scroll.ElasticOverscrollMax = 50f;
        scroll.ElasticReturnRate = 14f;

        // Push past the top edge: resisted, capped, then springs back to 0.
        Tick(scene, source, session, new Vector2(50f, 50f), false, scrollWheel: 240);
        Assert.True(scroll.ScrollY < 0f);
        Assert.True(scroll.ScrollY >= -50f);
        for(int i = 0; i < 120; i++)
            Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(0f, scroll.ScrollY);

        // Push past the bottom edge: capped at MaxScroll + overscroll limit, then returns.
        scroll.ScrollTo(scroll.MaxScroll);
        scroll.ApplyScrollVelocity(0f, scroll.ScrollMaxSpeed);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.True(scroll.ScrollY > scroll.MaxScroll);
        Assert.True(scroll.ScrollY <= scroll.MaxScroll + 50f);
        for(int i = 0; i < 120; i++)
            Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(scroll.MaxScroll, scroll.ScrollY);

        // Same elastic clamp/return on the horizontal axis.
        scroll.ScrollToX(scroll.MaxScrollX);
        scroll.ApplyScrollVelocity(scroll.ScrollMaxSpeed, 0f);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.True(scroll.ScrollX > scroll.MaxScrollX);
        Assert.True(scroll.ScrollX <= scroll.MaxScrollX + 50f);
        for(int i = 0; i < 120; i++)
            Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Equal(scroll.MaxScrollX, scroll.ScrollX);
    }

    [Fact]
    public void ScrollPhysicsSettingsRoundTrip()
    {
        var view = new UIScrollViewComponent
        {
            ScrollPhysicsEnabled = true,
            ScrollInertiaDamping = 12f,
            ScrollMinInertiaSpeed = 16f,
            ScrollMaxSpeed = 1200f,
            ElasticOverscrollResistance = 0.4f,
            ElasticOverscrollMax = 72f,
            ElasticReturnRate = 10f,
        };
        var restored = new UIScrollViewComponent();
        ComponentSerializer.ImportComponent(restored, ComponentSerializer.ExportComponent(view));

        Assert.True(restored.ScrollPhysicsEnabled);
        Assert.Equal(12f, restored.ScrollInertiaDamping);
        Assert.Equal(16f, restored.ScrollMinInertiaSpeed);
        Assert.Equal(1200f, restored.ScrollMaxSpeed);
        Assert.Equal(0.4f, restored.ElasticOverscrollResistance);
        Assert.Equal(72f, restored.ElasticOverscrollMax);
        Assert.Equal(10f, restored.ElasticReturnRate);
    }

    // --- focus navigation polish ---------------------------------------------

    [Fact]
    public void FocusWrapAroundIsOptIn()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        var (_, b3) = SpawnButton(scene, canvas.gameObject, "B3", 100f, 300f);
        canvas.ReloadChildren();

        // Default (component absent): no wrap past the bottom edge.
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b3, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b3, canvas.FocusedElement);

        // Authored wrap-around: Down from last wraps to first, Up from first to last.
        var options = canvas.gameObject.AddComponent<UIFocusNavigationComponent>();
        options.WrapAround = true;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Up });
        Assert.Same(b3, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Up });
        Assert.Same(b2, canvas.FocusedElement);
    }

    [Fact]
    public void FocusAutoFocusFirstIsOptIn()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (_, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        canvas.ReloadChildren();

        // Default: no automatic focus without a navigation edge.
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Null(canvas.FocusedElement);

        // Authored first-focus selection picks the first draw-order candidate.
        var options = canvas.gameObject.AddComponent<UIFocusNavigationComponent>();
        options.AutoFocusFirst = true;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Same(b1, canvas.FocusedElement);
    }

    [Fact]
    public void FocusExplicitNavigationLinksOverrideGeometry()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (b1Go, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        var (b3Go, b3) = SpawnButton(scene, canvas.gameObject, "B3", 100f, 300f);
        canvas.ReloadChildren();

        var links = b1Go.AddComponent<UIFocusNavigationLinksComponent>();
        links.Down = b3Go;

        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b3, canvas.FocusedElement);

        // Unlinked direction still uses geometry (Up from b3 lands on b2).
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Up });
        Assert.Same(b2, canvas.FocusedElement);

        // Disabled link target falls back to geometric navigation instead of dead-ending.
        canvas.FocusedElement = b1;
        b3.isEnabled = false;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b2, canvas.FocusedElement);
    }

    [Fact]
    public void FocusOptionsAndLinksAreInertWhenDisabled()
    {
        var (scene, source, session, canvas) = CreateScene();
        canvas.FocusNavigationEnabled = true;
        var (b1Go, b1) = SpawnButton(scene, canvas.gameObject, "B1", 100f, 100f);
        var (_, b2) = SpawnButton(scene, canvas.gameObject, "B2", 100f, 200f);
        var (b3Go, b3) = SpawnButton(scene, canvas.gameObject, "B3", 100f, 300f);
        canvas.ReloadChildren();

        var options = canvas.gameObject.AddComponent<UIFocusNavigationComponent>();
        options.WrapAround = true;
        options.AutoFocusFirst = true;
        options.isEnabled = false;
        var links = b1Go.AddComponent<UIFocusNavigationLinksComponent>();
        links.Down = b3Go;
        links.isEnabled = false;

        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Assert.Null(canvas.FocusedElement);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b1, canvas.FocusedElement);
        b3.isEnabled = false;
        b3.IsFocusable = false;
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
        Tick(scene, source, session, new Vector2(400f, 300f), false, new[] { Keys.Down });
        Assert.Same(b2, canvas.FocusedElement);
    }
}
