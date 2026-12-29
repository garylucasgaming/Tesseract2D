using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

// Label alignment, overflow (clip/ellipsis), and FitToWidth on the existing
// SpriteFont label pipeline. Defaults stay on the legacy render path.
[Collection(DeviceCollection.Name)]
public sealed class UILabelAlignmentTests : IDisposable
{
    private const int W = 320;
    private const int H = 240;

    private readonly PixelGoldenTests.DeviceFixture _fixture;
    private readonly GraphicsDevice _device;
    private readonly SpriteBatch _batch;
    private readonly Viewport _viewportAtStart;

    public UILabelAlignmentTests(PixelGoldenTests.DeviceFixture fixture)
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

    private static ContentManager TestContent() =>
        new(new StubServiceProvider(), "D:\\Temp\\opencode\\nonexistent-content");

    // Ascending chars: space(32), '.'(46), A(65), B(66), Z(90), a(97), b(98), z(122).
    // Every glyph advances 4px, so MeasureString is exactly 4 * length.
    private const string GlyphSet = " .ABZabz";

    private static SpriteFont MakeFont(GraphicsDevice device, float spacing = 0f, int lineSpacing = 10,
        char? defaultCharacter = null)
    {
        var texture = new Texture2D(device, 8, 8);
        texture.SetData(Enumerable.Range(0, 64).Select(_ => Color.White).ToArray());

        var characters = GlyphSet.ToList();
        var bounds = characters.Select(_ => new Rectangle(0, 0, 8, 8)).ToList();
        var cropping = characters.Select(_ => new Rectangle(0, 0, 0, lineSpacing)).ToList();
        var kerning = characters.Select(_ => new Vector3(0f, 4f, 0f)).ToList();

        return new SpriteFont(texture, bounds, cropping, characters, lineSpacing, spacing, kerning, defaultCharacter);
    }

    // ---- defaults / serialization -----------------------------------------

    [Fact]
    public void Defaults_AreLegacyInert()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AB" };

        Assert.Equal(UITextHorizontalAlignment.Left, label.HorizontalAlignment);
        Assert.Equal(UITextVerticalAlignment.Top, label.VerticalAlignment);
        Assert.Equal(UITextOverflow.Visible, label.TextOverflow);
        Assert.False(label.FitToWidth);
        Assert.False(label.HasCustomTextLayout);
        Assert.Null(label.GetDrawLines(font, 1f, wrapText: false, maxWidthFontUnits: 0f));
    }

    [Fact]
    public void NewAlignmentAndOverflowProperties_RoundTripThroughComponentSerializer()
    {
        var sourceGo = new GameObject();
        var source = sourceGo.AddComponent<LabelComponent>();
        source.HorizontalAlignment = UITextHorizontalAlignment.Center;
        source.VerticalAlignment = UITextVerticalAlignment.Middle;
        source.TextOverflow = UITextOverflow.Ellipsis;
        source.FitToWidth = true;

        var targetGo = new GameObject();
        var target = targetGo.AddComponent<LabelComponent>();
        ComponentSerializer.ImportComponent(target, ComponentSerializer.ExportComponent(source));

        Assert.Equal(UITextHorizontalAlignment.Center, target.HorizontalAlignment);
        Assert.Equal(UITextVerticalAlignment.Middle, target.VerticalAlignment);
        Assert.Equal(UITextOverflow.Ellipsis, target.TextOverflow);
        Assert.True(target.FitToWidth);
    }

    // ---- pure layout math --------------------------------------------------

    [Fact]
    public void AlignmentOffsetMath_CenterMiddle_RightBottom_LeftTop()
    {
        Assert.Equal(new Vector2(35f, 15f), UILabelTextLayout.ComputeAlignmentOffset(
            100f, 40f, 30f, 10f, UITextHorizontalAlignment.Center, UITextVerticalAlignment.Middle));
        Assert.Equal(new Vector2(70f, 30f), UILabelTextLayout.ComputeAlignmentOffset(
            100f, 40f, 30f, 10f, UITextHorizontalAlignment.Right, UITextVerticalAlignment.Bottom));
        Assert.Equal(Vector2.Zero, UILabelTextLayout.ComputeAlignmentOffset(
            100f, 40f, 30f, 10f, UITextHorizontalAlignment.Left, UITextVerticalAlignment.Top));
        // Zero-sized axes do not shift.
        Assert.Equal(Vector2.Zero, UILabelTextLayout.ComputeAlignmentOffset(
            0f, 0f, 30f, 10f, UITextHorizontalAlignment.Center, UITextVerticalAlignment.Middle));
    }

    [Fact]
    public void BuildRenderPlan_AlignsLinesInsideElementRect()
    {
        var font = MakeFont(_device);
        // "AB" = 8 font units wide.
        var centered = UILabelTextLayout.BuildRenderPlan(font, "AB", false, 0f,
            UITextOverflow.Visible, 100f, 40f, UITextHorizontalAlignment.Center);
        Assert.Single(centered.Lines);
        Assert.Equal("AB", centered.Lines[0].Text);
        Assert.Equal(46f, centered.Lines[0].OffsetXFontUnits, 3);
        Assert.Equal(8f, centered.MaxLineWidthFontUnits, 3);

        var right = UILabelTextLayout.BuildRenderPlan(font, "AB", false, 0f,
            UITextOverflow.Visible, 100f, 40f, UITextHorizontalAlignment.Right);
        Assert.Equal(92f, right.Lines[0].OffsetXFontUnits, 3);
    }

    [Fact]
    public void Ellipsis_TruncatesEachLineToWidth()
    {
        var font = MakeFont(_device);
        // "AAAAAA" = 24; 17 fits "A..." (4 + 3*4 = 16) but not "AA..." (20).
        var plan = UILabelTextLayout.BuildRenderPlan(font, "AAAAAA", false, 0f,
            UITextOverflow.Ellipsis, 17f, 40f, UITextHorizontalAlignment.Left);

        Assert.Single(plan.Lines);
        Assert.Equal("A...", plan.Lines[0].Text);
        Assert.True(font.MeasureString(plan.Lines[0].Text).X <= 17f);
    }

    [Fact]
    public void Ellipsis_MarksVerticalTruncationOnLastVisibleLine()
    {
        var font = MakeFont(_device);
        // Three lines at lineSpacing 10; height 22 keeps two, last marked.
        var plan = UILabelTextLayout.BuildRenderPlan(font, "A\nB\nC", false, 0f,
            UITextOverflow.Ellipsis, 100f, 22f, UITextHorizontalAlignment.Left);

        Assert.Equal(2, plan.Lines.Length);
        Assert.Equal("A", plan.Lines[0].Text);
        Assert.Equal("B...", plan.Lines[1].Text);
    }

    [Fact]
    public void Clip_TrimsCharactersAtGlyphBoundaries_AndKeepsRightAlignment()
    {
        var font = MakeFont(_device);
        // "AAAAAA" = 24; width 10 keeps two 4px chars.
        var left = UILabelTextLayout.BuildRenderPlan(font, "AAAAAA", false, 0f,
            UITextOverflow.Clip, 10f, 40f, UITextHorizontalAlignment.Left);
        Assert.Equal("AA", left.Lines[0].Text);
        Assert.Equal(0f, left.Lines[0].OffsetXFontUnits, 3);

        // Right-aligned raw start = 10 - 24 = -14; chars 5-6 span [16,24]
        // relative to line start, so the visible slice lands at [-14+16, 10].
        var right = UILabelTextLayout.BuildRenderPlan(font, "AAAAAA", false, 0f,
            UITextOverflow.Clip, 10f, 40f, UITextHorizontalAlignment.Right);
        Assert.Equal("AA", right.Lines[0].Text);
        Assert.Equal(2f, right.Lines[0].OffsetXFontUnits, 3);
    }

    [Fact]
    public void Clip_TrimsLinesToElementHeight()
    {
        var font = MakeFont(_device);
        var plan = UILabelTextLayout.BuildRenderPlan(font, "A\nB\nC", false, 0f,
            UITextOverflow.Clip, 100f, 15f, UITextHorizontalAlignment.Left);

        Assert.Single(plan.Lines);
        Assert.Equal("A", plan.Lines[0].Text);
    }

    [Fact]
    public void FitScaleFactor_ShrinksWidestLineToAvailableWidth()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AAAA" }; // 16 font units

        Assert.Equal(0.5f, label.GetFitScaleFactor(font, 8f), 3);
        Assert.Equal(1f, label.GetFitScaleFactor(font, 20f), 3);
        // Cached result is stable until inputs change.
        Assert.Equal(0.5f, label.GetFitScaleFactor(font, 8f), 3);
    }

    // ---- render path -------------------------------------------------------

    [Fact]
    public void CanvasRender_HorizontalAlignment_MovesTextInsideElementRect()
    {
        var font = MakeFont(_device);
        var (canvas, label, _) = CreateCanvasScene();
        label.Text = "A";
        label.TextSize = 48f;
        label.Font = font;

        label.HorizontalAlignment = UITextHorizontalAlignment.Left;
        RenderCanvas(canvas);
        var leftBounds = WhiteBounds(ReadBackBuffer());

        label.HorizontalAlignment = UITextHorizontalAlignment.Right;
        RenderCanvas(canvas);
        var rightBounds = WhiteBounds(ReadBackBuffer());

        Assert.True(leftBounds.Width > 0 && rightBounds.Width > 0);
        // Element at x=50, size 64; right-aligned "A" (advance 4) moves by 60.
        Assert.Equal(50, leftBounds.Left);
        Assert.Equal(110, rightBounds.Left);
    }

    [Fact]
    public void CanvasRender_VerticalAlignment_MovesTextInsideElementRect()
    {
        var font = MakeFont(_device);
        var (canvas, label, _) = CreateCanvasScene();
        label.Text = "A";
        label.TextSize = 48f;
        label.Font = font;

        label.VerticalAlignment = UITextVerticalAlignment.Top;
        RenderCanvas(canvas);
        int topRow = WhiteBounds(ReadBackBuffer()).Top;

        label.VerticalAlignment = UITextVerticalAlignment.Bottom;
        RenderCanvas(canvas);
        int bottomRow = WhiteBounds(ReadBackBuffer()).Top;

        // Element at y=20, height 16, line height 10 -> bottom offset 6.
        Assert.Equal(20, topRow);
        Assert.Equal(26, bottomRow);
    }

    [Fact]
    public void CanvasRender_ClipOverflow_DrawsLessThanVisibleOverflow()
    {
        var font = MakeFont(_device);
        var (canvas, label, _) = CreateCanvasScene();
        label.Text = "AAAAAA";
        label.TextSize = 48f;
        label.Font = font;
        // Narrow the element rect to 16px so only four of six 4px-wide
        // characters fit.
        label.gameObject!.GetComponent<TransformComponent>()!.SizeX = 16f;

        label.TextOverflow = UITextOverflow.Visible;
        RenderCanvas(canvas);
        int visibleCount = ReadBackBuffer().Count(p => p == Color.White);

        label.TextOverflow = UITextOverflow.Clip;
        RenderCanvas(canvas);
        int clippedCount = ReadBackBuffer().Count(p => p == Color.White);

        Assert.True(visibleCount > 0);
        Assert.True(clippedCount > 0);
        Assert.True(clippedCount < visibleCount,
            $"clip should hide overflowing characters ({clippedCount} vs {visibleCount})");
    }

    // ---- helpers -----------------------------------------------------------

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

    private static (int Left, int Top, int Right, int Bottom, int Width) WhiteBounds(Color[] pixels)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for(int y = 0; y < H; y++)
        {
            for(int x = 0; x < W; x++)
            {
                if(pixels[y * W + x] != Color.White)
                    continue;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        return maxX < 0
            ? (0, 0, 0, 0, 0)
            : (minX, minY, maxX, maxY, maxX - minX + 1);
    }

    private static (UICanvasComponent Canvas, LabelComponent Label, GameScene Scene) CreateCanvasScene()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        var labelGo = scene.Spawn("Label", 50f, 20f);
        labelGo.SetParent(canvasGo);
        var transform = labelGo.GetComponent<TransformComponent>()!;
        transform.Scale = Vector2.One;
        transform.SizeX = 64f;
        transform.SizeY = 16f;
        var label = labelGo.AddComponent<LabelComponent>();

        canvas.ReloadChildren();
        return (canvas, label, scene);
    }

    private sealed class StubServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
