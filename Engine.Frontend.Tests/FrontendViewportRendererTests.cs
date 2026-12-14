using Editor.Backend.Viewport;
using Engine.Core.Runtime;
using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

public class FrontendViewportRendererTests
{
    [Fact]
    public void OverlayPolicyGatesSelectionModesAndPlay()
    {
        var session = new SessionGlobals(new EngineContext());
        Assert.False(ViewportOverlayPolicy.ShouldDraw(new EditorViewportFrame(null!, session, null!, false, string.Empty, null, "Translate")));
        Assert.False(ViewportOverlayPolicy.ShouldDraw(new EditorViewportFrame(null!, session, null!, false, string.Empty, "id", "TilePaint")));
        Assert.False(ViewportOverlayPolicy.ShouldDraw(new EditorViewportFrame(null!, session, null!, true, string.Empty, "id", "Translate")));
        Assert.True(ViewportOverlayPolicy.ShouldDraw(new EditorViewportFrame(null!, session, null!, false, string.Empty, "id", "Translate")));
    }

    [Fact]
    public void SelectionOverlayResolvesSelectedEntityByIndexedLookup()
    {
        // Overlay entity view: the selection and camera-FOV overlays resolve the
        // frame's SelectedId through the manager's indexed Guid lookup instead of
        // walking GetSerializableEntities() twice per frame (a fresh ToList plus a
        // Guid-to-string allocation and compare per entity, every editor frame).
        var source = ReadRendererSource();
        Assert.Contains("Guid.TryParseExact(selectedId, \"D\", out var id)", source, StringComparison.Ordinal);
        Assert.Contains("scene.Entities.Find(id)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetSerializableEntities", source, StringComparison.Ordinal);
    }

    [Fact]
    public void RendererUsesOverlayPolicyAndFramePlayModeGating()
    {
        var source = ReadRendererSource();
        // Source-contract: batch order/GPU pixel smoke remains manual because no headless GraphicsDevice harness exists.
        Assert.Contains("OverlayDrawsLastFrame = 0", source, StringComparison.Ordinal);
        Assert.Contains("ViewportOverlayPolicy.ShouldDraw(frame)", source, StringComparison.Ordinal);
        Assert.Contains("if (!frame.PlayModeActive)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void RendererLetterboxesAroundTheProjectResolution()
    {
        // Source-contract: bars are cleared over the full back buffer, batches run
        // with the device viewport on the game rectangle, and the full viewport is
        // restored in finally so the placeholder and next clear cover the window.
        // Bars are black (the lighting multiply drives unlit scene pixels to black,
        // so any lighter bar tint reads as a light leak at the letterbox edge), and
        // the game-area chrome knows play mode so the 1 px outline stays editor-only.
        var source = ReadRendererSource();
        Assert.Contains("var fullViewport = new XnaViewport(0, 0, backBuffer.BackBufferWidth, backBuffer.BackBufferHeight)", source, StringComparison.Ordinal);
        Assert.Contains("_graphicsDevice.Clear(Color.Black);", source, StringComparison.Ordinal);
        Assert.Contains("_graphicsDevice.Viewport = gameViewport;", source, StringComparison.Ordinal);
        Assert.Contains("DrawGameAreaChrome(gameViewport, frame.PlayModeActive, playBackground)", source, StringComparison.Ordinal);
        Assert.Contains("var viewMatrix = camera.GetViewMatrix(gameViewport)", source, StringComparison.Ordinal);
        Assert.Contains("_graphicsDevice.Viewport = fullViewport;", source, StringComparison.Ordinal);
    }

    [Fact]
    public void FrontendGameAppliesTheProjectResolutionFitBeforeInputAndRender()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "Viewport", "FrontendGame.cs"));
        Assert.Contains("ComputeGameViewport(frame)", source, StringComparison.Ordinal);
        Assert.Contains("GraphicsDevice.Viewport = gameViewport;", source, StringComparison.Ordinal);
        Assert.Contains("frame.Session.EditorCamera.ScreenToWorld(input.MousePosition, gameViewport)", source, StringComparison.Ordinal);
        Assert.Contains("ViewportLayout.GetTargetResolution", source, StringComparison.Ordinal);
    }

    private static string ReadRendererSource()
        => File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "Viewport", "FrontendViewportRenderer.cs"));

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
                root = root.Parent;
            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
