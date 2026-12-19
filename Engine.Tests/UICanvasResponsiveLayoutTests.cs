using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Linq;
using Xunit;

namespace Engine.Tests;

// doc 35 sec. 3.2 — responsive canvas: reference resolution, aspect modes,
// pixel-perfect, safe area, anchors, and the legacy-mode regression (existing
// scenes must lay out exactly as before when nothing is authored).
public class UICanvasResponsiveLayoutTests
{
    private static Viewport Viewport(int width, int height) => new Viewport(0, 0, width, height);

    private static UICanvasComponent AuthoredCanvas(int designW, int designH, UIAspectMode mode, bool pixelPerfect = false)
    {
        var canvas = new GameObject().AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        canvas.DesignResolutionX = designW;
        canvas.DesignResolutionY = designH;
        canvas.AspectMode = mode;
        canvas.PixelPerfect = pixelPerfect;
        return canvas;
    }

    // ---- legacy regression: default mode renders/lays out exactly as before ----

    [Fact]
    public void DefaultCanvasUsesLegacyLayout_EverythingIdentity()
    {
        var canvas = new GameObject().AddComponent<UICanvasComponent>();
        Assert.Equal(UIAspectMode.None, canvas.AspectMode);
        Assert.False(canvas.PixelPerfect);
        Assert.False(canvas.SafeAreaEnabled);
        Assert.Equal(48f, canvas.TextScaleBase);

        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        Assert.False(layout.Active);
        Assert.Equal(Vector2.One, layout.Scale);
        Assert.Equal(Vector2.Zero, layout.Offset);
    }

    [Fact]
    public void DefaultModeDrawPositionMatchesPre32Math()
    {
        var canvas = new GameObject().AddComponent<UICanvasComponent>();
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var element = go.AddComponent<BareElementComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.WorldPosition = new Vector2(300, 200);
        transform.Scale = Vector2.One;

        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        // Pre-3.2: drawPosition = WorldPosition - canvasWorldPos.
        Vector2 drawPos = UICanvasLayoutMath.GetElementDrawPosition(element, transform, new Vector2(100, 50), layout);
        Assert.Equal(new Vector2(200, 150), drawPos);

        // Pre-3.2 hit box: topLeft = drawPosition - OriginVector, size = Size * Scale.
        UICanvasLayoutMath.GetElementRect(transform, drawPos, layout, out var topLeft, out var size);
        Assert.Equal(drawPos, topLeft); // default origin (top-left pivot)
        Assert.Equal(new Vector2(transform.SizeX, transform.SizeY), size);
    }

    [Fact]
    public void NonScreenSpaceIsAlwaysLegacy_EvenWhenAuthored()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: false);

        Assert.False(layout.Active);
        Assert.Equal(Vector2.One, layout.Scale);
        Assert.Equal(Vector2.Zero, layout.Offset);
    }

    [Fact]
    public void AuthoredDesignWithoutModeStillLegacy()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.None);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        Assert.False(layout.Active);
        Assert.Equal(Vector2.One, layout.Scale);
    }

    // ---- scale/aspect at multiple resolutions and aspect ratios ----

    [Fact]
    public void FitDesignEqualsViewportIsIdentity()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1280, 720), screenSpace: true);

        Assert.True(layout.Active);
        Assert.Equal(1f, layout.Scale.X);
        Assert.Equal(1f, layout.Scale.Y);
        Assert.Equal(Vector2.Zero, layout.Offset);
    }

    [Fact]
    public void Fit16by9ScalesLinearlyOn1920x1080()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        Assert.Equal(1.5f, layout.Scale.X);
        Assert.Equal(1.5f, layout.Scale.Y);
        // Same aspect ratio: no letterbox.
        Assert.Equal(0f, layout.Offset.X);
        Assert.Equal(0f, layout.Offset.Y);
    }

    [Fact]
    public void FitUltrawideLetterboxesHorizontally()
    {
        // 2560x1080 is 21:9; the 16:9 design fits on the shorter (height) axis.
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        Assert.Equal(1.5f, layout.Scale.X);
        Assert.Equal(1.5f, layout.Scale.Y);
        Assert.Equal((2560 - 1280 * 1.5f) / 2f, layout.Offset.X); // 320
        Assert.Equal(0f, layout.Offset.Y);
    }

    [Fact]
    public void Fit4by3LetterboxesVertically()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1024, 768), screenSpace: true);

        Assert.Equal(0.8f, layout.Scale.X, 3);
        Assert.Equal(0.8f, layout.Scale.Y, 3);
        Assert.Equal(0f, layout.Offset.X);
        Assert.Equal((768 - 720 * 0.8f) / 2f, layout.Offset.Y, 3); // 96
    }

    [Fact]
    public void FillUltrawideCoversAndOverflows()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fill);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        Assert.Equal(2f, layout.Scale.X);
        Assert.Equal(2f, layout.Scale.Y);
        // The scaled design overflows vertically; it is centered (negative offset).
        Assert.Equal(0f, layout.Offset.X);
        Assert.Equal((1080 - 720 * 2f) / 2f, layout.Offset.Y); // -180
    }

    [Fact]
    public void StretchMatchesViewportExactly()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Stretch);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        Assert.Equal(2f, layout.Scale.X);
        Assert.Equal(1.5f, layout.Scale.Y);
        Assert.Equal(Vector2.Zero, layout.Offset);
    }

    [Fact]
    public void ExpandUsesMinScaleWithoutLetterbox()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Expand);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        Assert.Equal(1.5f, layout.Scale.X);
        Assert.Equal(1.5f, layout.Scale.Y);
        Assert.Equal(0f, layout.Offset.X);
        Assert.Equal(0f, layout.Offset.Y);
    }

    [Fact]
    public void PixelPerfectFloorsScaleToWholeIntegers()
    {
        // 1.5 uniform would blur pixel art; floored to 1.
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit, pixelPerfect: true);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        Assert.Equal(1f, layout.Scale.X);
        Assert.Equal(1f, layout.Scale.Y);
        // Letterbox recenters around the floored scale.
        Assert.Equal((1920 - 1280) / 2f, layout.Offset.X);
        Assert.Equal((1080 - 720) / 2f, layout.Offset.Y);
    }

    [Fact]
    public void PixelPerfectKeepsExactIntegerScales()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit, pixelPerfect: true);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1440), screenSpace: true);

        Assert.Equal(2f, layout.Scale.X);
        Assert.Equal(2f, layout.Scale.Y);
    }

    // ---- safe area ----

    [Fact]
    public void SafeAreaShrinksUsableRectAndRescales()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        canvas.SafeAreaEnabled = true;
        canvas.SafeAreaLeft = 0.1f;
        canvas.SafeAreaTop = 0.1f;
        canvas.SafeAreaRight = 0.1f;
        canvas.SafeAreaBottom = 0.1f;

        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        // Usable rect: 192x108..1728x972 => 1536x864.
        Assert.Equal(192, layout.ScreenRect.X);
        Assert.Equal(108, layout.ScreenRect.Y);
        Assert.Equal(1536, layout.ScreenRect.Width);
        Assert.Equal(864, layout.ScreenRect.Height);

        // 1536x864 is exactly 1280x720 * 1.2: uniform scale, no letterbox.
        Assert.Equal(1.2f, layout.Scale.X, 3);
        Assert.Equal(1.2f, layout.Scale.Y, 3);
        Assert.Equal(192f, layout.Offset.X, 3);
        Assert.Equal(108f, layout.Offset.Y, 3);
    }

    [Fact]
    public void SafeAreaDisabledKeepsFullViewportRect()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        Assert.Equal(1920, layout.ScreenRect.Width);
        Assert.Equal(1080, layout.ScreenRect.Height);
    }

    // ---- anchors ----

    private static (GameObject go, UIElementComponent element, TransformComponent transform) AnchoredElement(
        UIAnchorMode anchor, Vector2 worldPos)
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var element = go.AddComponent<BareElementComponent>();
        element.AnchorMode = anchor;
        var transform = go.GetComponent<TransformComponent>();
        transform.WorldPosition = worldPos;
        transform.Scale = Vector2.One;
        return (go, element, transform);
    }

    [Fact]
    public void AnchoredElementPinsToSafeRectCorner_InLegacyModeToo()
    {
        var canvas = new GameObject().AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        var (go, element, transform) = AnchoredElement(UIAnchorMode.TopRight, new Vector2(-400, -350));

        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(1920, 1080), screenSpace: true);

        // Authored position is an offset from the anchor point (viewport
        // top-right in legacy mode), scaled by 1.
        Vector2 drawPos = UICanvasLayoutMath.GetElementDrawPosition(element, transform, Vector2.Zero, layout);
        Assert.Equal(new Vector2(1920 - 400, 0 - 350), drawPos);
    }

    [Fact]
    public void AnchoredElementPinsToViewportCorner_UnderScaledLayout()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var (go, element, transform) = AnchoredElement(UIAnchorMode.BottomLeft, new Vector2(40, -30));

        // Ultrawide letterboxes to a centered 1920x1080 band.
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        // Anchors track the screen rect (not the letterboxed design area), so
        // HUD corners stay on screen; the offset scales with the layout.
        Vector2 drawPos = UICanvasLayoutMath.GetElementDrawPosition(element, transform, Vector2.Zero, layout);
        Assert.Equal(new Vector2(0 + 40 * 1.5f, 1080 - 30 * 1.5f), drawPos);
    }

    [Fact]
    public void UnanchoredElementLetterboxesWithTheDesignRect()
    {
        var canvas = AuthoredCanvas(1280, 720, UIAspectMode.Fit);
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var element = go.AddComponent<BareElementComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.WorldPosition = new Vector2(640, 360); // design center
        transform.Scale = Vector2.One;

        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        Vector2 drawPos = UICanvasLayoutMath.GetElementDrawPosition(element, transform, Vector2.Zero, layout);
        // 640,360 * 1.5 + letterbox offset (320, 0) = screen center.
        Assert.Equal(new Vector2(1280, 540), drawPos);
    }

    [Fact]
    public void AnchorModeDefaultsToNone()
    {
        var go = new GameObject();
        var element = go.AddComponent<BareElementComponent>();
        Assert.Equal(UIAnchorMode.None, element.AnchorMode);
    }

    // ---- text scaling ----

    [Fact]
    public void TextScaleUsesLegacyBase48ByDefault()
    {
        // 24/48 — identical to the pre-3.2 hardcoded assumption.
        Assert.Equal(0.5f, UICanvasLayoutMath.ComputeTextScale(24f, 48f, relativeToFont: false, fontLineSpacing: 60f));
    }

    [Fact]
    public void TextScaleRelativeToFontUsesFontLineSpacing()
    {
        Assert.Equal(0.4f, UICanvasLayoutMath.ComputeTextScale(24f, 48f, relativeToFont: true, fontLineSpacing: 60f));
        // Same numeric result as the legacy base when the font really is 48px.
        Assert.Equal(0.5f, UICanvasLayoutMath.ComputeTextScale(24f, 48f, relativeToFont: true, fontLineSpacing: 48f));
    }

    private sealed class BareElementComponent : UIElementComponent
    {
    }

    // ---- scene-level regression (doc 35 sec. 3.2 verification standard) ----

    /// <summary>
    /// The existing fixture scene's canvas (default aspect mode, no anchors
    /// authored) must lay out every element exactly as before 3.2 at every
    /// tested resolution: legacy identity mapping, viewport-independent.
    /// </summary>
    [Fact]
    public void FixtureSceneCanvasLaysOutIdenticallyAtEveryResolutionUnderDefaultMode()
    {
        var dto = FixtureYaml.Load<SceneDataDto>("Content/Assets/Scenes/Main.scene");
        var entities = FixtureScene.ImportAll(dto, _ => { });

        var canvasGo = entities.Single(entity => entity.Name == "canvas");
        var canvas = canvasGo.GetComponent<UICanvasComponent>();

        // Nothing authored: the new fields must be inert by default.
        Assert.Equal(UIAspectMode.None, canvas.AspectMode);
        Assert.All(canvas.ChildElements, child => Assert.Equal(UIAnchorMode.None, child.AnchorMode));

        var canvasTransform = canvasGo.GetComponent<TransformComponent>();
        var canvasWorld = canvasTransform != null ? canvasTransform.WorldPosition : Vector2.Zero;

        (int, int)[] resolutions = new[] { (1280, 720), (1920, 1080), (2560, 1080), (1024, 768) };
        foreach(var (width, height) in resolutions)
        {
            var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(width, height), screenSpace: true);
            Assert.False(layout.Active);
            Assert.Equal(Vector2.One, layout.Scale);

            foreach(var child in canvas.ChildElements)
            {
                if(child?.gameObject == null)
                    continue;
                var transform = child.gameObject.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                // Pre-3.2 math: WorldPosition - canvasWorldPos, unscaled.
                var expected = transform.WorldPosition - canvasWorld;
                Assert.Equal(expected, UICanvasLayoutMath.GetElementDrawPosition(child, transform, canvasWorld, layout));
            }
        }
    }
}
