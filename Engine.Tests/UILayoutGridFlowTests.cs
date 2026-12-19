using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

// doc 35 sec. 3.2 — Grid and Flow layouts: real child positioning from the
// layout component's configuration (previously stubs). Positions use the same
// LocalPosition convention as the existing Stack layout (top-left origin,
// Padding as outer margin and gap).
public class UILayoutGridFlowTests
{
    private static GameObject MakeChild(GameObject parent, float width, float height, float scaleX = 1f, float scaleY = 1f)
    {
        var child = new GameObject();
        child.AddComponent<TransformComponent>();
        var transform = child.GetComponent<TransformComponent>();
        transform.SizeX = width;
        transform.SizeY = height;
        transform.ScaleX = scaleX;
        transform.ScaleY = scaleY;
        parent.AddChild(child);
        return child;
    }

    private static (GameObject go, LayoutComponent layout) MakeLayoutPanel(LayoutType type)
    {
        var go = new GameObject();
        go.AddComponent<TransformComponent>();
        var layout = go.AddComponent<LayoutComponent>();
        layout.Layout = type;
        return (go, layout);
    }

    // ---- Grid ----

    [Fact]
    public void GridPlacesChildrenRowMajorWithFixedCells()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Grid);
        layout.Padding = 10;
        layout.Columns = 2;
        layout.CellWidth = 100;
        layout.CellHeight = 50;
        var a = MakeChild(go, 20, 10);
        var b = MakeChild(go, 20, 10);
        var c = MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyGridLayout(go);

        Assert.Equal(new Vector2(10, 10), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(10 + 100 + 10, 10), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(10, 10 + 50 + 10), c.GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void GridAutoSizesCellsFromLargestChild()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Grid);
        layout.Padding = 10;
        layout.Columns = 2;
        // CellWidth/CellHeight 0 -> measured from children (widest/tallest).
        MakeChild(go, 30, 20);
        MakeChild(go, 10, 40);
        MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyGridLayout(go);

        var children = go.Children;
        // Cell = 30x40: col 0 x=10, col 1 x=10+30+10=50; rows y=10 and 10+40+10=60.
        Assert.Equal(new Vector2(10, 10), children[0].GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(50, 10), children[1].GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(10, 60), children[2].GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void GridSingleColumnStacksVertically()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Grid);
        layout.Padding = 0;
        layout.Columns = 1;
        layout.CellWidth = 40;
        layout.CellHeight = 30;
        var a = MakeChild(go, 20, 10);
        var b = MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyGridLayout(go);

        Assert.Equal(new Vector2(0, 0), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(0, 30), b.GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void GridIgnoresChildScaleInCellPositionsButMeasuresIt()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Grid);
        layout.Padding = 0;
        layout.Columns = 2;
        // Auto cells measured with scale: widest = 20*2 = 40, tallest = 10*3 = 30.
        MakeChild(go, 20, 10, scaleX: 2f, scaleY: 3f);
        MakeChild(go, 20, 10);
        MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyGridLayout(go);

        var children = go.Children;
        Assert.Equal(new Vector2(0, 0), children[0].GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(40, 0), children[1].GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(0, 30), children[2].GetComponent<TransformComponent>().LocalPosition);
    }

    // ---- Flow ----

    [Fact]
    public void FlowHorizontalLaysOutAlongXWithoutWrap()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Flow);
        layout.Padding = 5;
        layout.Direction = LayoutDirection.Horizontal;
        var a = MakeChild(go, 30, 20);
        var b = MakeChild(go, 40, 20);
        var c = MakeChild(go, 50, 20);

        new UILayoutSystem().ApplyFlowLayout(go);

        Assert.Equal(new Vector2(5, 5), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(5 + 30 + 5, 5), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(5 + 30 + 5 + 40 + 5, 5), c.GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void FlowHorizontalWrapsAtWrapWidth()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Flow);
        layout.Padding = 5;
        layout.Direction = LayoutDirection.Horizontal;
        layout.WrapWidth = 100;
        var a = MakeChild(go, 40, 10);
        var b = MakeChild(go, 40, 10);
        var c = MakeChild(go, 40, 10);

        new UILayoutSystem().ApplyFlowLayout(go);

        // a: (5,5). b: content 40 + 40 = 80 <= 100 -> stays on row 1 at x=50.
        // c: 80 + 40 > 100 -> wraps to row 2 (cross step = child height 10 + gap 5).
        Assert.Equal(new Vector2(5, 5), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(50, 5), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(5, 20), c.GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void FlowVerticalWrapsAtWrapHeight()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Flow);
        layout.Padding = 5;
        layout.Direction = LayoutDirection.Vertical;
        layout.WrapHeight = 50;
        var a = MakeChild(go, 10, 20);
        var b = MakeChild(go, 10, 20);
        var c = MakeChild(go, 10, 20);

        new UILayoutSystem().ApplyFlowLayout(go);

        // a: (5,5). b: 20+20 <= 50 -> (5,30). c: 40+20 > 50 -> wraps to column 2.
        Assert.Equal(new Vector2(5, 5), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(5, 30), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(20, 5), c.GetComponent<TransformComponent>().LocalPosition);
    }

    [Fact]
    public void FlowWrapHeightZeroMeansNoWrap()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Flow);
        layout.Padding = 0;
        layout.Direction = LayoutDirection.Vertical;
        layout.WrapHeight = 0;
        var a = MakeChild(go, 10, 20);
        var b = MakeChild(go, 10, 20);
        var c = MakeChild(go, 10, 20);

        new UILayoutSystem().ApplyFlowLayout(go);

        Assert.Equal(new Vector2(0, 0), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(0, 20), b.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(0, 40), c.GetComponent<TransformComponent>().LocalPosition);
    }

    // ---- Stack regression (existing behavior must not move) ----

    [Fact]
    public void StackLayoutUnchanged()
    {
        var (go, layout) = MakeLayoutPanel(LayoutType.Stack);
        layout.Padding = 4;
        layout.Direction = LayoutDirection.Vertical;
        var a = MakeChild(go, 20, 10);
        var b = MakeChild(go, 20, 10);

        new UILayoutSystem().ApplyStackLayout(go);

        Assert.Equal(new Vector2(4, 4), a.GetComponent<TransformComponent>().LocalPosition);
        Assert.Equal(new Vector2(4, 4 + 10 + 4), b.GetComponent<TransformComponent>().LocalPosition);
    }
}
