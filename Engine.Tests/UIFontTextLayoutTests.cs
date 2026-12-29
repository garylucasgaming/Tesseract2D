using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

// doc 35 sec. 3.3 — font and text correctness:
//   * label wrapping / maximum width,
//   * missing-glyph fallback (render something, never crash or blank),
//   * font spacing/metrics applied once at load, never re-walked per frame,
//   * legacy regression: default settings render exactly as before 3.3.
[Collection(DeviceCollection.Name)]
public sealed class UIFontTextLayoutTests : IDisposable
{
    // Joins the shared DeviceCollection (PixelGoldenTests.DeviceFixture):
    // booting a second GraphicsDevice corrupts MonoGame's static GL state.
    private readonly PixelGoldenTests.DeviceFixture _fixture;
    private readonly GraphicsDevice _device;
    private readonly SpriteBatch _batch;

    private const int W = 320; // PixelGoldenTests.DeviceFixture backbuffer size
    private const int H = 240;

    public UIFontTextLayoutTests(PixelGoldenTests.DeviceFixture fixture)
    {
        _fixture = fixture;
        _device = fixture.Device;
        _viewportAtStart = _device.Viewport;
        _batch = new SpriteBatch(_device);
    }

    public void Dispose()
    {
        // Shared device (DeviceCollection): restore the viewport this class
        // overrode so later collection members aren't perturbed.
        _device.Viewport = _viewportAtStart;
        _batch.Dispose();
    }

    private readonly Viewport _viewportAtStart;

    private static ContentManager TestContent() =>
        new(new StubServiceProvider(), "D:\\Temp\\opencode\\nonexistent-content");

    /// <summary>True when the backbuffer has any white pixel in the given row range.</summary>
    private bool AnyWhiteRow(int yStart, int yEnd)
    {
        var pixels = ReadBackBuffer();
        for(int y = yStart; y < yEnd; y++)
            for(int x = 0; x < W; x++)
                if(pixels[y * W + x] == Color.White)
                    return true;
        return false;
    }

    private bool AnyWhite() => ReadBackBuffer().Any(p => p == Color.White);

    /// <summary>Reads the full backbuffer (see LightingCompositeRenderTests).</summary>
    private Color[] ReadBackBuffer()
    {
        var pixels = new Color[W * H];
        _device.GetBackBufferData(pixels);
        return pixels;
    }

    // ---- test font -------------------------------------------------------

    private const string GlyphSet = " ABZabz"; // must be ascending: 32,65,66,90,97,98,122

    /// <summary>
    /// An in-memory SpriteFont: every glyph is a 4px-wide cell drawn from a
    /// white 8x8 texture, so MeasureString is exactly (n-1)*Spacing + 4*n px
    /// and DrawString paints solid white blocks.
    /// </summary>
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

    // ---- 1. wrapping / maximum width -------------------------------------

    [Fact]
    public void WrapTextBreaksLinesAtMaxWidth()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AAAA BBBB ZZZZ" };

        // "AAAA BBBB" measures 9*4 = 36px; "AAAA BBBB ZZZZ" is 56px. A 40px
        // maximum fits two words per line but not three.
        var lines = label.GetDrawLines(font, scale: 1f, wrapText: true, maxWidthFontUnits: 40f);

        Assert.NotNull(lines);
        Assert.Equal(new[] { "AAAA BBBB", "ZZZZ" }, lines);
        foreach(var line in lines!)
            Assert.True(font.MeasureString(line).X <= 40f);
    }

    [Fact]
    public void WrapDisabled_ReturnsLegacyNullPath()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AAAA BBBB ZZZZ" };

        // Default settings (WrapText false): the legacy single-DrawString path.
        // (The text resolves fully in the font, so nothing is sanitized either.)
        Assert.Null(label.GetDrawLines(font, 1f, wrapText: false, maxWidthFontUnits: 40f));
        // Even with a tight width authored, wrapping is opt-in.
        Assert.Null(label.GetDrawLines(font, 1f, wrapText: false, maxWidthFontUnits: 4f));
    }

    [Fact]
    public void WrapHonorsExplicitNewline_AndLongWordCharBreak()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AA\nAAAAA" };

        // '\n' is a hard break; "AAAAA" (20px) then char-breaks at 12px as
        // "AAA" + "AA".
        var lines = label.GetDrawLines(font, 1f, wrapText: true, maxWidthFontUnits: 12f);

        Assert.Equal(new[] { "AA", "AAA", "AA" }, lines);
    }

    [Fact]
    public void WrappedLinesAreCached_InputsUnchanged()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AAAA BBBB" };

        var first = label.GetDrawLines(font, 1f, wrapText: true, maxWidthFontUnits: 40f);
        var second = label.GetDrawLines(font, 1f, wrapText: true, maxWidthFontUnits: 40f);
        Assert.Same(first, second);

        label.Text = "ZZZZ";
        var rebuilt = label.GetDrawLines(font, 1f, wrapText: true, maxWidthFontUnits: 40f);
        Assert.NotSame(first, rebuilt);
        Assert.Equal(new[] { "ZZZZ" }, rebuilt);
    }

    // ---- 2. missing-glyph fallback ---------------------------------------

    [Fact]
    public void RawMissingGlyphThrows_DocumentingOldFailure()
    {
        var font = MakeFont(_device); // no DefaultCharacter
        Assert.Throws<ArgumentException>(() => font.MeasureString("AB?Z"));
    }

    [Fact]
    public void MissingGlyphFallsBackToSpace_NoException()
    {
        var font = MakeFont(_device); // has a space glyph, no DefaultCharacter
        var label = new LabelComponent { Text = "AB?Z" };

        var lines = label.GetDrawLines(font, 1f, wrapText: false, maxWidthFontUnits: 0f);

        Assert.NotNull(lines);
        Assert.Equal(new[] { "AB Z" }, lines);
        // The prepared text is measurable/drawable without throwing.
        font.MeasureString(lines![0]);
    }

    [Fact]
    public void MissingGlyphWithDefaultCharacter_PassesThrough()
    {
        var font = MakeFont(_device, defaultCharacter: ' ');
        var label = new LabelComponent { Text = "AB?Z" };

        // MonoGame resolves unresolvable chars to the default itself; the
        // engine keeps the authored text and lets it do so.
        Assert.Null(label.GetDrawLines(font, 1f, wrapText: false, maxWidthFontUnits: 0f));
    }

    /// <summary>Missing glyphs must still render *something*: the fallback line draws pixels, no throw.</summary>
    [Fact]
    public void MissingGlyphRender_RendersFallbackNotBlank()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Text = "AB?Z" };
        var lines = label.GetDrawLines(font, 1f, wrapText: false, maxWidthFontUnits: 0f)!;

        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        _batch.DrawString(font, lines[0], new Vector2(2, 2), Color.White);
        _batch.End();

        // "AB Z": 'A' and 'B' blocks render (the fallback '?' became a space,
        // which renders nothing by design), 'Z' exists in the font.
        Assert.True(AnyWhite(), "fallback line must render pixels");
    }

    /// <summary>End-to-end: the canvas render path draws a label containing a missing glyph without throwing.</summary>
    [Fact]
    public void CanvasRender_MissingGlyph_DoesNotThrow_AndRenders()
    {
        var (canvas, label, _) = CreateCanvasScene();
        label.Text = "AB?Z";
        label.Font = MakeFont(_device);

        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        canvas.Render(_batch, TestContent());
        _batch.End();

        Assert.True(AnyWhite(), "label with missing glyph must render something");
    }

    // ---- 3. spacing applied once at load ---------------------------------

    [Fact]
    public void FontSpacingAppliedAtLoadTime()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent();

        // Config before load (the common script order: set fields, font loads later).
        label.FontSpacing = 2f;
        label.Font = font;           // simulates the load pass handing over the font
        label.ApplyFontMetrics();    // the load pass applies metrics once
        Assert.Equal(2f, font.Spacing);

        // Repeated applications (hierarchy rebuilds, re-config) are idempotent.
        label.ApplyFontMetrics();
        label.ApplyFontMetrics();
        Assert.Equal(2f, font.Spacing);
    }

    [Fact]
    public void FontSpacingAppliedImmediately_WhenFontAlreadyLoaded()
    {
        var font = MakeFont(_device);
        var label = new LabelComponent { Font = font };

        label.FontSpacing = 3f;
        Assert.Equal(3f, font.Spacing);
    }

    [Fact]
    public void DefaultFontSpacing_Inert_FontKeepsOwnSpacing()
    {
        var font = MakeFont(_device, spacing: 1.5f);
        var label = new LabelComponent { Font = font };

        label.ApplyFontMetrics(); // default FontSpacing 0 = leave the font alone
        Assert.Equal(1.5f, font.Spacing);
    }

    /// <summary>
    /// The old bug: a script walked the whole hierarchy every frame and
    /// rewrote font.Spacing. The engine path writes it once at load; changing
    /// the canvas hierarchy must not touch fonts (or their spacing) at all.
    /// </summary>
    [Fact]
    public void HierarchyChangesDoNotRewalkFonts()
    {
        var (canvas, label, scene) = CreateCanvasScene();
        var font = MakeFont(_device, spacing: 0.5f);
        label.Font = font;
        label.FontSpacing = 2f; // applies immediately (font loaded)

        canvas.ReloadChildren();
        canvas.CheckAndSyncHierarchy(TestContent());

        // Churn the hierarchy: add siblings, rebuild several times.
        for(int i = 0; i < 3; i++)
        {
            var go = scene.Spawn("Extra" + i, 10f * i, 10f * i);
            go.SetParent(canvas.gameObject!);
            go.AddComponent<BareElement>();
            canvas.ReloadChildren();
            canvas.CheckAndSyncHierarchy(TestContent());
        }

        // The font was never re-tuned by the rebuilds, and the label keeps
        // its cached draw lines (inputs unchanged -> same instance).
        Assert.Equal(2f, font.Spacing);
        Assert.Same(font, label.Font);
        var before = label.GetDrawLines(font, 1f, label.WrapText, 0f);
        var after = label.GetDrawLines(font, 1f, label.WrapText, 0f);
        Assert.Same(before, after);
    }

    /// <summary>The render pass itself must not write font metrics per frame.</summary>
    [Fact]
    public void RenderPassDoesNotMutateFontSpacing()
    {
        var (canvas, label, _) = CreateCanvasScene();
        var font = MakeFont(_device);
        label.Text = "Aab";
        label.Font = font;
        label.FontSpacing = 2f;

        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        canvas.Render(_batch, TestContent());
        canvas.Render(_batch, TestContent());
        _batch.End();

        Assert.Equal(2f, font.Spacing);
    }

    // ---- 4. legacy regression: default settings render identically --------

    /// <summary>
    /// Under default settings the canvas render path must produce exactly the
    /// pre-3.3 pixels: same scale math (TextSize / TextScaleBase 48), same
    /// origin, same single DrawString of the authored text.
    /// </summary>
    [Fact]
    public void CanvasRenderLegacyLabel_MatchesDirectLegacyDraw()
    {
        var (canvas, label, scene) = CreateCanvasScene();
        label.Text = "Aabz";
        label.TextSize = 48f;
        label.Font = MakeFont(_device);
        var font = label.Font!;
        var transform = label.gameObject!.GetComponent<TransformComponent>()!;

        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        canvas.Render(_batch, TestContent());
        _batch.End();
        var enginePixels = ReadBackBuffer();

        // The legacy path, reproduced by hand: scale = TextSize/TextScaleBase
        // * transform.Scale (the canvas multiplies the element transform in),
        // draw the authored text at the authored position with the same origin.
        _device.Clear(Color.Black);
        _batch.Begin();
        _batch.DrawString(font, label.Text, new Vector2(50, 20),
            new Color(label.TextColor.X, label.TextColor.Y, label.TextColor.Z),
            0f, transform.OriginVector, label.TextSize / 48f * transform.Scale, SpriteEffects.None, 0f);
        _batch.End();
        var legacyPixels = ReadBackBuffer();

        Assert.Equal(DescribeWhite(legacyPixels), DescribeWhite(enginePixels));
        Assert.True(AnyWhite(), "sanity: the legacy label should render pixels");
    }

    /// <summary>White-pixel bounding box + count for readable render comparisons.</summary>
    private static string DescribeWhite(Color[] pixels)
    {
        int minCol = int.MaxValue, maxCol = -1, minRow = int.MaxValue, maxRow = -1, count = 0;
        for(int y = 0; y < 240; y++)
            for(int x = 0; x < 320; x++)
                if(pixels[y * 320 + x] == Color.White)
                {
                    count++;
                    minCol = Math.Min(minCol, x); maxCol = Math.Max(maxCol, x);
                    minRow = Math.Min(minRow, y); maxRow = Math.Max(maxRow, y);
                }
        return $"count={count} cols=[{minCol},{maxCol}] rows=[{minRow},{maxRow}]";
    }

    /// <summary>Wrapped multi-line rendering draws both lines, offset by line spacing.</summary>
    [Fact]
    public void CanvasRender_MultiLineWrapped_LabelDrawsBothLines()
    {
        var (canvas, label, _) = CreateCanvasScene();
        label.Text = "AAAA BBBB ZZZZ";
        label.TextSize = 48f;
        label.WrapText = true;
        label.MaxWidth = 40f;
        label.Font = MakeFont(_device);

        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        canvas.Render(_batch, TestContent());
        _batch.End();

        // Line height 10 * scale 1: line 1 sits in rows ~20-27, line 2 in ~30-37.
        Assert.True(AnyWhiteRow(0, 29), "first wrapped line should render");
        Assert.True(AnyWhiteRow(30, H), "second wrapped line should render");
    }

    // ---- 5. text field visual layer ----------------------------------------

    [Fact]
    public void CanvasRender_FocusedTextField_DrawsCaretAndHidesPlaceholder()
    {
        var (canvas, field, _) = CreateTextFieldScene();
        field.Placeholder = "A";
        field.Font = MakeFont(_device);
        canvas.FocusedElement = field;

        RenderCanvas(canvas);
        var pixels = ReadBackBuffer();

        Assert.True(field.IsFocused);
        Assert.Equal("", field.Text);
        Assert.Equal(Color.White, pixels[25 * W + 50]);
        Assert.Equal(Color.White, pixels[25 * W + 51]);
        Assert.Equal(Color.Black, pixels[25 * W + 55]);
    }

    [Fact]
    public void CanvasRender_UnfocusedEmptyTextField_DrawsPlaceholderNotCaret()
    {
        var (canvas, field, _) = CreateTextFieldScene();
        field.Placeholder = "A";
        field.Font = MakeFont(_device);

        RenderCanvas(canvas);
        int unfocusedWhite = CountWhite();
        Assert.False(field.IsFocused);
        Assert.Equal("A", field.Text);
        Assert.True(unfocusedWhite > 0, "unfocused placeholder text should render");

        canvas.FocusedElement = field;
        RenderCanvas(canvas);
        int focusedWhite = CountWhite();
        Assert.True(field.IsFocused);
        Assert.Equal("", field.Text);
        Assert.Equal(Color.White, ReadPixel(50, 25));
        Assert.Equal(Color.White, ReadPixel(51, 25));
        Assert.Equal(Color.Black, ReadPixel(55, 25));
        Assert.True(unfocusedWhite > focusedWhite,
            "focused empty field should draw only the caret, not the placeholder");
    }

    [Fact]
    public void CanvasRender_FocusedTextField_DrawsSelectionHighlight()
    {
        var (canvas, field, _) = CreateTextFieldScene();
        field.Font = MakeFont(_device);
        field.Value = "AB";
        field.SelectRange(0, 1);
        field.TextColor = new Vector3(0f, 0f, 0f); // keep text invisible
        canvas.FocusedElement = field;

        RenderCanvas(canvas);
        var selected = ReadPixel(51, 25);
        Assert.NotEqual(Color.Black, selected);
        Assert.True(selected.B > selected.R, "selection highlight should be tinted blue");
        Assert.Equal(Color.Black, ReadPixel(60, 25));
    }

    [Fact]
    public void CanvasRender_TextFieldCaretRespectsCanvasLayoutScale()
    {
        var (canvas, field, _) = CreateTextFieldScene(x: 25f, y: 10f);
        canvas.AspectMode = UIAspectMode.Stretch;
        canvas.DesignResolutionX = 160f;
        canvas.DesignResolutionY = 120f;
        field.Font = MakeFont(_device);
        canvas.FocusedElement = field;

        RenderCanvas(canvas);
        Assert.Equal(Color.White, ReadPixel(50, 25));
        Assert.Equal(Color.White, ReadPixel(53, 25));
        Assert.Equal(Color.Black, ReadPixel(55, 25));
        Assert.Equal(Color.White, ReadPixel(50, 35));
        Assert.Equal(Color.Black, ReadPixel(50, 41));
    }

    [Fact]
    public void CanvasRender_TextFieldCaretRespectsScrollViewClip()
    {
        var (canvas, field, scene) = CreateTextFieldScene(x: 20f, y: 80f, parentToScroll: false);

        var scrollGo = scene.Spawn("Scroll", 0f, 0f);
        scrollGo.SetParent(canvas.gameObject!);
        var scroll = scrollGo.AddComponent<UIScrollViewComponent>();
        scroll.ShowScrollbar = false;
        var scrollTransform = scrollGo.GetComponent<TransformComponent>()!;
        scrollTransform.SizeX = 100f;
        scrollTransform.SizeY = 50f;
        scrollTransform.Scale = Vector2.One;
        field.gameObject!.SetParent(scrollGo);

        field.Font = MakeFont(_device);
        canvas.FocusedElement = field;
        canvas.ReloadChildren();

        RenderCanvas(canvas);
        Assert.False(ReadBackBuffer().Any(p => p == Color.White), "caret outside scroll viewport must be clipped");

        field.gameObject.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(20f, 10f);
        canvas.ReloadChildren();
        RenderCanvas(canvas);
        Assert.Equal(Color.White, ReadPixel(20, 15));
    }

    // ---- helpers ----------------------------------------------------------

    private void RenderCanvas(UICanvasComponent canvas)
    {
        _device.SetRenderTarget(null);
        _device.Viewport = new Viewport(0, 0, W, H);
        _device.Clear(Color.Black);
        _batch.Begin();
        canvas.Render(_batch, TestContent());
        _batch.End();
    }

    private Color ReadPixel(int x, int y) => ReadBackBuffer()[y * W + x];

    private int CountWhite() => ReadBackBuffer().Count(p => p == Color.White);

    private (UICanvasComponent Canvas, UITextFieldComponent Field, GameScene Scene) CreateTextFieldScene(
        float x = 50f, float y = 20f, bool parentToScroll = true)
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);

        var canvasGo = scene.Spawn("Canvas", 0f, 0f);
        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;

        var fieldGo = scene.Spawn("Field", x, y);
        if(parentToScroll)
            fieldGo.SetParent(canvasGo);
        var transform = fieldGo.GetComponent<TransformComponent>()!;
        transform.Scale = Vector2.One;
        transform.SizeX = 100f;
        transform.SizeY = 20f;
        var field = fieldGo.AddComponent<UITextFieldComponent>();
        field.TextSize = 48f;

        canvas.ReloadChildren();
        return (canvas, field, scene);
    }

    /// <summary>A screen-space canvas with one label child at (50, 20), PlayState on.</summary>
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

    /// <summary>Minimal IServiceProvider for the test ContentManager (nothing is ever actually loaded).</summary>
    private sealed class StubServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class BareElement : UIElementComponent { }
}
