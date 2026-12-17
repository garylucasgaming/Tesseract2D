using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.IO;
using System.Reflection;
using Xunit;
using Color = Microsoft.Xna.Framework.Color;

namespace Engine.Tests;

/// <summary>
/// Shared device collection: every class joining it runs sequentially against
/// ONE <see cref="PixelGoldenTests.DeviceFixture"/>, so SDL boots exactly once
/// per test run (a second SDL boot corrupts MonoGame's static GL state — see
/// the fixture summary). Collection members also cannot run in parallel
/// against the single device.
/// </summary>
[CollectionDefinition(Name)]
public sealed class DeviceCollection : ICollectionFixture<PixelGoldenTests.DeviceFixture>
{
    public const string Name = "pixel-golden-device";
}

/// <summary>
/// Pixel acceptance for the viewport render path (Alpha A14–A17 follow-up):
/// boots a real MonoGame DesktopGL <see cref="GraphicsDevice"/> (hidden
/// window, no frame loop), renders a deterministic scene into a fixed-size
/// <see cref="RenderTarget2D"/>, and compares the extracted pixels against
/// golden PNGs in TestAssets/PixelGoldens. Replaces manual eyeballing of
/// rendering changes.
///
/// Determinism rules: fixed backbuffer/RT size, integer sprite placement,
/// solid-color textures generated programmatically (no content pipeline),
/// one fixed-delta update pass per render, no time-dependent systems. The
/// goldens were captured on the development machine — exact-machine
/// comparison with a small per-channel tolerance; regenerate after an
/// intentional rendering change (see <see cref="UpdateGoldensEnv"/>).
///
/// Failure output: actual + red-highlighted diff PNGs are written to
/// T2D_PIXEL_GOLDEN_FAILURE_DIR (default: %TEMP%/T2D-PixelGoldenFailures).
/// </summary>
[Collection(DeviceCollection.Name)]
public sealed class PixelGoldenTests
{
    /// <summary>Set to "1" to rewrite the golden PNGs from the current render.</summary>
    private const string UpdateGoldensEnv = "T2D_UPDATE_PIXEL_GOLDENS";

    private const int BackBufferWidth = 320;
    private const int BackBufferHeight = 240;

    // Per-channel byte slack for GPU rounding differences between runs.
    private const int ChannelTolerance = 2;

    private readonly DeviceFixture _fixture;

    public PixelGoldenTests(DeviceFixture fixture) => _fixture = fixture;

    /// <summary>
    /// Owns the GraphicsDevice for the whole pixel-golden class: DesktopGL
    /// needs SDL video + a hidden SdlGameWindow, and both the display-mode
    /// query and the GL-context creation resolve SdlGameWindow.Instance. A
    /// bare Game constructor boots SDLGamePlatform (SDL_Init + hidden
    /// window) without running the frame loop; its internal CreateWindow
    /// rebuild is invoked so the hidden window can host a GL context.
    ///
    /// The fixture is a SHARED COLLECTION fixture (see
    /// <see cref="DeviceCollection"/>) — every class that needs the device
    /// joins that collection, because booting/rebooting SDL per class/fixture
    /// corrupts MonoGame's static GL state (AccessViolationException on the
    /// second boot), and a device kept alive for the whole process
    /// interferes with later tests unless every GPU resource it created is
    /// explicitly disposed (see the LightingSystem note in Render).
    /// </summary>
    public sealed class DeviceFixture : IDisposable
    {
        private static readonly object DeviceLock = new();

        private Game? _hostWindow;
        private GraphicsDevice? _device;
        private Texture2D? _fillTexture;

        /// <summary>Lazily booted once per fixture; disposed with the fixture.</summary>
        public GraphicsDevice Device
        {
            get
            {
                lock(DeviceLock)
                {
                    if(_device == null)
                    {
                        _hostWindow = new Game();
                        _hostWindow.Window
                            .GetType()
                            .GetMethod("CreateWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(_hostWindow.Window, null);
                        _device = new GraphicsDevice(
                            GraphicsAdapter.DefaultAdapter,
                            GraphicsProfile.HiDef,
                            new PresentationParameters
                            {
                                BackBufferWidth = BackBufferWidth,
                                BackBufferHeight = BackBufferHeight,
                                BackBufferFormat = SurfaceFormat.Color,
                                DepthStencilFormat = DepthFormat.Depth24,
                                DeviceWindowHandle = IntPtr.Zero,
                            });
                    }
                    return _device;
                }
            }
        }

        /// <summary>1x1 white fill for the game-area background (the desktop host does the same).</summary>
        public Texture2D FillTexture
        {
            get
            {
                lock(DeviceLock)
                {
                    if(_fillTexture == null || _fillTexture.IsDisposed)
                    {
                        _fillTexture = new Texture2D(Device, 1, 1);
                        _fillTexture.SetData([Color.White]);
                    }
                    return _fillTexture;
                }
            }
        }

        public void Dispose()
        {
            lock(DeviceLock)
            {
                _fillTexture?.Dispose();
                _fillTexture = null;
                _device?.Dispose();
                _device = null;
                _hostWindow?.Dispose();
                _hostWindow = null;
            }
        }
    }

    // Deterministic fixture root shared with the other headless-host tests.
    private static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");

    private static string GoldenDirectory => Path.Combine(AppContext.BaseDirectory, "TestAssets", "PixelGoldens");

    private static string FailureDirectory => Environment.GetEnvironmentVariable("T2D_PIXEL_GOLDEN_FAILURE_DIR")
        ?? Path.Combine(Path.GetTempPath(), "T2D-PixelGoldenFailures");

    // --- golden cases -------------------------------------------------------

    [Fact]
    public void SpriteDraw_PositionTintScale_MatchesGolden()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        using var white = SolidTexture(device, 16, 16, Color.White);

        // Position: a plain red 16x16 block at (32, 32).
        var positioned = SpawnSprite(scene, red, 32f, 32f);
        positioned.GetComponent<TransformComponent>()!.Scale = new Vector2(1f, 1f);

        // Tint: white texture multiplied by SpriteComponent.Colour.
        var tinted = SpawnSprite(scene, white, 96f, 32f);
        tinted.GetComponent<SpriteComponent>()!.Colour = new Vector3(0f, 0f, 255f);
        tinted.GetComponent<TransformComponent>()!.Scale = new Vector2(1f, 1f);

        // Scale: 16x16 texture drawn through a 2x transform scale.
        var scaled = SpawnSprite(scene, red, 160f, 32f);
        scaled.GetComponent<TransformComponent>()!.Scale = new Vector2(2f, 2f);

        // SpriteRenderSystem hooks sprites during the update pass; without one
        // frame the render pass sees no hooked sprites.
        scene.Update(1f / 60f);

        using var target = Render(scene, letterboxTarget: null);
        CompareToGolden("sprite-position-tint-scale", target);
    }

    [Fact]
    public void TransformHierarchy_ParentChildOffset_MatchesGolden()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var red = SolidTexture(device, 16, 16, Color.Red);
        using var white = SolidTexture(device, 16, 16, Color.White);

        // Root at (48, 144); child offset +32 in X lands at (80, 144); the
        // grandchild offsets +32 in Y and lands at (80, 176). World
        // positions are resolved by TransformSystem during the update pass.
        var root = SpawnSprite(scene, red, 48f, 144f);
        root.GetComponent<TransformComponent>()!.Scale = new Vector2(1f, 1f);
        var child = SpawnSprite(scene, white, parent: root);
        child.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(32f, 0f);
        child.GetComponent<TransformComponent>()!.Scale = new Vector2(1f, 1f);
        child.GetComponent<SpriteComponent>()!.Colour = new Vector3(0f, 255f, 0f);
        var grandchild = SpawnSprite(scene, white, parent: child);
        grandchild.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(0f, 32f);
        grandchild.GetComponent<TransformComponent>()!.Scale = new Vector2(1f, 1f);
        grandchild.GetComponent<SpriteComponent>()!.Colour = new Vector3(0f, 0f, 255f);

        scene.Update(1f / 60f);

        using var target = Render(scene, letterboxTarget: null);
        CompareToGolden("transform-hierarchy", target);
    }

    [Fact]
    public void Letterbox_GameViewport_MatchesGolden()
    {
        var device = _fixture.Device;
        var scene = NewScene();
        using var green = SolidTexture(device, 16, 16, Color.Green);
        var sprite = SpawnSprite(scene, green, 48f, 40f);
        sprite.GetComponent<TransformComponent>()!.Scale = new Vector2(1f, 1f);
        scene.Update(1f / 60f);

        // 200x120 authored resolution in a 320x240 host: the fit rectangle
        // is 320x192 centered vertically (y=24), leaving black bars. The
        // sprite sits inside the game viewport, not the bars.
        using var target = Render(scene, letterboxTarget: (200, 120));
        CompareToGolden("letterbox-viewport", target);
    }

    // --- device + scene harness ---------------------------------------------

    private static GameScene NewScene()
    {
        var context = new EngineContext { CurrentProjectRoot = FixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameScene(context, session: session);
    }

    private static Texture2D SolidTexture(GraphicsDevice device, int width, int height, Color color)
    {
        var texture = new Texture2D(device, width, height);
        var pixels = new Color[width * height];
        for(var index = 0; index < pixels.Length; index++)
            pixels[index] = color;
        texture.SetData(pixels);
        return texture;
    }

    private static GameObject SpawnSprite(GameScene scene, Texture2D texture, float x, float y)
    {
        var entity = scene.Spawn("Sprite", x, y);
        var sprite = entity.AddComponent<SpriteComponent>();
        // Runtime-only override wins over authored state; no content pipeline
        // pass runs because the fixture project is not "loaded".
        sprite.OverrideTexture = texture;
        return entity;
    }

    private static GameObject SpawnSprite(GameScene scene, Texture2D texture, GameObject parent)
    {
        var entity = scene.Spawn("Sprite", parent);
        entity.AddComponent<SpriteComponent>().OverrideTexture = texture;
        return entity;
    }

    /// <summary>
    /// Mirrors <see cref="Engine.Desktop.Host.MonoGameFrameRenderer.Render"/>:
    /// black letterbox clear, opaque-black game-area fill (scenes here have no
    /// authored camera), then the scene's own render passes with the same
    /// PointClamp sampler the desktop host uses.
    /// </summary>
    private RenderTarget2D Render(GameScene scene, (int Width, int Height)? letterboxTarget)
    {
        var device = _fixture.Device;
        var target = new RenderTarget2D(
            device, BackBufferWidth, BackBufferHeight, false, SurfaceFormat.Color, DepthFormat.None,
            0, RenderTargetUsage.PreserveContents);

        var fullViewport = new Viewport(0, 0, BackBufferWidth, BackBufferHeight);
        var gameViewport = letterboxTarget is { } resolution
            ? ToViewport(ViewportLayout.Fit(BackBufferWidth, BackBufferHeight, resolution.Width, resolution.Height))
            : fullViewport;

        device.SetRenderTarget(target);
        device.Viewport = fullViewport;
        device.Clear(Color.Black);

        device.Viewport = gameViewport;
        // Empty content root: nothing loads, matching the desktop host's pass-through.
        var content = new ContentManager(new GameServiceContainer(), AppContext.BaseDirectory);
        using var spriteBatch = new SpriteBatch(device);
        spriteBatch.Begin(samplerState: SamplerState.PointClamp);
        try
        {
            // The fill texture must outlive this batch: SpriteBatch flushes at
            // End(), so a texture disposed here would be dead at flush time.
            var fill = _fixture.FillTexture;
            spriteBatch.Draw(fill, new Rectangle(0, 0, gameViewport.Width, gameViewport.Height), Color.Black);

            scene.Render(spriteBatch, content);
            var playBatchState = new SpriteBatchState { SamplerState = SamplerState.PointClamp };
            scene.Systems.Render(spriteBatch, content, playBatchState);
            scene.Systems.RenderUI(spriteBatch, content, UISpace.World);
            spriteBatch.End();

            spriteBatch.Begin(samplerState: SamplerState.PointClamp);
            scene.Systems.RenderUI(spriteBatch, content, UISpace.Screen);
            spriteBatch.End();

            // The lighting composite allocates its own render targets on first
            // render. Without an explicit dispose they are only finalized, and
            // a MonoGame finalizer queues through Threading.BlockOnUIThread —
            // a game-loop call that never runs in a test process, which leaves
            // the finalizer thread permanently blocked (observed as unrelated
            // tests hanging in GC.WaitForPendingFinalizers).
            scene.Systems.GetSystem<LightingSystem>()?.Dispose();
        }
        finally
        {
            device.SetRenderTarget(null);
        }

        return target;
    }

    private static Viewport ToViewport(Rectangle rectangle) => new(
        rectangle.X, rectangle.Y, Math.Max(1, rectangle.Width), Math.Max(1, rectangle.Height));

    // --- golden comparison --------------------------------------------------

    private static void CompareToGolden(string name, RenderTarget2D target)
    {
        var pixels = new Color[BackBufferWidth * BackBufferHeight];
        target.GetData(pixels);
        var rgba = new byte[pixels.Length * 4];
        for(var index = 0; index < pixels.Length; index++)
        {
            rgba[index * 4 + 0] = pixels[index].R;
            rgba[index * 4 + 1] = pixels[index].G;
            rgba[index * 4 + 2] = pixels[index].B;
            rgba[index * 4 + 3] = pixels[index].A;
        }

        var goldenPath = Path.Combine(GoldenDirectory, $"{name}.png");
        if(IsUpdateMode())
        {
            Directory.CreateDirectory(GoldenDirectory);
            PngStoreCodec.Write(goldenPath, BackBufferWidth, BackBufferHeight, rgba);
            return;
        }

        Assert.True(
            File.Exists(goldenPath),
            $"Pixel golden '{goldenPath}' is missing. Run the test once with {UpdateGoldensEnv}=1 to capture it.");

        var (goldenWidth, goldenHeight, goldenRgba) = PngStoreCodec.Read(goldenPath);
        if(goldenWidth != BackBufferWidth || goldenHeight != BackBufferHeight)
        {
            Assert.Fail(
                $"Pixel golden '{goldenPath}' is {goldenWidth}x{goldenHeight} but the render is " +
                $"{BackBufferWidth}x{BackBufferHeight}. Regenerate with {UpdateGoldensEnv}=1.");
        }

        var firstMismatch = FindFirstMismatch(rgba, goldenRgba, out var diffMask);
        if(firstMismatch >= 0)
        {
            var artifacts = WriteFailureArtifacts(name, rgba, goldenRgba, diffMask);
            var pixel = (firstMismatch / 4) % BackBufferWidth;
            var line = (firstMismatch / 4) / BackBufferWidth;
            Assert.Fail(
                $"Pixel golden mismatch in '{goldenPath}' at ({pixel}, {line}): " +
                $"actual {DescribePixel(rgba, firstMismatch)} vs expected {DescribePixel(goldenRgba, firstMismatch)} " +
                $"(per-channel tolerance {ChannelTolerance}). " +
                $"Actual/diff images written to {artifacts}. " +
                $"If the change is intentional, regenerate with {UpdateGoldensEnv}=1.");
        }
    }

    private static bool IsUpdateMode()
    {
        var value = Environment.GetEnvironmentVariable(UpdateGoldensEnv);
        return value is "1" or "true";
    }

    /// <summary>Returns the byte offset of the first out-of-tolerance pixel, or -1; fills the diff mask.</summary>
    private static int FindFirstMismatch(byte[] actual, byte[] expected, out bool[] diffMask)
    {
        diffMask = new bool[actual.Length / 4];
        for(var pixelIndex = 0; pixelIndex < diffMask.Length; pixelIndex++)
        {
            for(var channel = 0; channel < 4; channel++)
            {
                var offset = pixelIndex * 4 + channel;
                if(Math.Abs(actual[offset] - expected[offset]) > ChannelTolerance)
                {
                    diffMask[pixelIndex] = true;
                    return offset;
                }
            }
        }
        return -1;
    }

    private static string DescribePixel(byte[] rgba, int offset)
        => $"RGBA({rgba[offset]}, {rgba[offset + 1]}, {rgba[offset + 2]}, {rgba[offset + 3]})";

    /// <summary>Writes the actual render and a red-highlighted diff image for inspection.</summary>
    private static string WriteFailureArtifacts(string name, byte[] actual, byte[] expected, bool[] diffMask)
    {
        Directory.CreateDirectory(FailureDirectory);

        var width = BackBufferWidth;
        var height = BackBufferHeight;
        // Dimmed actual render with mismatched pixels painted red for context.
        var diff = new byte[actual.Length];
        for(var pixelIndex = 0; pixelIndex < diffMask.Length; pixelIndex++)
        {
            var offset = pixelIndex * 4;
            if(diffMask[pixelIndex])
            {
                diff[offset + 0] = 255;
                diff[offset + 1] = (byte)(actual[offset + 1] / 4);
                diff[offset + 2] = (byte)(actual[offset + 2] / 4);
                diff[offset + 3] = 255;
            }
            else
            {
                diff[offset + 0] = (byte)(actual[offset + 0] / 4);
                diff[offset + 1] = (byte)(actual[offset + 1] / 4);
                diff[offset + 2] = (byte)(actual[offset + 2] / 4);
                diff[offset + 3] = 255;
            }
        }

        var actualPath = Path.Combine(FailureDirectory, $"{name}-actual.png");
        var diffPath = Path.Combine(FailureDirectory, $"{name}-diff.png");
        PngStoreCodec.Write(actualPath, width, height, actual);
        PngStoreCodec.Write(diffPath, width, height, diff);
        return FailureDirectory;
    }
}

