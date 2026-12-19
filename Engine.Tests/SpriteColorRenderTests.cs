using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.IO;
using Xunit;
using Color = Microsoft.Xna.Framework.Color;

namespace Engine.Tests;

/// <summary>
/// Pixel/color acceptance for the sprite color contract (template plan 35 §2.2):
/// SpriteComponent.Colour is a serialized 0–255 byte RGB triple, but the world
/// (SpriteRenderSystem) and UI (UICanvasComponent) renderers used to pass those
/// byte values straight into MonoGame's Color(float, float, float) ctor, which
/// interprets its inputs as normalized 0–1 and clamps — so authored tints like
/// (255, 118, 105) saturated to white. Both paths now route through the
/// centralized SpriteColor conversion (via SpriteComponent.ToRenderColor).
///
/// These tests render into the real back buffer (shared hidden-window DesktopGL
/// device, same harness as LightingCompositeRenderTests) and assert the actual
/// on-screen pixels, not just entity configuration.
/// </summary>
[Collection(DeviceCollection.Name)]
public sealed class SpriteColorRenderTests
{
    private const int Width = 320;
    private const int Height = 240;

    // Per-channel byte slack for GPU rounding (same slack as the goldens).
    private const int ChannelTolerance = 2;

    private readonly PixelGoldenTests.DeviceFixture _fixture;

    public SpriteColorRenderTests(PixelGoldenTests.DeviceFixture fixture) => _fixture = fixture;

    // The authored tint from the plan: byte-backed (255, 118, 105). Through the
    // old saturated path this rendered as pure white on a white texture; the
    // fixed path must reproduce it exactly.
    private static readonly Vector3 AuthoredTint = new(255f, 118f, 105f);

    // Bare UI element: satisfies the canvas's child-element collection without
    // needing sprite/label loads (same trick as UIBuildCounterTests).
    public sealed class BareUiElementComponent : UIElementComponent
    {
    }

    // --- conversion contract -------------------------------------------------

    [Fact]
    public void ToRenderColor_MapsByteContractToNormalizedFloatCtor()
    {
        var sprite = new SpriteComponent
        {
            Colour = AuthoredTint,
        };

        // Equivalent to new Color(255/255f, 118/255f, 105/255f) — the values the
        // normalized float ctor must receive to reproduce the authored tint.
        var expected = new Color(1f, 118f / 255f, 105f / 255f);
        Assert.Equal(expected, sprite.ToRenderColor());
        Assert.Equal(255, sprite.ToRenderColor().A);
    }

    [Fact]
    public void ToRenderColor_DoesNotSaturateToWhite()
    {
        var sprite = new SpriteComponent
        {
            Colour = AuthoredTint,
        };

        // The old `new Color(sv.X, sv.Y, sv.Z)` result for byte values ≥1 was
        // full white — this is the regression this contract forbids.
        var saturated = new Color(255, 255, 255);
        Assert.NotEqual(saturated, sprite.ToRenderColor());
    }

    [Fact]
    public void ToRenderColor_PreservesAuthoredChannels()
    {
        var sprite = new SpriteComponent
        {
            Colour = AuthoredTint,
        };

        var rendered = sprite.ToRenderColor();
        Assert.Equal(255, rendered.R);
        Assert.Equal(118, rendered.G);
        Assert.Equal(105, rendered.B);
    }

    [Fact]
    public void ToRenderColor_WhiteContractStaysUntinted()
    {
        var sprite = new SpriteComponent
        {
            Colour = new Vector3(255f, 255f, 255f),
        };

        Assert.Equal(Color.White, sprite.ToRenderColor());
    }

    [Fact]
    public void SpriteColorHelper_ClampsOutOfRangeChannels()
    {
        Assert.Equal(Color.Black, SpriteColor.FromRgb255(-10f, 0f, -1f));
        Assert.Equal(Color.White, SpriteColor.FromRgb255(300f, 255f, 900f));
    }

    // --- real render: world renderer -----------------------------------------

    [Fact]
    public void WorldRenderer_RendersSerializedByteTint_WithAuthoredColor()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var white = SolidTexture(device, 16, 16, Color.White);
        SpawnSprite(scene, white, 96f, 80f, AuthoredTint);

        scene.Update(1f / 60f);
        var pixels = RenderWorldToBackBuffer(scene, device);

        var spritePixel = pixels[80 * Width + 96];
        AssertClose(255, spritePixel.R);
        AssertClose(118, spritePixel.G);
        AssertClose(105, spritePixel.B);

        // The saturated bug would have produced pure white here.
        Assert.NotEqual(Color.White, spritePixel);
    }

    [Fact]
    public void WorldRenderer_UntintedSprite_RendersWhite()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var white = SolidTexture(device, 16, 16, Color.White);
        SpawnSprite(scene, white, 96f, 80f, new Vector3(255f, 255f, 255f));

        scene.Update(1f / 60f);
        var pixels = RenderWorldToBackBuffer(scene, device);

        Assert.Equal(Color.White, pixels[80 * Width + 96]);
    }

    // --- real render: UI canvas renderer -------------------------------------

    [Fact]
    public void UICanvasRenderer_RendersSerializedByteTint_WithAuthoredColor()
    {
        var device = _fixture.Device;
        var scene = NewScene();

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        canvasGo.AddComponent<UICanvasComponent>();

        var child = scene.Spawn("UiTintSprite", 96f, 80f);
        canvasGo.AddChild(child);
        child.AddComponent<BareUiElementComponent>();
        var sprite = child.AddComponent<SpriteComponent>();
        sprite.isUI = true; // canvas-owned: the world renderer must skip it
        sprite.OverrideTexture = SolidTexture(device, 16, 16, Color.White);
        sprite.Colour = AuthoredTint;
        var transform = child.GetComponent<TransformComponent>()!;
        transform.SizeX = 16f;
        transform.SizeY = 16f;
        transform.Scale = Vector2.One;

        // UIRenderSystem derives its Screen/World canvas split during Update;
        // RenderUI only draws the already-sorted split.
        scene.Update(1f / 60f);
        var pixels = RenderUIToBackBuffer(scene, device);

        var spritePixel = pixels[80 * Width + 96];
        AssertClose(255, spritePixel.R);
        AssertClose(118, spritePixel.G);
        AssertClose(105, spritePixel.B);

        // The saturated bug would have produced pure white here.
        Assert.NotEqual(Color.White, spritePixel);
    }

    // --- shared harness (mirrors LightingCompositeRenderTests) ----------------

    private GameScene NewScene()
    {
        var device = _fixture.Device;
        var context = new EngineContext { CurrentProjectRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts") };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameScene(context, session: session);
    }

    private static Texture2D SolidTexture(GraphicsDevice device, int width, int height, Color color)
    {
        var texture = new Texture2D(device, width, height);
        var pixels = new Color[width * height];
        Array.Fill(pixels, color);
        texture.SetData(pixels);
        return texture;
    }

    private static void SpawnSprite(GameScene scene, Texture2D texture, float x, float y, Vector3 colour)
    {
        var entity = scene.Spawn("Sprite", x, y);
        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.OverrideTexture = texture;
        sprite.Colour = colour;
        entity.GetComponent<TransformComponent>()!.Scale = Vector2.One;
    }

    /// <summary>
    /// Mirrors the desktop/editor hosts: gray fill, then the scene passes drawn
    /// straight into the back buffer; pixels read back with GetBackBufferData.
    /// </summary>
    private Color[] RenderWorldToBackBuffer(GameScene scene, GraphicsDevice device)
    {
        device.Viewport = new Viewport(0, 0, Width, Height);
        device.Clear(Color.Black);

        var content = new ContentManager(new GameServiceContainer(), AppContext.BaseDirectory);
        using var spriteBatch = new SpriteBatch(device);

        var batchState = new SpriteBatchState { SamplerState = SamplerState.PointClamp };
        spriteBatch.Begin(samplerState: SamplerState.PointClamp);
        spriteBatch.Draw(_fixture.FillTexture, new Rectangle(0, 0, Width, Height), Color.Gray);
        try
        {
            scene.Render(spriteBatch, content);
            scene.Systems.Render(spriteBatch, content, batchState);
        }
        finally
        {
            spriteBatch.End();
        }

        var pixels = new Color[Width * Height];
        device.GetBackBufferData(pixels);
        return pixels;
    }

    /// <summary>
    /// UI pass into the back buffer: the canvas draws its children in the same
    /// batch as the hosts do (gray fill first), pixels read back afterwards.
    /// </summary>
    private Color[] RenderUIToBackBuffer(GameScene scene, GraphicsDevice device)
    {
        device.Viewport = new Viewport(0, 0, Width, Height);
        device.Clear(Color.Black);

        var content = new ContentManager(new GameServiceContainer(), AppContext.BaseDirectory);
        using var spriteBatch = new SpriteBatch(device);

        spriteBatch.Begin(samplerState: SamplerState.PointClamp);
        spriteBatch.Draw(_fixture.FillTexture, new Rectangle(0, 0, Width, Height), Color.Gray);
        try
        {
            scene.Systems.RenderUI(spriteBatch, content, UISpace.Screen);
        }
        finally
        {
            spriteBatch.End();
        }

        var pixels = new Color[Width * Height];
        device.GetBackBufferData(pixels);
        return pixels;
    }

    private static void AssertClose(int expected, int actual)
        => Assert.True(Math.Abs(expected - actual) <= ChannelTolerance,
            $"expected ≈{expected} (±{ChannelTolerance}), actual {actual}");
}
