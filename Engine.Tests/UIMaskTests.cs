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
/// Rectangular UI mask foundation: serialized component defaults, clip-rect
/// resolution (nested intersections), pointer hit-test clipping, and inert
/// behavior when unauthored.
/// </summary>
public sealed class UIMaskTests
{
    private sealed class TestElement : UIElementComponent { }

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

    private static void Tick(GameScene scene, NullInputSource source, SessionGlobals session,
        Vector2 mouse, bool leftDown)
    {
        source.MousePosition = mouse;
        source.IsLeftButtonDown = leftDown;
        source.KeyboardState = new KeyboardState();
        source.GamepadState = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, Buttons.None);
        session.InputManager.Update();
        scene.Update(1f / 60f, playModeActive: true);
    }

    [Fact]
    public void MaskDefaultsAreInertAndSerializable()
    {
        var mask = new UIMaskComponent();
        Assert.False(mask.RaycastTarget);
        Assert.True(mask.IsActive);

        var (scene, _, _, canvas) = CreateScene();
        var element = SpawnRect(scene, canvas.gameObject, "Element", 10f, 20f, 30f, 30f)
            .AddComponent<TestElement>();

        // No mask authored: clip is null (legacy render/hit-test paths).
        var layout = UICanvasScreenLayout.Legacy(new Rectangle(0, 0, 320, 240));
        Assert.Null(UIMaskComponent.ComputeClipRect(element, Vector2.Zero, layout));

        var configured = new UIMaskComponent { IsActive = false, RaycastTarget = true };
        var exported = ComponentSerializer.ExportComponent(configured);
        var restored = new UIMaskComponent();
        ComponentSerializer.ImportComponent(restored, exported);
        Assert.False(restored.IsActive);
        Assert.True(restored.RaycastTarget);
    }

    [Fact]
    public void MaskClipRectResolvesOwnRectAndIntersectsNestedMasks()
    {
        var (scene, _, _, canvas) = CreateScene();
        var layout = UICanvasScreenLayout.Legacy(new Rectangle(0, 0, 320, 240));

        var outerGo = SpawnRect(scene, canvas.gameObject, "OuterMask", 10f, 20f, 100f, 50f);
        var outer = outerGo.AddComponent<UIMaskComponent>();

        var element = SpawnRect(scene, outerGo, "Element", 0f, 0f, 20f, 20f).AddComponent<TestElement>();
        Assert.Equal(new Rectangle(10, 20, 100, 50),
            UIMaskComponent.ComputeClipRect(element, Vector2.Zero, layout));

        var innerGo = SpawnRect(scene, outerGo, "InnerMask", 50f, 10f, 100f, 100f);
        innerGo.AddComponent<UIMaskComponent>();
        element.gameObject!.SetParent(innerGo);

        // Outer (10,20,100,50) ∩ inner (50,10,100,100) = (50,20,60,50).
        Assert.Equal(new Rectangle(50, 20, 60, 50),
            UIMaskComponent.ComputeClipRect(element, Vector2.Zero, layout));

        // Inactive masks stop clipping.
        outer.IsActive = false;
        Assert.Equal(new Rectangle(50, 10, 100, 100),
            UIMaskComponent.ComputeClipRect(element, Vector2.Zero, layout));
    }

    [Fact]
    public void MaskClipsPointerHitTesting()
    {
        var (scene, source, session, canvas) = CreateScene();

        // Mask covers 0..50 × 0..50; element extends past the right edge.
        var maskGo = SpawnRect(scene, canvas.gameObject, "Mask", 0f, 0f, 50f, 50f);
        maskGo.AddComponent<UIMaskComponent>();

        var element = SpawnRect(scene, maskGo, "Element", 40f, 10f, 20f, 20f)
            .AddComponent<TestElement>();
        canvas.ReloadChildren();

        // Inside the element rect but outside the mask: not hovered/clicked.
        Tick(scene, source, session, new Vector2(55f, 20f), true);
        Assert.False(element.isHovered);
        Assert.False(element.isClicked);
        Tick(scene, source, session, new Vector2(400f, 300f), false);

        // Inside both rect and mask: click works.
        Tick(scene, source, session, new Vector2(45f, 20f), true);
        Assert.True(element.isClicked);
        Tick(scene, source, session, new Vector2(400f, 300f), false);
    }
}

/// <summary>
/// Real-render verification that the mask clips canvas sprites, labels,
/// text-field overlays and widget overlays, while leaving unauthored scenes
/// untouched.
/// </summary>
[Collection(DeviceCollection.Name)]
public sealed class UIMaskRenderTests : IDisposable
{
    private readonly PixelGoldenTests.DeviceFixture _fixture;
    private readonly GraphicsDevice _device;
    private readonly SpriteBatch _batch;
    private readonly Viewport _viewportAtStart;

    private const int W = 320;
    private const int H = 240;

    public UIMaskRenderTests(PixelGoldenTests.DeviceFixture fixture)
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

    private static Texture2D SolidTexture(GraphicsDevice device, int width, int height, Color color)
    {
        var texture = new Texture2D(device, width, height);
        var pixels = new Color[width * height];
        Array.Fill(pixels, color);
        texture.SetData(pixels);
        return texture;
    }

    private static SpriteFont MakeFont(GraphicsDevice device)
    {
        const string glyphSet = " ABZabz";
        var texture = new Texture2D(device, 8, 8);
        texture.SetData(Enumerable.Range(0, 64).Select(_ => Color.White).ToArray());

        var characters = glyphSet.ToList();
        var bounds = characters.Select(_ => new Rectangle(0, 0, 8, 8)).ToList();
        var cropping = characters.Select(_ => new Rectangle(0, 0, 0, 10)).ToList();
        var kerning = characters.Select(_ => new Vector3(0f, 4f, 0f)).ToList();
        return new SpriteFont(texture, bounds, cropping, characters, 10, 0f, kerning, null);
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
    public void CanvasRender_SpriteIsClippedToMask()
    {
        var (canvas, scene) = CreateCanvasScene();

        var maskGo = SpawnRect(scene, canvas.gameObject, "Mask", 10f, 10f, 40f, 40f);
        maskGo.AddComponent<UIMaskComponent>();

        var spriteGo = SpawnRect(scene, maskGo, "Sprite", 30f, 10f, 40f, 40f);
        spriteGo.AddComponent<BareElement>();
        var sprite = spriteGo.AddComponent<SpriteComponent>();
        sprite.OverrideTexture = SolidTexture(_device, 16, 16, Color.White);
        sprite.Colour = new Vector3(255f, 255f, 255f);
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.Equal(Color.White, ReadPixel(35, 20)); // inside mask and sprite
        Assert.Equal(Color.Black, ReadPixel(55, 20)); // inside sprite, outside mask
    }

    [Fact]
    public void CanvasRender_LabelOutsideMaskIsCulled()
    {
        var (canvas, scene) = CreateCanvasScene();

        var maskGo = SpawnRect(scene, canvas.gameObject, "Mask", 100f, 100f, 50f, 50f);
        maskGo.AddComponent<UIMaskComponent>();

        var labelGo = SpawnRect(scene, maskGo, "Label", 10f, 10f, 64f, 16f);
        var label = labelGo.AddComponent<LabelComponent>();
        label.Text = "A";
        label.TextSize = 48f;
        label.Font = MakeFont(_device);
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.False(ReadBackBuffer().Any(p => p == Color.White),
            "label fully outside the mask must not render");

        // Moving it inside the mask makes it visible.
        labelGo.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(110f, 110f);
        RenderCanvas(canvas);
        Assert.True(ReadBackBuffer().Any(p => p == Color.White),
            "label inside the mask should render");
    }

    [Fact]
    public void CanvasRender_TextFieldCaretIsClippedToMask()
    {
        var (canvas, scene) = CreateCanvasScene();

        var maskGo = SpawnRect(scene, canvas.gameObject, "Mask", 0f, 0f, 30f, 100f);
        maskGo.AddComponent<UIMaskComponent>();

        var fieldGo = SpawnRect(scene, maskGo, "Field", 40f, 10f, 100f, 20f);
        var field = fieldGo.AddComponent<UITextFieldComponent>();
        field.Font = MakeFont(_device);
        field.TextSize = 48f;
        canvas.FocusedElement = field;
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.False(ReadBackBuffer().Any(p => p == Color.White),
            "focused caret outside the mask must be clipped");

        fieldGo.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(20f, 10f);
        RenderCanvas(canvas);
        Assert.Equal(Color.White, ReadPixel(20, 15));
    }

    [Fact]
    public void CanvasRender_WidgetOverlayIsClippedToMask()
    {
        var (canvas, scene) = CreateCanvasScene();

        var maskGo = SpawnRect(scene, canvas.gameObject, "Mask", 0f, 0f, 40f, 40f);
        maskGo.AddComponent<UIMaskComponent>();

        var barGo = SpawnRect(scene, maskGo, "Bar", 20f, 10f, 60f, 20f);
        var bar = barGo.AddComponent<UIProgressBarComponent>();
        bar.Min = 0f;
        bar.Max = 1f;
        bar.Value = 1f;
        bar.FillColor = new Vector3(255f, 255f, 255f);
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.Equal(Color.White, ReadPixel(30, 15)); // fill inside mask
        Assert.Equal(Color.Black, ReadPixel(50, 15)); // fill outside mask (right of 40)
    }

    [Fact]
    public void CanvasRender_UnauthoredMaskSceneStillRenders()
    {
        var (canvas, scene) = CreateCanvasScene();

        var spriteGo = SpawnRect(scene, canvas.gameObject, "Sprite", 30f, 10f, 40f, 40f);
        spriteGo.AddComponent<BareElement>();
        var sprite = spriteGo.AddComponent<SpriteComponent>();
        sprite.OverrideTexture = SolidTexture(_device, 16, 16, Color.White);
        sprite.Colour = new Vector3(255f, 255f, 255f);
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.Equal(Color.White, ReadPixel(55, 20));
    }

    private sealed class BareElement : UIElementComponent { }

    private sealed class StubServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
