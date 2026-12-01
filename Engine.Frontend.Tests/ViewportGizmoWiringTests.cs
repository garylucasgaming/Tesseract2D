using Xunit;

namespace Engine.Frontend.Tests;

public class ViewportGizmoWiringTests
{
    [Fact]
    public void FrontendGameSuppressesEditorInputDuringGizmoDrag()
    {
        var source = ReadFrontendSource("Viewport", "FrontendGame.cs");
        Assert.Contains("ShouldSuppressEditorInput", source, StringComparison.Ordinal);
        Assert.Contains("ViewportGizmoController", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ProgramDispatchesGizmoRequests()
    {
        var source = ReadFrontendSource("Program.cs");
        Assert.Contains("ViewportGizmoEditRequest", source, StringComparison.Ordinal);
        Assert.Contains("transform.translate", source, StringComparison.Ordinal);
    }

    [Fact]
    public void FrameCarriesSelectionAndGizmoMode()
    {
        var frame = ReadRepoSource("Editor.Backend", "Viewport", "EditorViewportFrame.cs");
        var session = ReadRepoSource("Editor.Backend", "Scenes", "EditorSceneSession.cs");
        Assert.Contains("SelectedId", frame, StringComparison.Ordinal);
        Assert.Contains("GizmoMode", frame, StringComparison.Ordinal);
        Assert.Contains("_selectedId", session, StringComparison.Ordinal);
        Assert.Contains("_viewportMode", session, StringComparison.Ordinal);
    }

    [Fact]
    public void RendererReceivesFrame()
    {
        var renderer = ReadFrontendSource("Viewport", "FrontendViewportRenderer.cs");
        var game = ReadFrontendSource("Viewport", "FrontendGame.cs");
        Assert.Contains("Render(GameScene scene, SessionGlobals session, EditorViewportFrame frame)", renderer, StringComparison.Ordinal);
        Assert.Contains("_renderer.Render(frame.Scene, frame.Session, frame)", game, StringComparison.Ordinal);
    }

    private static string ReadFrontendSource(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { AppContext.BaseDirectory }.Concat(segments).ToArray()));

    private static string ReadRepoSource(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(segments).ToArray()));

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
