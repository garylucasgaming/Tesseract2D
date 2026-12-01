using Engine.Frontend.Viewport;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Frontend.Tests;

public class ViewportGizmoLayoutTests
{
    [Fact]
    public void TranslateHandlesUseRenderOrigin()
    {
        // WorldPosition center (10,20), RenderTopLeft (0,0), size 20x40 scale 1
        var target = new ViewportGizmoTarget(X: 10, Y: 20, Width: 20, Height: 40, ScaleX: 1, ScaleY: 1, Left: 0, Top: 0);
        var handles = ViewportGizmoLayout.GetHandles(target, "Translate");

        Assert.Equal(new Vector2(10, 20), handles.Center);
        Assert.Equal(new Vector2(0, 0), handles.BaseCorner);
        Assert.Equal(new Vector2(20 + 50, 0), handles.TranslateXEnd);
        Assert.Equal(new Vector2(0, 40 + 50), handles.TranslateYEnd);
    }

    [Fact]
    public void SizeHandlesUseRenderOrigin()
    {
        var target = new ViewportGizmoTarget(X: 10, Y: 20, Width: 20, Height: 40, ScaleX: 1, ScaleY: 1, Left: 0, Top: 0);
        var handles = ViewportGizmoLayout.GetHandles(target, "Size");

        Assert.Equal(new Vector2(20, 20), handles.SizeRightMid);
        Assert.Equal(new Vector2(10, 40), handles.SizeBottomMid);
        Assert.Equal(new Vector2(20, 40), handles.SizeCorner);
    }
}
