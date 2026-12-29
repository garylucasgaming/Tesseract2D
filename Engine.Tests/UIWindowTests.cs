using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Linq;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// Modal/window UI foundation: serialized defaults, open/close state and
/// events, visibility gating of the window subtree, close button clicks,
/// optional title-bar dragging and modal pointer blocking.
/// </summary>
public sealed class UIWindowTests
{
    private sealed class TestSink : global::Engine.Core.ECS.GameComponent
    {
        public int OpenedCalls;
        public int ClosedCalls;

        public void OnOpened() => OpenedCalls++;
        public void OnClosed() => ClosedCalls++;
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

    private static GameObject SpawnRect(GameScene scene, GameObject? parent, string name,
        float x, float y, float width, float height)
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parent);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = width;
        transform.SizeY = height;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return go;
    }

    private static (GameObject Go, UIWindowComponent Window) SpawnWindow(GameScene scene, GameObject parent,
        float x = 100f, float y = 100f, float width = 200f, float height = 120f)
    {
        var go = SpawnRect(scene, parent, "Window", x, y, width, height);
        var window = go.AddComponent<UIWindowComponent>();
        window.Title = "Window";
        return (go, window);
    }

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session,
        Vector2 mouse, bool leftDown)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        source.KeyboardState = new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, Buttons.None);
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    [Fact]
    public void WindowDefaultsAreInertAndSerializable()
    {
        var window = new UIWindowComponent();
        Assert.True(window.IsOpen);
        Assert.False(window.IsModal);
        Assert.True(window.DragEnabled);
        Assert.True(window.ShowCloseButton);
        Assert.True(window.RaycastTarget);
        Assert.Equal(28f, window.TitleBarHeight);
        Assert.Equal(20f, window.CloseButtonSize);
        Assert.Equal("", window.Title);

        var configured = new UIWindowComponent
        {
            Title = "Settings",
            IsModal = true,
            DragEnabled = false,
            ShowCloseButton = false,
            IsOpen = false,
            TitleBarHeight = 40f,
            CloseButtonSize = 16f,
            TitlePadding = 8f,
            TitleBarColor = new Vector3(1f, 2f, 3f),
            CloseButtonColor = new Vector3(4f, 5f, 6f),
        };

        var exported = ComponentSerializer.ExportComponent(configured);
        var restored = new UIWindowComponent();
        ComponentSerializer.ImportComponent(restored, exported);

        Assert.Equal("Settings", restored.Title);
        Assert.Equal("Settings", restored.Text);
        Assert.True(restored.IsModal);
        Assert.False(restored.DragEnabled);
        Assert.False(restored.ShowCloseButton);
        Assert.False(restored.IsOpen);
        Assert.Equal(40f, restored.TitleBarHeight);
        Assert.Equal(16f, restored.CloseButtonSize);
        Assert.Equal(8f, restored.TitlePadding);
        Assert.Equal(new Vector3(1f, 2f, 3f), restored.TitleBarColor);
        Assert.Equal(new Vector3(4f, 5f, 6f), restored.CloseButtonColor);
    }

    [Fact]
    public void OpenCloseFiresEventsAndGatesSubtreeVisibility()
    {
        var (scene, source, session, canvas) = CreateScene();
        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();

        var (windowGo, window) = SpawnWindow(scene, canvas.gameObject);
        window.Opened = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnOpened" };
        window.Closed = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnClosed" };

        var child = SpawnRect(scene, windowGo, "Content", 120f, 140f, 80f, 40f)
            .AddComponent<TestElement>();
        canvas.ReloadChildren();

        Assert.True(UIElementVisibility.IsVisible(window));
        Assert.True(UIElementVisibility.IsInteractive(child));

        window.Close();
        Assert.False(window.IsOpen);
        Assert.Equal(1, sink.ClosedCalls);
        Assert.False(UIElementVisibility.IsVisible(window));
        Assert.False(UIElementVisibility.IsVisible(child));
        Assert.False(UIElementVisibility.IsInteractive(child));

        window.Close();
        Assert.Equal(1, sink.ClosedCalls); // no duplicate transition event

        // Closed window subtree takes no pointer input.
        Tick(scene, source, session, new Vector2(140f, 150f), true);
        Assert.False(child.isHovered);
        Assert.False(child.isClicked);
        Tick(scene, source, session, new Vector2(400f, 300f), false);

        window.Open();
        Assert.True(window.IsOpen);
        Assert.Equal(1, sink.OpenedCalls);
        Assert.True(UIElementVisibility.IsInteractive(child));

        window.ToggleOpen();
        Assert.False(window.IsOpen);
        Assert.Equal(2, sink.ClosedCalls);
    }

    [Fact]
    public void CloseButtonPressClosesWindow()
    {
        var (scene, source, session, canvas) = CreateScene();
        var sinkGo = scene.Spawn("Sink", 0f, 0f);
        var sink = sinkGo.AddComponent<TestSink>();

        var (windowGo, window) = SpawnWindow(scene, canvas.gameObject);
        window.Opened = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnOpened" };
        window.Closed = new GameEvent { TargetGameObject = sinkGo, TargetComponentTypeName = "TestSink", MethodName = "OnClosed" };
        canvas.ReloadChildren();

        // Window rect (100..300 x 100..220); close button is the top-right 20x20 at (280..300 x 100..120).
        Tick(scene, source, session, new Vector2(290f, 110f), true);
        Assert.False(window.IsOpen);
        Assert.Equal(1, sink.ClosedCalls);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
        Tick(scene, source, session, new Vector2(290f, 110f), false);
    }

    [Fact]
    public void TitleBarDragMovesWindowAndReleaseEndsDrag()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (windowGo, window) = SpawnWindow(scene, canvas.gameObject);
        canvas.ReloadChildren();
        var transform = windowGo.GetComponent<TransformComponent>()!;

        // Press in the title bar, away from the close button.
        Tick(scene, source, session, new Vector2(120f, 110f), true);
        Assert.True(window.IsDragging);

        Tick(scene, source, session, new Vector2(220f, 160f), true);
        Assert.True(window.IsDragging);
        Assert.Equal(200f, transform.WorldPosition.X, 3f);
        Assert.Equal(150f, transform.WorldPosition.Y, 3f);

        Tick(scene, source, session, new Vector2(220f, 160f), false);
        Assert.False(window.IsDragging);
        Assert.Equal(200f, transform.WorldPosition.X, 3f);
        Assert.Equal(150f, transform.WorldPosition.Y, 3f);

        // Pressing below the title bar does not start a drag.
        Tick(scene, source, session, new Vector2(220f, 220f), true);
        Assert.False(window.IsDragging);
        Tick(scene, source, session, new Vector2(320f, 260f), true);
        Assert.Equal(200f, transform.WorldPosition.X, 3f);
        Tick(scene, source, session, new Vector2(320f, 260f), false);
    }

    [Fact]
    public void DragDisabledWindowStaysPut()
    {
        var (scene, source, session, canvas) = CreateScene();
        var (windowGo, window) = SpawnWindow(scene, canvas.gameObject);
        window.DragEnabled = false;
        canvas.ReloadChildren();
        var transform = windowGo.GetComponent<TransformComponent>()!;

        Tick(scene, source, session, new Vector2(120f, 110f), true);
        Assert.False(window.IsDragging);
        Tick(scene, source, session, new Vector2(220f, 160f), true);
        Assert.Equal(100f, transform.WorldPosition.X, 3f);
        Assert.Equal(100f, transform.WorldPosition.Y, 3f);
        Tick(scene, source, session, new Vector2(220f, 160f), false);
    }

    [Fact]
    public void ModalBlocksPointerInputOutsideWindowSubtree()
    {
        var (scene, source, session, canvas) = CreateScene();

        var behind = SpawnRect(scene, canvas.gameObject, "Behind", 10f, 10f, 60f, 60f)
            .AddComponent<TestElement>();

        var (windowGo, window) = SpawnWindow(scene, canvas.gameObject, 100f, 100f, 200f, 120f);
        window.IsModal = true;
        var content = SpawnRect(scene, windowGo, "Content", 130f, 160f, 80f, 40f)
            .AddComponent<TestElement>();
        canvas.ReloadChildren();

        // Press over the element behind the modal: blocked and swallowed.
        Tick(scene, source, session, new Vector2(20f, 20f), true);
        Assert.False(behind.isHovered);
        Assert.False(behind.isClicked);
        Assert.False(content.isHovered);
        Assert.True(session.InputManager.WasPointerConsumedByUI(MouseButton.Left));
        Tick(scene, source, session, new Vector2(400f, 300f), false);

        // Press over the modal's child content: interactive as usual.
        Tick(scene, source, session, new Vector2(150f, 170f), true);
        Assert.True(content.isHovered);
        Assert.True(content.isClicked);
        Assert.False(behind.isHovered);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
    }

    [Fact]
    public void NonModalOrClosedModalWindowDoesNotBlockBehindElements()
    {
        var (scene, source, session, canvas) = CreateScene();

        var behind = SpawnRect(scene, canvas.gameObject, "Behind", 10f, 10f, 60f, 60f)
            .AddComponent<TestElement>();

        var (_, window) = SpawnWindow(scene, canvas.gameObject, 100f, 100f, 200f, 120f);
        window.IsModal = false;
        canvas.ReloadChildren();

        Tick(scene, source, session, new Vector2(20f, 20f), true);
        Assert.True(behind.isHovered);
        Assert.True(behind.isClicked);
        Tick(scene, source, session, new Vector2(400f, 300f), false);

        // Closing a modal window releases the block.
        window.IsModal = true;
        window.Close();
        Tick(scene, source, session, new Vector2(20f, 20f), true);
        Assert.True(behind.isHovered);
        Assert.True(behind.isClicked);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
    }
}

/// <summary>
/// Real-render verification that the window overlay draws its title bar /
/// close button and that a closed window subtree draws nothing.
/// </summary>
[Collection(DeviceCollection.Name)]
public sealed class UIWindowRenderTests : IDisposable
{
    private readonly PixelGoldenTests.DeviceFixture _fixture;
    private readonly GraphicsDevice _device;
    private readonly SpriteBatch _batch;
    private readonly Viewport _viewportAtStart;

    private const int W = 320;
    private const int H = 240;

    public UIWindowRenderTests(PixelGoldenTests.DeviceFixture fixture)
    {
        _fixture = fixture;
        _device = fixture.Device;
        _viewportAtStart = _device.Viewport;
        _batch = new SpriteBatch(_device);
    }

    public void Dispose()
    {
        _device.Viewport = _viewportAtStart;
        _batch.Dispose();
    }

    private static (UICanvasComponent Canvas, GameScene Scene) CreateCanvasScene()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        return (canvas, scene);
    }

    private static GameObject SpawnRect(GameScene scene, GameObject? parent, string name,
        float x, float y, float width, float height)
    {
        var go = scene.Spawn(name, x, y);
        go.SetParent(parent);
        var transform = go.GetComponent<TransformComponent>()!;
        transform.SizeX = width;
        transform.SizeY = height;
        transform.Scale = Vector2.One;
        return go;
    }

    private static ContentManager TestContent() =>
        new(new StubServiceProvider(), "D:\\Temp\\opencode\\nonexistent-content");

    private void RenderCanvas(UICanvasComponent canvas)
    {
        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        canvas.Render(_batch, TestContent());
        _batch.End();
    }

    private Color[] ReadBackBuffer()
    {
        var pixels = new Color[W * H];
        _device.GetBackBufferData(pixels);
        return pixels;
    }

    private Color ReadPixel(int x, int y) => ReadBackBuffer()[y * W + x];

    [Fact]
    public void CanvasRender_WindowDrawsChromeAndClosedWindowDrawsNothing()
    {
        var (canvas, scene) = CreateCanvasScene();

        var windowGo = SpawnRect(scene, canvas.gameObject, "Window", 10f, 10f, 100f, 60f);
        var window = windowGo.AddComponent<UIWindowComponent>();
        window.Title = "";
        window.TitleBarHeight = 20f;
        window.CloseButtonSize = 16f;
        window.TitleBarColor = new Vector3(255f, 0f, 0f);
        window.CloseButtonColor = new Vector3(0f, 255f, 0f);
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.Equal(new Color(255, 0, 0), ReadPixel(30, 20)); // title bar
        Assert.Equal(new Color(0, 255, 0), ReadPixel(96, 12)); // close button (corner away from the X glyph)
        Assert.Equal(Color.Black, ReadPixel(30, 60)); // window body untouched without a sprite

        window.Close();
        RenderCanvas(canvas);
        Assert.False(ReadBackBuffer().Any(p => p != Color.Black),
            "closed window subtree must not render");
    }

    private sealed class StubServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
