using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source contracts for the live viewport. A Photino/MonoGame render loop cannot be
/// constructed in this headless suite, so these tests guard the exact frame-driving
/// and render-order strings that replace the placeholder-only path.
/// </summary>
public sealed class LiveViewportContractTests
{
    private const string NoFrameGuard = "if (!_frameSource.TryGetFrame(out var frame))";

    [Fact]
    public void NoFrameKeepsPlaceholderPathWithoutThrowing()
    {
        var source = LinkedSource("viewport", "FrontendGame.cs");

        Assert.Contains(NoFrameGuard, source, StringComparison.Ordinal);
        Assert.Contains("DrawAmbientGlow", source, StringComparison.Ordinal);
        Assert.Contains("frame.Host.Update", source, StringComparison.Ordinal);

        var guardIndex = source.IndexOf(NoFrameGuard, StringComparison.Ordinal);
        var updateIndex = source.IndexOf("frame.Host.Update", StringComparison.Ordinal);
        Assert.True(guardIndex >= 0 && updateIndex > guardIndex);
    }

    [Fact]
    public void ResolvesFrameEveryUpdateAndDraw()
    {
        var source = LinkedSource("viewport", "FrontendGame.cs");
        var drawIndex = source.IndexOf("protected override void Draw", StringComparison.Ordinal);

        Assert.True(drawIndex > 0);
        Assert.Contains(NoFrameGuard, source[..drawIndex], StringComparison.Ordinal);
        Assert.Contains(NoFrameGuard, source[drawIndex..], StringComparison.Ordinal);
    }

    [Fact]
    public void FixedTicksOnlyWhilePlaying()
    {
        var source = LinkedSource("viewport", "FrontendGame.cs");

        Assert.Contains("TargetTickTime = 1f / 60f", source, StringComparison.Ordinal);
        Assert.Contains("frame.Host.Context.PlayState = frame.PlayModeActive", source, StringComparison.Ordinal);
        Assert.Contains("_physicsAccumulator += deltaTime", source, StringComparison.Ordinal);
        Assert.Contains("if (frame.PlayModeActive)", source, StringComparison.Ordinal);
        Assert.Contains("_host.TickUpdate(TargetTickTime)", source, StringComparison.Ordinal);
        Assert.Contains("_physicsAccumulator -= TargetTickTime", source, StringComparison.Ordinal);
        Assert.Contains("_physicsAccumulator = 0f", source, StringComparison.Ordinal);
        Assert.Contains("frame.Host.Render()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LiveRenderOrderMatchesWinFormsSequence()
    {
        var source = LinkedSource("viewport", "FrontendViewportRenderer.cs");

        AssertOrdered(
            source,
            "GetViewMatrix",
            "scene.Render",
            "scene.Systems.Render",
            "UISpace.World",
            "UISpace.Screen",
            "PointClamp",
            "UISpace.Screen");

        Assert.DoesNotContain("DrawSelectionBox", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DrawTelemetryStrip", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DrawModeStrip", source, StringComparison.Ordinal);
    }

    [Fact]
    public void UsesBinContentRoot()
    {
        var frameSource = RepoSource("Editor.Backend", "Scenes", "EditorSceneSession.cs");
        var gameSource = LinkedSource("viewport", "FrontendGame.cs");

        Assert.Contains(
            "ProjectPaths.GetContentRuntimeRoot(rootPath, manifest)",
            frameSource,
            StringComparison.Ordinal);
        Assert.Contains("Content.RootDirectory = frame.ContentRoot", gameSource, StringComparison.Ordinal);

        var frontendSources = new[]
        {
            LinkedSource("viewport", "FrontendGame.cs"),
            LinkedSource("viewport", "FrontendViewportRenderer.cs"),
            LinkedSource("Program.cs"),
        };
        foreach (var source in frontendSources)
            Assert.DoesNotContain("MGCB", source, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UsesLiveInputSource()
    {
        var source = LinkedSource("Program.cs");

        Assert.Contains("new EditorBackendHost(() => new EditorInputSource(forwardedViewportInput))", source, StringComparison.Ordinal);
        Assert.Contains("host.ViewportFrames,", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewportForwardsWindowFocusLossToClearHeldInput()
    {
        var shell = RepoSource("Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx");
        Assert.Contains("window.addEventListener('blur', onWindowBlur)", shell, StringComparison.Ordinal);
        Assert.Contains("kind: 'focus', focused: false", shell, StringComparison.Ordinal);

        var launcher = RepoSource("Engine.Frontend", "Shell", "LauncherWindow.cs");
        Assert.Contains("forwarder.SetWindowFocused(focused)", launcher, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewportForwardsBrowserPasteAndClipboardCopyBridge()
    {
        var shell = RepoSource("Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx");
        Assert.Contains("onPaste={handleViewportPaste}", shell, StringComparison.Ordinal);
        Assert.Contains("kind: 'paste', text", shell, StringComparison.Ordinal);
        Assert.Contains("envelope?.type === 'viewport-clipboard-set'", shell, StringComparison.Ordinal);
        Assert.Contains("navigator.clipboard?.writeText", shell, StringComparison.Ordinal);

        var launcher = RepoSource("Engine.Frontend", "Shell", "LauncherWindow.cs");
        Assert.Contains("forwarder.QueueTextInput(text)", launcher, StringComparison.Ordinal);

        var program = LinkedSource("Program.cs");
        Assert.Contains("new EditorClipboardBackend(", program, StringComparison.Ordinal);
        Assert.Contains("Clipboard.Backend =", program, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateCatchesLiveFrameFailureAndStillReachesBaseUpdate()
    {
        var source = LinkedSource("viewport", "FrontendGame.cs");
        var updateStart = source.IndexOf("protected override void Update", StringComparison.Ordinal);
        var drawStart = source.IndexOf("protected override void Draw", StringComparison.Ordinal);
        Assert.True(updateStart >= 0 && drawStart > updateStart);
        var update = source[updateStart..drawStart];

        var tryIndex = update.IndexOf("try", StringComparison.Ordinal);
        var updateIndex = update.IndexOf("frame.Host.Update", StringComparison.Ordinal);
        var catchIndex = update.IndexOf("catch (Exception exception)", StringComparison.Ordinal);
        Assert.True(tryIndex >= 0 && updateIndex > tryIndex,
            "Expected the live-frame work to be inside a try block.");
        Assert.True(catchIndex > updateIndex,
            "Expected a catch after the live-frame work.");
        Assert.Contains("Log.Error", update[catchIndex..], StringComparison.Ordinal);
        Assert.Contains("base.Update(gameTime);", update[catchIndex..], StringComparison.Ordinal);
    }

    [Fact]
    public void DrawCatchesLiveRenderFailureAndFallsBackToPlaceholder()
    {
        var source = LinkedSource("viewport", "FrontendGame.cs");
        var drawStart = source.IndexOf("protected override void Draw", StringComparison.Ordinal);
        Assert.True(drawStart >= 0);
        var draw = source[drawStart..];

        var tryIndex = draw.IndexOf("try", StringComparison.Ordinal);
        var renderIndex = draw.IndexOf("frame.Host.Render()", StringComparison.Ordinal);
        var catchIndex = draw.IndexOf("catch (Exception exception)", StringComparison.Ordinal);
        Assert.True(tryIndex >= 0 && renderIndex > tryIndex,
            "Expected frame.Host.Render() to be inside a try block.");
        Assert.True(catchIndex > renderIndex,
            "Expected a catch after frame.Host.Render().");
        Assert.Contains("Log.Error", draw[catchIndex..], StringComparison.Ordinal);
        var fallbackIndex = draw.IndexOf("DrawPlaceholder(gameTime);", catchIndex, StringComparison.Ordinal);
        Assert.True(fallbackIndex > catchIndex,
            "Expected DrawPlaceholder(gameTime) after the caught render failure.");
    }

    [Fact]
    public void CameraBatchEndsWhenLiveSceneRenderThrows()
    {
        const string cameraBegin = "_spriteBatch.Begin(transformMatrix: viewMatrix);";
        const string playBegin = "_spriteBatch.Begin(samplerState: SamplerState.PointClamp);";
        const string end = "_spriteBatch.End();";
        var source = LinkedSource("viewport", "FrontendViewportRenderer.cs");

        var beginIndex = source.IndexOf(cameraBegin, StringComparison.Ordinal);
        var playBeginIndex = source.IndexOf(playBegin, StringComparison.Ordinal);
        Assert.True(beginIndex >= 0 && playBeginIndex > beginIndex,
            "Expected the camera batch before the play-mode UI batch.");

        var tryIndex = IndexOfAfter(source, "try", beginIndex);
        var finallyIndex = IndexOfAfter(source, "finally", tryIndex);
        var endIndex = IndexOfAfter(source, end, finallyIndex);

        Assert.True(tryIndex > beginIndex && tryIndex < playBeginIndex,
            "Expected camera-batch drawing to be inside a try block.");
        Assert.True(finallyIndex > tryIndex && finallyIndex < playBeginIndex,
            "Expected the camera batch to have a finally block.");
        Assert.True(endIndex > finallyIndex && endIndex < playBeginIndex,
            "Expected End() in the camera batch's finally block before the next Begin().");
    }

    [Fact]
    public void PlayModeUiBatchEndsWhenLiveUiRenderThrows()
    {
        const string playBegin = "_spriteBatch.Begin(samplerState: SamplerState.PointClamp);";
        const string end = "_spriteBatch.End();";
        var source = LinkedSource("viewport", "FrontendViewportRenderer.cs");

        var beginIndex = source.IndexOf(playBegin, StringComparison.Ordinal);
        Assert.True(beginIndex >= 0, "Expected the play-mode UI batch.");

        var tryIndex = IndexOfAfter(source, "try", beginIndex);
        var finallyIndex = IndexOfAfter(source, "finally", tryIndex);
        var endIndex = IndexOfAfter(source, end, finallyIndex);

        Assert.True(tryIndex > beginIndex,
            "Expected play-mode UI rendering to be inside a try block.");
        Assert.True(finallyIndex > tryIndex,
            "Expected the play-mode UI batch to have a finally block.");
        Assert.True(endIndex > finallyIndex,
            "Expected End() in the play-mode UI batch's finally block.");
    }

    [Fact]
    public void LiveRendererReadsGridAndAxisColorsFromThemeState()
    {
        var source = LinkedSource("viewport", "FrontendViewportRenderer.cs");

        foreach (var token in new[] { "canvas", "gridMinor", "gridMajor", "axisX", "axisY" })
        {
            Assert.Contains($"theme.Current.Colors[\"{token}\"]", source, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(
            "EditorTheme.WithAlpha(EditorTheme.Cyan, 24)",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PlaceholderGridReadsColorsFromThemeState()
    {
        var source = LinkedSource("viewport", "FrontendGame.cs");
        var gridStart = source.IndexOf("private void DrawGrid", StringComparison.Ordinal);
        var axesStart = source.IndexOf("private void DrawAxes", StringComparison.Ordinal);
        Assert.True(gridStart >= 0 && axesStart > gridStart);

        var grid = source[gridStart..axesStart];
        Assert.Contains("theme.Current.Colors[\"gridMinor\"]", grid, StringComparison.Ordinal);
        Assert.Contains("theme.Current.Colors[\"gridMajor\"]", grid, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsChangedRefreshesFrontendThemeState()
    {
        var source = LinkedSource("Program.cs");

        Assert.Contains("new FrontendThemeState(", source, StringComparison.Ordinal);
        Assert.Contains("EditorEventTypes.SettingsChanged", source, StringComparison.Ordinal);
        Assert.Contains("themeState.Apply(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void AlphaTodoRecordsViewportConcurrencyCheck()
    {
        var doc = RepoSource("docs", "archive", "14-alpha-todo.md");

        Assert.Contains("accepted 2026-12-01", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "Residual background-viewport vs main-thread command concurrency check accepted 2026-12-04",
            doc,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FrontendGameUpdatesCameraControllerInsideHostCallback()
    {
        var source = RepoSource("Engine.Frontend", "Viewport", "FrontendGame.cs");
        Assert.Contains("frame.Host.Update(deltaTime, _beforeSceneUpdate, captureInput: false)", source, StringComparison.Ordinal);
        var callback = source.IndexOf("private void BeforeSceneUpdate()", StringComparison.Ordinal);
        Assert.True(callback >= 0);

        var body = source[callback..];
        Assert.Contains("_cameraController.Update(", body, StringComparison.Ordinal);
        Assert.Contains("_simulationState.PlayModeActive", body, StringComparison.Ordinal);
        Assert.Contains("frame.Session.SetViewport(GraphicsDevice.Viewport)", body, StringComparison.Ordinal);
        Assert.Contains("GetSystem<UIInputSystem>()?.SetViewport(GraphicsDevice.Viewport)", body, StringComparison.Ordinal);
    }

    [Fact]
    public void RendererUsesSessionEditorCamera()
    {
        var source = RepoSource("Engine.Frontend", "Viewport", "FrontendViewportRenderer.cs");

        Assert.Contains("var camera = frame.PlayModeActive && scene.HasActiveCamera", source, StringComparison.Ordinal);
        Assert.Contains("? scene.ActiveCamera", source, StringComparison.Ordinal);
        Assert.Contains(": session.EditorCamera;", source, StringComparison.Ordinal);
        Assert.Contains("var viewMatrix = camera.GetViewMatrix(gameViewport);", source, StringComparison.Ordinal);
        Assert.Contains("_spriteBatch.Begin(transformMatrix: viewMatrix);", source, StringComparison.Ordinal);
        Assert.Contains("var camera = session.EditorCamera;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_simulationState.EditorCamera", source, StringComparison.Ordinal);
    }

    private static int IndexOfAfter(string source, string token, int startIndex)
        => startIndex < 0 ? -1 : source.IndexOf(token, startIndex, StringComparison.Ordinal);

    private static void AssertOrdered(string source, params string[] tokens)
    {
        var cursor = 0;
        foreach (var token in tokens)
        {
            var index = source.IndexOf(token, cursor, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Expected '{token}' after index {cursor} in renderer source.");
            cursor = index + token.Length;
        }
    }

    private static string LinkedSource(params string[] segments)
        => File.ReadAllText(Path.Combine([AppContext.BaseDirectory, .. segments]));

    private static string RepoSource(params string[] segments)
        => File.ReadAllText(Path.Combine([RepositoryRoot, .. segments]));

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
