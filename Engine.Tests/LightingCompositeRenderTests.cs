using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.IO;
using Xunit;
using Color = Microsoft.Xna.Framework.Color;

namespace Engine.Tests;

/// <summary>
/// Headless regression for the lighting composite (template 25 §9): boots the
/// shared hidden-window DesktopGL device, renders a scene with light
/// components directly into the BACK BUFFER (both hosts render there — the
/// golden harness's capture target would hide the composite, because
/// LightingSystem.SetRenderTarget(null) re-binds the back buffer mid-pass),
/// and asserts the multiplied pixels.
///
/// Pinned root causes (both MonoGame DesktopGL discard semantics):
/// 1. GraphicsDevice.ApplyRenderTargets clears the back buffer on every
///    SetRenderTarget(null) when PresentationParameters.RenderTargetUsage is
///    DiscardContents (the default) — the pass unbinds its lightmap after the
///    host batch drew the scene, so without the LightingSystem's
///    PreserveContents opt-out the whole frame rendered black whenever any
///    light component existed.
/// 2. The engine-owned lightmap target must also hold its contents across
///    binds: the static-light reuse path re-binds the target without
///    re-accumulating, and a DiscardContents bind blanks it (second frame
///    black, lightmap 0).
/// No-lights scenes never touch render targets (and a 0-lights transition
/// releases them), so those pixels stay byte-identical to the pre-lighting
/// frame.
/// </summary>
[Collection(DeviceCollection.Name)]
public sealed class LightingCompositeRenderTests
{
    private const int Width = 320;
    private const int Height = 240;

    // Per-channel byte slack for GPU rounding (same slack as the goldens).
    private const int ChannelTolerance = 2;

    private readonly PixelGoldenTests.DeviceFixture _fixture;

    public LightingCompositeRenderTests(PixelGoldenTests.DeviceFixture fixture) => _fixture = fixture;

    [Fact]
    public void Composite_MultipliesAccumulatedLightmap_OverScene()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        SpawnSprite(scene, red, 96f, 80f);

        var ambient = scene.Spawn("Light", 160f, 120f).AddComponent<AmbientLight2D>();
        ambient.Color = Vector3.One;
        ambient.Intensity = 0.2f; // Unlit lightmap ≈ 51/255; the composite must darken to 128·51/255 ≈ 26.

        scene.Update(1f / 60f);
        var pixels = RenderToBackBuffer(scene, device, transformMatrix: null);

        // Gray 128 background × 51/255 → 26 (was: full black before the fix).
        AssertClose(26, pixels[2 * Width + 2].R);
        // Red sprite × 51/255 → (51, 0, 0) (was: black).
        var sprite = pixels[80 * Width + 96];
        AssertClose(51, sprite.R);
        AssertClose(0, sprite.G);
        AssertClose(0, sprite.B);

        scene.Systems.GetSystem<LightingSystem>()?.Dispose();
    }

    [Fact]
    public void Composite_StaticLightReuse_SecondFrameNotBlack()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        SpawnSprite(scene, red, 96f, 80f);

        var ambient = scene.Spawn("Light", 160f, 120f).AddComponent<AmbientLight2D>();
        ambient.Color = Vector3.One;
        ambient.Intensity = 0.2f;
        ambient.Static = true; // Frame 2 reuses the accumulated lightmap (no re-accumulation).

        scene.Update(1f / 60f);
        var frame1 = RenderToBackBuffer(scene, device, transformMatrix: null);
        var frame2 = RenderToBackBuffer(scene, device, transformMatrix: null);

        // The reuse path re-binds the lightmap target without drawing into it;
        // a DiscardContents bind blanks it and composites the scene to black.
        AssertClose(26, frame1[2 * Width + 2].R);
        AssertClose(26, frame2[2 * Width + 2].R);
        AssertClose(51, frame2[80 * Width + 96].R);

        scene.Systems.GetSystem<LightingSystem>()?.Dispose();
    }

    [Fact]
    public void PointLight_AddsAroundCenter_UnderCameraView()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        SpawnSprite(scene, red, 96f, 80f);

        var ambient = scene.Spawn("Light", 160f, 120f).AddComponent<AmbientLight2D>();
        ambient.Color = Vector3.One;
        ambient.Intensity = 0.2f;
        ambient.Static = true;

        var point = scene.Spawn("Light", 160f, 120f).AddComponent<PointLight2D>();
        point.Color = new Vector3(1f, 1f, 0f);
        point.Intensity = 2f;
        point.Radius = 96f;
        point.Static = true;

        scene.Update(1f / 60f);

        // Non-identity camera view like an editor/authored camera: world
        // (160,120) → screen (260,190) under translate(48,32)·scale(1.25).
        var view = Matrix.CreateTranslation(48f, 32f, 0f) * Matrix.CreateScale(1.25f);
        var pixels = RenderToBackBuffer(scene, device, view);

        AssertClose(26, pixels[10 * Width + 10].R);
        var litCenter = pixels[190 * Width + 260];
        // Additive yellow over the 26-gray floor, clamped: R 26+255→255 at the
        // exact center is inside the falloff's brightest ring; assert the
        // center is clearly brighter than the unlit floor on R and G.
        Assert.True(litCenter.R > 60, $"light center R={litCenter.R}");
        Assert.True(litCenter.G > 60, $"light center G={litCenter.G}");
        Assert.True(litCenter.B <= ChannelTolerance + 26, $"light center B={litCenter.B}");

        scene.Systems.GetSystem<LightingSystem>()?.Dispose();
    }

    [Fact]
    public void AllLightsDisabled_LightMapTextureObservesNull_FrameUnchanged()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        SpawnSprite(scene, red, 96f, 80f);

        var ambient = scene.Spawn("Light", 160f, 120f).AddComponent<AmbientLight2D>();
        ambient.Color = Vector3.One;
        ambient.Intensity = 0.2f;

        scene.Update(1f / 60f);
        var frame1 = RenderToBackBuffer(scene, device, transformMatrix: null);
        AssertClose(26, frame1[2 * Width + 2].R);

        // All lights gone: the pass must release the lightmap so
        // LightMapTexture observes null and the EngineLightMap binder falls
        // back to its white fully-lit texture instead of the stale lightmap
        // of the previously lit scene.
        ambient.isEnabled = false;
        scene.Update(1f / 60f);
        var frame2 = RenderToBackBuffer(scene, device, transformMatrix: null);

        var lighting = scene.Systems.GetSystem<LightingSystem>();
        Assert.Null(lighting!.LightMapTexture);

        // No composite ran after the transition; the frame keeps the
        // pre-lighting pixels exactly.
        Assert.Equal(Color.Gray, frame2[2 * Width + 2]);
        Assert.Equal(Color.Red, frame2[80 * Width + 96]);

        scene.Systems.GetSystem<LightingSystem>()?.Dispose();
    }

    [Fact]
    public void NoLights_FrameByteIdentical_UnchangedBehavior()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        SpawnSprite(scene, red, 96f, 80f);
        // No light components: the lighting pass early-returns and never
        // touches render targets, so the frame must keep the pre-lighting
        // pixels exactly (the composite is never drawn).
        scene.Update(1f / 60f);
        var pixels = RenderToBackBuffer(scene, device, transformMatrix: null);

        Assert.Equal(Color.Gray, pixels[2 * Width + 2]);
        Assert.Equal(Color.Red, pixels[80 * Width + 96]);
    }

    // --- shared harness -----------------------------------------------------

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

    private static void SpawnSprite(GameScene scene, Texture2D texture, float x, float y)
    {
        var entity = scene.Spawn("Sprite", x, y);
        entity.AddComponent<SpriteComponent>().OverrideTexture = texture;
        entity.GetComponent<TransformComponent>()!.Scale = Vector2.One;
    }

    /// <summary>
    /// Mirrors the desktop/editor hosts: the game area is drawn straight into
    /// the back buffer (gray fill, then the scene passes) and the pixels are
    /// read back with GetBackBufferData. The lighting pass unbinds its render
    /// targets mid-pass (SetRenderTarget(null)), so a bound capture target
    /// would silently miss the composite and later draws.
    /// </summary>
    private Color[] RenderToBackBuffer(GameScene scene, GraphicsDevice device, Matrix? transformMatrix)
    {
        device.Viewport = new Viewport(0, 0, Width, Height);
        device.Clear(Color.Black);

        var content = new ContentManager(new GameServiceContainer(), AppContext.BaseDirectory);
        var spriteBatch = new SpriteBatch(device);
        spriteBatch.Begin(samplerState: SamplerState.PointClamp);
        spriteBatch.Draw(_fixture.FillTexture, new Rectangle(0, 0, Width, Height), Color.Gray);
        spriteBatch.End();

        var batchState = new SpriteBatchState { SamplerState = SamplerState.PointClamp, TransformMatrix = transformMatrix };
        spriteBatch.Begin(samplerState: SamplerState.PointClamp, transformMatrix: transformMatrix);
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

    private static void AssertClose(int expected, int actual)
        => Assert.True(Math.Abs(expected - actual) <= ChannelTolerance,
            $"expected ≈{expected} (±{ChannelTolerance}), actual {actual}");
}
