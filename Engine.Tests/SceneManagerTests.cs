using Engine.Core.ECS;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

public class SceneManagerTests
{
    [Fact]
    public void RegisterRejectsDuplicateName()
    {
        var manager = NewManager();

        manager.Register("Main", new GameScene(), 0);

        Assert.Throws<InvalidOperationException>(() =>
            manager.Register("Main", new GameScene(), 1));
    }

    [Fact]
    public void RegisterRejectsDuplicateLoadOrder()
    {
        var manager = NewManager();

        manager.Register("Main", new GameScene(), 0);

        Assert.Throws<InvalidOperationException>(() =>
            manager.Register("Overlay", new GameScene(), 0));
    }

    [Fact]
    public void ActiveScenesAreOrderedByLoadOrder()
    {
        var manager = NewManager();
        var late = new GameScene();
        var first = new GameScene();
        var middle = new GameScene();

        manager.Register("Late", late, 10);
        manager.Register("First", first, 0);
        manager.Register("Middle", middle, 5);
        manager.Activate("Late");
        manager.Activate("Middle");
        manager.Activate("First");

        Assert.Equal(new[] { first, middle, late }, manager.GetActiveScenes());
        Assert.Same(first, manager.PrimaryActiveScene);
    }

    [Fact]
    public void DeactivateRemovesSceneFromActiveSetAndShutsDownManagers()
    {
        var manager = NewManager();
        var scene = new GameScene();
        var sceneManager = new CountingGameManager();
        scene.Managers.AddManager(sceneManager);

        manager.Register("Main", scene, 0);
        manager.Activate("Main");
        manager.Deactivate("Main");

        Assert.False(manager.IsActive("Main"));
        Assert.Empty(manager.GetActiveScenes());
        Assert.Equal(1, sceneManager.ShutdownCount);
    }

    [Fact]
    public void UnloadRemovesRegistrationCompletely()
    {
        var manager = NewManager();
        var scene = new GameScene();

        manager.Register("Main", scene, 0);
        manager.Activate("Main");
        manager.SetSourcePath("Main", "Content/Assets/Scenes/Main.scene");
        manager.Unload("Main");

        Assert.False(manager.IsActive("Main"));
        Assert.Empty(manager.GetActiveScenes());
        Assert.Null(manager.GetSourcePath("Main"));
        Assert.Throws<KeyNotFoundException>(() => manager.Activate("Main"));
    }

    [Fact]
    public void SourcePathRoundTripsForNamedScene()
    {
        var manager = NewManager();
        manager.Register("Main", new GameScene(), 0);

        manager.SetSourcePath("Main", "Content/Assets/Scenes/Main.scene");

        Assert.Equal("Content/Assets/Scenes/Main.scene", manager.GetSourcePath("Main"));
    }

    [Fact]
    public void DeactivateAllAndLoadOrderHelpersCoverSceneSwitchNeeds()
    {
        var manager = NewManager();
        var first = new GameScene();
        var second = new GameScene();
        manager.Register("First", first, 0);
        manager.Register("Second", second, 1);
        manager.Activate("First");
        manager.Activate("Second");

        Assert.Equal("First", manager.FindRegisteredName("first"));
        Assert.Equal(2, manager.GetNextLoadOrder());

        manager.DeactivateAll();

        Assert.False(manager.IsActive("First"));
        Assert.False(manager.IsActive("Second"));
        Assert.Empty(manager.GetActiveScenes());
    }

    [Fact]
    public void ActiveScenesCacheReusesSnapshotAndRefreshesOnChanges()
    {
        var manager = NewManager();
        var first = new GameScene();
        var second = new GameScene();
        var third = new GameScene();
        manager.Register("First", first, 0);
        manager.Register("Second", second, 1);
        manager.Register("Third", third, 2);

        Assert.Empty(manager.GetActiveScenes());

        manager.Activate("Second");
        manager.Activate("First");
        var cached = manager.GetActiveScenes();
        Assert.Equal(new[] { first, second }, cached);
        Assert.Same(cached, manager.GetActiveScenes());

        manager.Deactivate("First");
        var afterDeactivate = manager.GetActiveScenes();
        Assert.Equal(new[] { second }, afterDeactivate);
        Assert.NotSame(cached, afterDeactivate);
        Assert.Equal(new[] { first, second }, cached);

        manager.Activate("Third");
        Assert.Equal(new[] { second, third }, manager.GetActiveScenes());

        manager.DeactivateAll();
        Assert.Empty(manager.GetActiveScenes());

        manager.Activate("First");
        Assert.Equal(new[] { first }, manager.GetActiveScenes());

        manager.Clear();
        Assert.Empty(manager.GetActiveScenes());
    }

    private static SceneManager NewManager()
    {
        var context = new EngineContext { CurrentProjectRoot = Path.GetTempPath() };
        return new SceneManager(context);
    }

    private sealed class CountingGameManager : GameManager
    {
        public int ShutdownCount { get; private set; }

        public override void Initialize()
        {
        }

        public override void Update(float deltaTime)
        {
        }

        public override void Shutdown() => ShutdownCount++;
    }
}
