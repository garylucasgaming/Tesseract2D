using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Xunit;

namespace Editor.Backend.Tests;

public class ViewportRendererBridgeTests
{
    [Fact]
    public void RenderForwardsSceneAndSessionToRegisteredHandler()
    {
        var renderer = new EditorViewportFrameRenderer();
        var scene = CreateScene();
        var session = CreateSession();
        GameScene? seenScene = null;
        SessionGlobals? seenSession = null;

        renderer.SetHandler((s, context) => { seenScene = s; seenSession = context; });
        renderer.Render(scene, session);

        Assert.Same(scene, seenScene);
        Assert.Same(session, seenSession);
    }

    [Fact]
    public void RendererSurvivesHostShutdown()
    {
        var renderer = new EditorViewportFrameRenderer();
        var scene = CreateScene();
        var session = CreateSession();
        var calls = 0;

        renderer.SetHandler((_, _) => calls++);
        renderer.Shutdown();
        renderer.Render(scene, session);

        Assert.Equal(1, calls);
    }

    private static GameScene CreateScene()
        => new(session: CreateSession()) { SceneName = "RendererBridgeTest" };

    private static SessionGlobals CreateSession()
        => new(new EngineContext(), new NullInputSource());
}
