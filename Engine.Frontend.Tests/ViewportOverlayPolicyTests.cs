using Editor.Backend.Viewport;
using Engine.Core.Runtime;
using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

public class ViewportOverlayPolicyTests
{
    [Fact]
    public void NullSelectionDoesNotDraw()
    {
        var frame = new EditorViewportFrame(null!, new SessionGlobals(new EngineContext()), null!, false, string.Empty, null, "Translate");
        Assert.False(ViewportOverlayPolicy.ShouldDraw(frame));
    }

    [Fact]
    public void TilePaintDoesNotDraw()
    {
        var frame = new EditorViewportFrame(null!, new SessionGlobals(new EngineContext()), null!, false, string.Empty, "id", "TilePaint");
        Assert.False(ViewportOverlayPolicy.ShouldDraw(frame));
    }

    [Fact]
    public void PlayingDoesNotDraw()
    {
        var frame = new EditorViewportFrame(null!, new SessionGlobals(new EngineContext()), null!, true, string.Empty, "id", "Translate");
        Assert.False(ViewportOverlayPolicy.ShouldDraw(frame));
    }

    [Fact]
    public void ValidSelectionInEditorDraws()
    {
        var frame = new EditorViewportFrame(null!, new SessionGlobals(new EngineContext()), null!, false, string.Empty, "id", "Translate");
        Assert.True(ViewportOverlayPolicy.ShouldDraw(frame));
    }
}
