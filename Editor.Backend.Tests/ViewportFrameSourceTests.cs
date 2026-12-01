using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class ViewportFrameSourceTests : IDisposable
{
    private const string FirstScenePath = "Scenes/First.scene";
    private const string SecondScenePath = "Scenes/Second.scene";

    private readonly string _root;

    public ViewportFrameSourceTests()
    {
        _root = Path.Combine(
            AppContext.BaseDirectory,
            "viewport-frame-fixtures",
            $"project-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        ProjectManifestSerializer.Save(
            ProjectLayout.GetManifestPath(_root),
            new ProjectManifest { ProjectName = "ViewportFrameTest" });
        SaveTestScene(FirstScenePath, "First");
        SaveTestScene(SecondScenePath, "Second");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void NoFrameBeforeProjectOpen()
    {
        var session = CreateSession();
        var source = new EditorViewportFrameSource(session);

        Assert.False(source.TryGetFrame(out _));
    }

    [Fact]
    public void FrameExposesActiveHostSceneAndPlayState()
    {
        var session = CreateSessionWithOpenProject();
        var source = new EditorViewportFrameSource(session);

        Assert.True(source.TryGetFrame(out var frame));
        Assert.NotNull(frame.Host.Scene);
        Assert.Same(frame.Host.Scene, frame.Scene);
        Assert.Equal(frame.Host.Session, frame.Session);
        Assert.False(frame.PlayModeActive);
        Assert.Equal(
            Path.Combine(_root, "Content", "Bin", "Content"),
            frame.ContentRoot);
    }

    [Fact]
    public void FrameReportsPlayingAfterPlay()
    {
        var session = CreateSessionWithOpenProject();
        var source = new EditorViewportFrameSource(session);

        session.Play();

        Assert.True(source.TryGetFrame(out var frame));
        Assert.True(frame.PlayModeActive);
        Assert.Same(frame.Host.Scene, frame.Scene);
    }

    [Fact]
    public void ReturnsReplacementHostAfterCommit()
    {
        var session = CreateSessionWithOpenProject();
        var source = new EditorViewportFrameSource(session);
        Assert.True(source.TryGetFrame(out var first));

        session.Activate(SecondScenePath);

        Assert.True(source.TryGetFrame(out var second));
        Assert.NotSame(first.Host, second.Host);
        Assert.Same(second.Host.Scene, second.Scene);
    }

    [Fact]
    public void RendererHandlerSurvivesHostReplacement()
    {
        var session = CreateSessionWithOpenProject();
        var source = new EditorViewportFrameSource(session);
        GameScene? seenScene = null;
        SessionGlobals? seenSession = null;
        var calls = 0;
        source.SetRenderer((scene, globals) =>
        {
            seenScene = scene;
            seenSession = globals;
            calls++;
        });
        Assert.True(source.TryGetFrame(out var first));

        first.Host.Render();
        Assert.Equal(1, calls);
        Assert.Same(first.Scene, seenScene);
        Assert.Same(first.Session, seenSession);

        session.Activate(SecondScenePath);
        Assert.True(source.TryGetFrame(out var second));
        second.Host.Render();
        Assert.Equal(2, calls);
        Assert.Same(second.Scene, seenScene);
        Assert.Same(second.Session, seenSession);
    }

    private EditorSceneSession CreateSession()
        => new(new UserSettingsService(Path.Combine(_root, "settings.json")));

    private EditorSceneSession CreateSessionWithOpenProject()
    {
        var session = CreateSession();
        session.OpenProject(new ProjectInfoDto(
            _root,
            "ViewportFrameTest",
            "1.0.0",
            "1",
            FirstScenePath,
            new[] { FirstScenePath, SecondScenePath },
            new[] { "Desktop" }));
        return session;
    }

    private void SaveTestScene(string relativePath, string sceneName)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "ViewportFrameTest",
        };
        var globals = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: globals) { SceneName = sceneName };
        scene.Spawn("ARoot", 0f, 0f);

        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
