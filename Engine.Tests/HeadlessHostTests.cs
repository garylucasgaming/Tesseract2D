using Engine.Core.ECS;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

public sealed class HeadlessHostTests
{
    [Fact]
    public void HeadlessHostRunsFiveFramesWithManagerLifecycle()
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        var host = new GameHost(context, session, new NullFrameRenderer());

        var scene = host.LoadScene(
            Path.Combine(fixtureRoot, "Content", "Assets", "Scenes", "Main.scene"));
        var manager = new CountingGameManager();
        scene.Managers.AddManager(manager);

        host.RunFrames(5, 1f / 60f);
        host.Shutdown();

        Assert.Same(scene, host.Scene);
        Assert.Same(scene, manager.ContextScene);
        Assert.Equal(1, manager.InitializeCount);
        Assert.Equal(5, manager.UpdateCount);
        Assert.Equal(1, manager.ShutdownCount);
    }

    [Fact]
    public void HeadlessHostSkipsInactiveManagerUpdatesButShutsItDown()
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        var host = new GameHost(context, session, new NullFrameRenderer());

        var scene = host.LoadScene(
            Path.Combine(fixtureRoot, "Content", "Assets", "Scenes", "Main.scene"));
        var manager = new CountingGameManager { IsActive = false };
        scene.Managers.AddManager(manager);

        host.RunFrames(3, 1f / 60f);
        host.Shutdown();

        Assert.Equal(0, manager.InitializeCount);
        Assert.Equal(0, manager.UpdateCount);
        Assert.Equal(1, manager.ShutdownCount);
    }

    [Fact]
    public void HostRunsTwoActiveScenesInLoadOrder()
    {
        var events = new List<string>();
        var renderer = new RecordingFrameRenderer();
        var host = NewHost(renderer);
        var first = NewScene(host);
        var second = NewScene(host);
        first.Managers.AddManager(new CountingGameManager("First", events));
        second.Managers.AddManager(new CountingGameManager("Second", events));

        host.RegisterScene("Second", second, 5);
        host.ActivateScene("Second");
        host.RegisterScene("First", first, 0);
        host.ActivateScene("First");

        host.RunFrames(1, 1f / 60f);

        Assert.Equal(new[] { "First.Update", "Second.Update" }, events);
        Assert.Equal(new[] { first, second }, renderer.Rendered);
        Assert.Same(first, host.Scene);
        Assert.Same(first, host.Context.ActiveScene);
    }

    [Fact]
    public void HostShutsDownAllRegisteredScenes()
    {
        var host = NewHost();
        var first = NewScene(host);
        var second = NewScene(host);
        var firstManager = new CountingGameManager();
        var secondManager = new CountingGameManager();
        first.Managers.AddManager(firstManager);
        second.Managers.AddManager(secondManager);

        host.RegisterScene("First", first, 0);
        host.ActivateScene("First");
        host.RegisterScene("Second", second, 1);
        host.RunFrames(2, 1f / 60f);
        host.Shutdown();

        Assert.Equal(1, firstManager.ShutdownCount);
        Assert.Equal(1, secondManager.ShutdownCount);
    }

    [Fact]
    public void DeactivatedSceneStopsUpdatingButCanReactivate()
    {
        var host = NewHost();
        var scene = NewScene(host);
        var manager = new CountingGameManager();
        scene.Managers.AddManager(manager);

        host.RegisterScene("Main", scene, 0);
        host.ActivateScene("Main");
        host.RunFrames(2, 1f / 60f);
        host.DeactivateScene("Main");
        host.RunFrames(2, 1f / 60f);

        Assert.Equal(2, manager.UpdateCount);
        Assert.Equal(1, manager.InitializeCount);
        Assert.Equal(1, manager.ShutdownCount);
        Assert.Null(host.Scene);

        host.ActivateScene("Main");
        host.RunFrames(1, 1f / 60f);

        Assert.Equal(3, manager.UpdateCount);
        Assert.Equal(2, manager.InitializeCount);
    }

    [Fact]
    public void IsPersistentManagerIsShutDownLikeAnyOther()
    {
        var host = NewHost();
        var scene = NewScene(host);
        var manager = new CountingGameManager();
        manager.MakePersistent();
        scene.Managers.AddManager(manager);

        host.RegisterScene("Persistent", scene, 0);
        host.ActivateScene("Persistent");
        host.RunFrames(1, 1f / 60f);
        host.Shutdown();

        Assert.True(manager.IsPersistent);
        Assert.Equal(1, manager.ShutdownCount);
    }

    [Fact]
    public void AttachSceneWithoutPathStillRefusesReload()
    {
        var host = NewHost();

        host.AttachScene(NewScene(host));

        Assert.False(host.TryExecuteCommand("scene.reload"));
        Assert.Throws<InvalidOperationException>(() => host.ReloadScene());
    }

    private static GameHost NewHost(IFrameRenderer? renderer = null)
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameHost(context, session, renderer ?? new NullFrameRenderer());
    }

    private static GameScene NewScene(GameHost host)
    {
        return new GameScene(host.Context, session: host.Session);
    }

    private sealed class RecordingFrameRenderer : IFrameRenderer
    {
        public List<GameScene> Rendered { get; } = new();

        public void Initialize(SessionGlobals session)
        {
        }

        public void Render(GameScene scene, SessionGlobals session) => Rendered.Add(scene);

        public void Shutdown()
        {
        }
    }

    private sealed class CountingGameManager : GameManager
    {
        private readonly string _name;
        private readonly List<string>? _events;

        public CountingGameManager(string name = "Manager", List<string>? events = null)
        {
            _name = name;
            _events = events;
        }

        public int InitializeCount { get; private set; }
        public int UpdateCount { get; private set; }
        public int ShutdownCount { get; private set; }

        public void MakePersistent() => IsPersistent = true;

        public override void Initialize() => InitializeCount++;

        public override void Update(float deltaTime)
        {
            UpdateCount++;
            _events?.Add($"{_name}.Update");
        }

        public override void Shutdown() => ShutdownCount++;
    }
}
