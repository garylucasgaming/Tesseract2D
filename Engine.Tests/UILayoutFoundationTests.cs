using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

// Layout foundation: stretch-anchored element sizing, LayoutElement
// min/preferred/flexible sizing consumed by Stack/Flow/Grid, and
// ContentSizeFitter sizing (including SpriteFont-backed label measurement).
public class UILayoutFoundationTests
{
    private sealed class BareElementComponent : UIElementComponent
    {
    }

    private static Viewport Viewport(int width, int height) => new Viewport(0, 0, width, height);

    private static (GameObject go, BareElementComponent element, TransformComponent transform) MakeElement(
        float width, float height, Vector2? position = null)
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var element = go.AddComponent<BareElementComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.SizeX = width;
        transform.SizeY = height;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        transform.WorldPosition = position ?? Vector2.Zero;
        return (go, element, transform);
    }

    private static UICanvasScreenLayout LegacyViewportLayout(int width, int height)
    {
        var canvas = new GameObject().AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        return UICanvasLayoutMath.ComputeLayout(canvas, Viewport(width, height), screenSpace: true);
    }

    // ---- stretch-anchored sizing ----

    [Fact]
    public void StretchDefaultsAreInert()
    {
        var (_, element, _) = MakeElement(20, 10);

        Assert.False(element.StretchHorizontal);
        Assert.False(element.StretchVertical);
        Assert.Equal(0f, element.StretchMarginLeft);
        Assert.Equal(0f, element.StretchMarginRight);
        Assert.Equal(0f, element.StretchMarginTop);
        Assert.Equal(0f, element.StretchMarginBottom);
        Assert.False(UICanvasLayoutMath.HasStretch(element));
    }

    [Fact]
    public void StretchHorizontalFillsCanvasViewportWithMargins()
    {
        var layout = LegacyViewportLayout(200, 100);
        var (_, element, transform) = MakeElement(20, 10, new Vector2(30, 25));
        element.StretchHorizontal = true;
        element.StretchMarginLeft = 10f;
        element.StretchMarginRight = 20f;

        UICanvasLayoutMath.ResolveElementGeometry(element, transform, Vector2.Zero, layout,
            out var drawPosition, out var topLeft, out var size);

        Assert.Equal(new Vector2(10, 25), topLeft);
        Assert.Equal(new Vector2(200 - 10 - 20, 10), size);
        Assert.Equal(topLeft, drawPosition); // default TopLeft origin
    }

    [Fact]
    public void StretchBothAxesRespectsAllMargins()
    {
        var layout = LegacyViewportLayout(200, 100);
        var (_, element, transform) = MakeElement(20, 10);
        element.StretchHorizontal = true;
        element.StretchVertical = true;
        element.StretchMarginLeft = 5f;
        element.StretchMarginRight = 15f;
        element.StretchMarginTop = 10f;
        element.StretchMarginBottom = 30f;

        UICanvasLayoutMath.ResolveElementGeometry(element, transform, Vector2.Zero, layout,
            out _, out var topLeft, out var size);

        Assert.Equal(new Vector2(5, 10), topLeft);
        Assert.Equal(new Vector2(180, 60), size);
    }

    [Fact]
    public void StretchWorksUnderScaledCanvasLayout()
    {
        var canvas = new GameObject().AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.Screen;
        canvas.DesignResolutionX = 1280;
        canvas.DesignResolutionY = 720;
        canvas.AspectMode = UIAspectMode.Fit;
        var layout = UICanvasLayoutMath.ComputeLayout(canvas, Viewport(2560, 1080), screenSpace: true);

        var (_, element, transform) = MakeElement(20, 10);
        element.StretchHorizontal = true;
        element.StretchMarginLeft = 10f;
        element.StretchMarginRight = 20f;

        UICanvasLayoutMath.ResolveElementGeometry(element, transform, Vector2.Zero, layout,
            out _, out var topLeft, out var size);

        // Screen rect 2560x1080, scale 1.5: margins scale with the layout.
        Assert.Equal(15f, topLeft.X, 3);
        Assert.Equal(2560f - (10f + 20f) * 1.5f, size.X, 3);
    }

    [Fact]
    public void StretchIsRelativeToNearestParentElementRect()
    {
        var layout = LegacyViewportLayout(500, 500);
        var (parentGo, _, parentTransform) = MakeElement(100, 80, new Vector2(10, 20));
        var (childGo, childElement, childTransform) = MakeElement(20, 10);
        parentGo.AddChild(childGo);
        childElement.StretchHorizontal = true;
        childElement.StretchMarginLeft = 5f;
        childElement.StretchMarginRight = 5f;

        UICanvasLayoutMath.ResolveElementGeometry(childElement, childTransform, Vector2.Zero, layout,
            out _, out var topLeft, out var size);

        Assert.Equal(15f, topLeft.X, 3);
        Assert.Equal(90f, size.X, 3);
        // Non-stretched axis keeps its own authored geometry.
        Assert.Equal(10f, size.Y, 3);
    }

    [Fact]
    public void StretchRespectsCenterOriginPivot()
    {
        var layout = LegacyViewportLayout(200, 100);
        var (_, element, transform) = MakeElement(20, 10);
        transform.Origin = TransformComponent.TransformOrigin.Center;
        element.StretchHorizontal = true;
        element.StretchVertical = true;

        UICanvasLayoutMath.ResolveElementGeometry(element, transform, Vector2.Zero, layout,
            out var drawPosition, out var topLeft, out var size);

        Assert.Equal(Vector2.Zero, topLeft);
        Assert.Equal(new Vector2(200, 100), size);
        Assert.Equal(new Vector2(100, 50), drawPosition);
    }

    // ---- LayoutElement in Stack/Flow/Grid ----

    private static (GameObject go, LayoutComponent layout, TransformComponent transform) MakeLayoutPanel(LayoutType type)
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var layout = go.AddComponent<LayoutComponent>();
        layout.Layout = type;
        var transform = go.GetComponent<TransformComponent>();
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        return (go, layout, transform);
    }

    private static GameObject MakeChild(GameObject parent, float width, float height)
    {
        var child = new GameObject();
        child.AddComponent<TransformComponent>();
        var transform = child.GetComponent<TransformComponent>();
        transform.SizeX = width;
        transform.SizeY = height;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        parent.AddChild(child);
        return child;
    }

    [Fact]
    public void StackHonorsPreferredHeightFromLayoutElement()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Stack);
        layout.Direction = LayoutDirection.Vertical;
        layout.Padding = 4;
        var a = MakeChild(go, 20, 10);
        a.AddComponent<LayoutElementComponent>().PreferredHeight = 30f;
        var b = MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyStackLayout(go);

        Assert.Equal(new Vector2(4, 4), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(4, 4 + 30 + 4), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(30f, a.GetComponent<TransformComponent>().SizeY);
    }

    [Fact]
    public void StackFlexibleChildFillsLeftoverMainAxisSpace()
    {
        var (go, layout, panelTransform) = MakeLayoutPanel(LayoutType.Stack);
        layout.Direction = LayoutDirection.Vertical;
        layout.Padding = 0;
        panelTransform.SizeX = 100;
        panelTransform.SizeY = 300;

        var fixedChild = MakeChild(go, 100, 50);
        var flexChild = MakeChild(go, 100, 10);
        var flexElement = flexChild.AddComponent<LayoutElementComponent>();
        flexElement.PreferredHeight = 0f;
        flexElement.FlexibleHeight = 1f;

        new UILayoutSystem().ApplyStackLayout(go);

        Assert.Equal(new Vector2(0, 0), fixedChild.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(0, 50), flexChild.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(250f, flexChild.GetComponent<TransformComponent>().SizeY, 3);
    }

    [Fact]
    public void FlowHonorsPreferredWidthForWrapping()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Flow);
        layout.Direction = LayoutDirection.Horizontal;
        layout.Padding = 0;
        layout.WrapWidth = 100;
        var a = MakeChild(go, 20, 20);
        a.AddComponent<LayoutElementComponent>().PreferredWidth = 60f;
        var b = MakeChild(go, 20, 20);
        b.AddComponent<LayoutElementComponent>().PreferredWidth = 60f;

        new UILayoutSystem().ApplyFlowLayout(go);

        Assert.Equal(new Vector2(0, 0), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(0, 20), b.GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void FlowFlexibleChildrenShareLineWidth()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Flow);
        layout.Direction = LayoutDirection.Horizontal;
        layout.Padding = 0;
        layout.WrapWidth = 100;
        var a = MakeChild(go, 10, 20);
        var aLe = a.AddComponent<LayoutElementComponent>();
        aLe.PreferredWidth = 0f;
        aLe.FlexibleWidth = 1f;
        var b = MakeChild(go, 10, 20);
        var bLe = b.AddComponent<LayoutElementComponent>();
        bLe.PreferredWidth = 0f;
        bLe.FlexibleWidth = 1f;

        new UILayoutSystem().ApplyFlowLayout(go);

        var at = a.GetComponent<TransformComponent>();
        var bt = b.GetComponent<TransformComponent>();
        Assert.Equal(new Vector2(0, 0), at.LocalPosition);
        Assert.Equal(50f, at.SizeX, 3);
        Assert.Equal(new Vector2(50, 0), bt.LocalPosition);
        Assert.Equal(50f, bt.SizeX, 3);
    }

    [Fact]
    public void GridAutoCellUsesLayoutElementPreferredSize()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Grid);
        layout.Columns = 2;
        layout.Padding = 0;
        var a = MakeChild(go, 20, 10);
        var aLe = a.AddComponent<LayoutElementComponent>();
        aLe.PreferredWidth = 80f;
        aLe.PreferredHeight = 30f;
        var b = MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyGridLayout(go);

        Assert.Equal(new Vector2(0, 0), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(80, 0), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(80f, a.GetComponent<TransformComponent>().SizeX);
        Assert.Equal(30f, a.GetComponent<TransformComponent>().SizeY);
    }

    [Fact]
    public void GridFlexibleChildFillsFixedCell()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Grid);
        layout.Columns = 1;
        layout.Padding = 0;
        layout.CellWidth = 100;
        layout.CellHeight = 50;
        var a = MakeChild(go, 20, 10);
        var le = a.AddComponent<LayoutElementComponent>();
        le.FlexibleWidth = 1f;
        le.FlexibleHeight = 1f;

        new UILayoutSystem().ApplyGridLayout(go);

        Assert.Equal(100f, a.GetComponent<TransformComponent>().SizeX);
        Assert.Equal(50f, a.GetComponent<TransformComponent>().SizeY);
    }

    [Fact]
    public void LayoutElementUnauthoredLeavesLegacyLayoutUnchanged()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Stack);
        layout.Padding = 4;
        var a = MakeChild(go, 20, 10);
        a.AddComponent<LayoutElementComponent>(); // all defaults = unset
        var b = MakeChild(go, 20, 10);
        b.AddComponent<LayoutElementComponent>();

        new UILayoutSystem().ApplyStackLayout(go);

        Assert.Equal(new Vector2(4, 4), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(4, 4 + 10 + 4), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(10f, a.GetComponent<TransformComponent>().SizeY);
    }

    [Fact]
    public void LayoutElementIgnoreLayoutSkipsChild()
    {
        var (go, layout, _) = MakeLayoutPanel(LayoutType.Stack);
        layout.Padding = 0;
        var a = MakeChild(go, 20, 10);
        var le = a.AddComponent<LayoutElementComponent>();
        le.IgnoreLayout = true;
        var b = MakeChild(go, 20, 10);
        b.GetComponent<TransformComponent>().LocalPosition = new Vector2(99, 99);

        new UILayoutSystem().ApplyStackLayout(go);

        Assert.Equal(Vector2.Zero, a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(Vector2.Zero, b.GetComponent<TransformComponent>().LocalPosition);
    }

    // ---- ContentSizeFitter ----

    [Fact]
    public void ContentSizeFitterUnconstrainedIsInert()
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.SizeX = 33;
        transform.SizeY = 44;
        transform.ScaleX = 1;
        transform.ScaleY = 1;
        var fitter = go.AddComponent<ContentSizeFitterComponent>();
        Assert.Equal(ContentSizeFitterMode.Unconstrained, fitter.HorizontalFit);
        Assert.Equal(ContentSizeFitterMode.Unconstrained, fitter.VerticalFit);

        new UILayoutSystem().ApplyContentSizeFitter(go);

        Assert.Equal(33f, transform.SizeX);
        Assert.Equal(44f, transform.SizeY);
    }

    [Fact]
    public void ContentSizeFitterUsesLayoutElementPreferredAndMin()
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.SizeX = 16;
        transform.SizeY = 16;
        transform.ScaleX = 1;
        transform.ScaleY = 1;
        var le = go.AddComponent<LayoutElementComponent>();
        le.MinWidth = 60f;
        le.PreferredWidth = 120f;
        le.MinHeight = 35f;
        le.PreferredHeight = 20f; // clamped up to MinHeight by PreferredSize
        var fitter = go.AddComponent<ContentSizeFitterComponent>();
        fitter.HorizontalFit = ContentSizeFitterMode.PreferredSize;
        fitter.VerticalFit = ContentSizeFitterMode.PreferredSize;

        new UILayoutSystem().ApplyContentSizeFitter(go);

        Assert.Equal(120f, transform.SizeX);
        Assert.Equal(35f, transform.SizeY);
    }

    [Fact]
    public void ContentSizeFitterMinSizeUsesMinThenFallsBackToPreferred()
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.SizeX = 16;
        transform.SizeY = 16;
        transform.ScaleX = 1;
        transform.ScaleY = 1;
        var le = go.AddComponent<LayoutElementComponent>();
        le.MinWidth = 70f;
        le.PreferredWidth = 120f;
        le.PreferredHeight = 55f;
        var fitter = go.AddComponent<ContentSizeFitterComponent>();
        fitter.HorizontalFit = ContentSizeFitterMode.MinSize;
        fitter.VerticalFit = ContentSizeFitterMode.MinSize;

        new UILayoutSystem().ApplyContentSizeFitter(go);

        Assert.Equal(70f, transform.SizeX);
        Assert.Equal(55f, transform.SizeY);
    }

    [Fact]
    public void ContentSizeFitterRunsThroughSystemUpdateForFitterOnlyEntity()
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.ScaleX = 1;
        transform.ScaleY = 1;
        var le = go.AddComponent<LayoutElementComponent>();
        le.PreferredWidth = 90f;
        le.PreferredHeight = 45f;
        var fitter = go.AddComponent<ContentSizeFitterComponent>();
        fitter.HorizontalFit = ContentSizeFitterMode.PreferredSize;
        fitter.VerticalFit = ContentSizeFitterMode.PreferredSize;

        new UILayoutSystem().Update(new HashSet<GameObject> { go }, 0f);

        Assert.Equal(90f, transform.SizeX);
        Assert.Equal(45f, transform.SizeY);
    }

    [Fact]
    public void ContentSizeFitterWithoutFontLeavesLabelSizeUnchanged()
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var transform = go.GetComponent<TransformComponent>();
        transform.SizeX = 40;
        transform.SizeY = 12;
        transform.ScaleX = 1;
        transform.ScaleY = 1;
        var label = go.AddComponent<LabelComponent>();
        label.Text = "Hello";
        var fitter = go.AddComponent<ContentSizeFitterComponent>();
        fitter.HorizontalFit = ContentSizeFitterMode.PreferredSize;
        fitter.VerticalFit = ContentSizeFitterMode.PreferredSize;

        Assert.False(UILayoutSystem.TryMeasureLabelPreferredSize(label, transform, out _));

        new UILayoutSystem().ApplyContentSizeFitter(go);

        Assert.Equal(40f, transform.SizeX);
        Assert.Equal(12f, transform.SizeY);
    }

    // ---- serialization ----

    [Fact]
    public void NewLayoutComponentsAndStretchPropertiesRoundTripThroughComponentSerializer()
    {
        var sourceGo = new GameObject();
        var sourceElement = sourceGo.AddComponent<PanelComponent>();
        sourceElement.StretchHorizontal = true;
        sourceElement.StretchVertical = true;
        sourceElement.StretchMarginLeft = 3f;
        sourceElement.StretchMarginRight = 4f;
        sourceElement.StretchMarginTop = 5f;
        sourceElement.StretchMarginBottom = 6f;
        var sourceLe = sourceGo.AddComponent<LayoutElementComponent>();
        sourceLe.MinWidth = 10f;
        sourceLe.PreferredWidth = 20f;
        sourceLe.FlexibleWidth = 2f;
        sourceLe.MinHeight = 7f;
        sourceLe.PreferredHeight = 8f;
        sourceLe.FlexibleHeight = 3f;
        sourceLe.IgnoreLayout = true;
        var sourceFitter = sourceGo.AddComponent<ContentSizeFitterComponent>();
        sourceFitter.HorizontalFit = ContentSizeFitterMode.PreferredSize;
        sourceFitter.VerticalFit = ContentSizeFitterMode.MinSize;

        var targetGo = new GameObject();
        var targetElement = targetGo.AddComponent<PanelComponent>();
        var targetLe = targetGo.AddComponent<LayoutElementComponent>();
        var targetFitter = targetGo.AddComponent<ContentSizeFitterComponent>();
        ComponentSerializer.ImportComponent(targetElement, ComponentSerializer.ExportComponent(sourceElement));
        ComponentSerializer.ImportComponent(targetLe, ComponentSerializer.ExportComponent(sourceLe));
        ComponentSerializer.ImportComponent(targetFitter, ComponentSerializer.ExportComponent(sourceFitter));

        Assert.True(targetElement.StretchHorizontal);
        Assert.True(targetElement.StretchVertical);
        Assert.Equal(3f, targetElement.StretchMarginLeft);
        Assert.Equal(4f, targetElement.StretchMarginRight);
        Assert.Equal(5f, targetElement.StretchMarginTop);
        Assert.Equal(6f, targetElement.StretchMarginBottom);
        Assert.Equal(10f, targetLe.MinWidth);
        Assert.Equal(20f, targetLe.PreferredWidth);
        Assert.Equal(2f, targetLe.FlexibleWidth);
        Assert.Equal(7f, targetLe.MinHeight);
        Assert.Equal(8f, targetLe.PreferredHeight);
        Assert.Equal(3f, targetLe.FlexibleHeight);
        Assert.True(targetLe.IgnoreLayout);
        Assert.Equal(ContentSizeFitterMode.PreferredSize, targetFitter.HorizontalFit);
        Assert.Equal(ContentSizeFitterMode.MinSize, targetFitter.VerticalFit);
    }
}
