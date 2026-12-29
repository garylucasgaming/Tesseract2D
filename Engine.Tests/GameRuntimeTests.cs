using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

public sealed class GameRuntimeTests
{
    // ---------------------------------------------------------------- BF33

    [Fact]
    public void GlobalManagerLifecycleRunsThroughHost()
    {
        var host = NewHost();
        var global = new CountingGlobalManager();
        host.Runtime.Register(global);

        host.RunFrames(5, 1f / 60f);
        host.Shutdown();

        Assert.Equal(1, global.InitializeCount);
        Assert.Equal(5, global.UpdateCount);
        Assert.Equal(1, global.ShutdownCount);
        Assert.Same(host.Runtime, global.Runtime);
    }

    [Fact]
    public void GlobalManagersTickWithZeroActiveScenes()
    {
        var host = NewHost();
        var global = new CountingGlobalManager();
        host.Runtime.Register(global);

        host.RunFrames(2, 1f / 60f);

        Assert.Equal(1, global.InitializeCount);
        Assert.Equal(2, global.UpdateCount);
        Assert.Null(host.Scene);
    }

    [Fact]
    public void InactiveGlobalManagerIsSkippedButShutDown()
    {
        var host = NewHost();
        var global = new CountingGlobalManager { IsActive = false };
        host.Runtime.Register(global);

        host.RunFrames(3, 1f / 60f);
        host.Shutdown();

        Assert.Equal(0, global.InitializeCount);
        Assert.Equal(0, global.UpdateCount);
        Assert.Equal(1, global.ShutdownCount);
    }

    [Fact]
    public void RegisterRejectsDuplicateConcreteTypes()
    {
        var runtime = new GameRuntime();
        runtime.Register(new CountingGlobalManager());

        Assert.Throws<ArgumentException>(() => runtime.Register(new CountingGlobalManager()));
    }

    [Fact]
    public void UnregisterShutsDownInitializedManagerAndStopsUpdates()
    {
        var runtime = new GameRuntime();
        var global = new CountingGlobalManager();
        runtime.Register(global);

        runtime.Update(1f / 60f);
        Assert.Equal(1, global.InitializeCount);
        Assert.Equal(1, global.UpdateCount);

        Assert.True(runtime.Unregister(global));
        Assert.Equal(1, global.ShutdownCount);
        Assert.Empty(runtime.GetRegisteredManagers());

        runtime.Update(1f / 60f);
        Assert.Equal(1, global.UpdateCount);
        Assert.False(runtime.Unregister(global));
    }

    [Fact]
    public void UnregisterDuringAnotherManagersUpdateIsSafeAndSkipsRemovedManager()
    {
        var runtime = new GameRuntime();
        var victim = new ActionGlobalManager();
        var mutator = new SecondActionGlobalManager();
        runtime.Register(mutator);
        runtime.Register(victim);
        mutator.OnUpdate = () =>
        {
            Assert.True(runtime.Unregister(victim));
            Assert.False(runtime.Unregister(victim));
        };

        var exception = Record.Exception(() => runtime.Update(1f / 60f));

        Assert.Null(exception);
        Assert.Equal(1, mutator.UpdateCount);
        Assert.Equal(1, victim.InitializeCount);
        Assert.Equal(0, victim.UpdateCount);
        Assert.Equal(1, victim.ShutdownCount);
        Assert.DoesNotContain(victim, runtime.GetRegisteredManagers());
        Assert.Contains(mutator, runtime.GetRegisteredManagers());

        mutator.OnUpdate = null;
        runtime.Update(1f / 60f);
        Assert.Equal(2, mutator.UpdateCount);
        Assert.Equal(0, victim.UpdateCount);
        Assert.Equal(1, victim.ShutdownCount);
    }

    [Fact]
    public void SelfUnregisterAndRegisterDuringUpdateAreSafe()
    {
        var runtime = new GameRuntime();
        var added = new ActionGlobalManager();
        var self = new SecondActionGlobalManager();
        self.OnUpdate = () =>
        {
            Assert.True(runtime.Unregister(self));
            runtime.Register(added);
        };
        runtime.Register(self);

        Assert.Null(Record.Exception(() => runtime.Update(1f / 60f)));
        Assert.Equal(1, self.UpdateCount);
        Assert.Equal(1, self.ShutdownCount);
        Assert.Equal(0, added.InitializeCount);
        Assert.Equal(0, added.UpdateCount);
        Assert.Same(added, runtime.GetManager<ActionGlobalManager>());

        runtime.Update(1f / 60f);
        Assert.Equal(1, added.InitializeCount);
        Assert.Equal(1, added.UpdateCount);
        Assert.Equal(1, self.UpdateCount);
    }

    [Fact]
    public void GetManagerFindsByDerivedType()
    {
        var runtime = new GameRuntime();
        var global = new CountingGlobalManager();
        runtime.Register(global);

        Assert.Same(global, runtime.GetManager<CountingGlobalManager>());
        Assert.Null(runtime.GetManager<DerivedCountingGlobalManager>());
    }

    // ------------------------------------------------- BF33 x scene switch

    [Fact]
    public void GlobalRuntimeSurvivesSceneTransition()
    {
        var host = NewHost();
        var global = new CountingGlobalManager();
        host.Runtime.Register(global);
        host.Runtime.GlobalState.Set("player.gold", 250);

        var sceneA = NewScene(host);
        var sceneManager = new CountingSceneGameManager();
        sceneA.Managers.AddManager(sceneManager);
        host.RegisterScene("A", sceneA, 0);
        host.ActivateScene("A");

        host.RunFrames(1, 1f / 60f);
        Assert.Equal(1, global.InitializeCount);
        Assert.Equal(1, global.UpdateCount);

        // Switch scenes: the scene-local manager is shut down with scene A,
        // the global manager and store keep running untouched.
        host.DeactivateScene("A");
        host.RegisterScene("B", NewScene(host), 1);
        host.ActivateScene("B");
        host.RunFrames(2, 1f / 60f);

        Assert.Equal(0, global.ShutdownCount);
        Assert.Equal(3, global.UpdateCount);
        Assert.Equal(1, sceneManager.ShutdownCount);
        Assert.Equal(250, host.Runtime.GlobalState.Get<int>("player.gold"));

        // The session reach-through is wired to the same store instance.
        Assert.Same(host.Runtime.GlobalState, host.Session.GlobalState);

        host.Shutdown();
        Assert.Equal(1, global.ShutdownCount);
    }

    // ------------------------------------------------------------ BF34

    [Fact]
    public void SessionGlobalStateIsNullWithoutHostWiring()
    {
        var session = new SessionGlobals(new EngineContext(), new NullInputSource());
        Assert.Null(session.GlobalState);
    }

    [Fact]
    public void TypedValueRoundTripsThroughGamestateFile()
    {
        var path = NewTempPath();
        var guid = new Guid("12345678-1234-1234-1234-123456789abc");

        var store = new GlobalStateStore();
        store.Set("player.name", "Aria");
        store.Set("player.gold", 250);
        store.Set("world.seed", 424242424242L);
        store.Set("world.gravity", 3.14159f);
        store.Set("quest.mainDone", true);
        store.Set("item.swordRef", guid);

        GlobalStateSerializer.Save(store, path);

        var loaded = GlobalStateSerializer.Load(path);
        Assert.Equal(store.Count, loaded.Count);
        Assert.Equal("Aria", loaded.Get<string>("player.name"));
        Assert.Equal(250, loaded.Get<int>("player.gold"));
        Assert.Equal(424242424242L, loaded.Get<long>("world.seed"));
        Assert.Equal(3.14159f, loaded.Get<float>("world.gravity"));
        Assert.True(loaded.Get<bool>("quest.mainDone"));
        Assert.Equal(guid, loaded.Get<Guid>("item.swordRef"));
    }

    [Fact]
    public void GamestateFileWithoutVersionLoadsAsOldestFormat()
    {
        var path = NewTempPath();
        File.WriteAllText(path,
            """
            Entries:
            - Key: player.gold
              Type: Int
              Value: 250
            - Key: player.name
              Type: String
              Value: Aria
            """);

        var loaded = GlobalStateSerializer.Load(path);

        Assert.Equal(2, loaded.Count);
        Assert.Equal(250, loaded.Get<int>("player.gold"));
        Assert.Equal("Aria", loaded.Get<string>("player.name"));
    }

    [Fact]
    public void GamestateFileFromTheFutureThrows()
    {
        var path = NewTempPath();
        File.WriteAllText(path, "Version: 2\nEntries: []\n");

        Assert.Throws<SerializationVersionException>(() => GlobalStateSerializer.Load(path));
    }

    [Fact]
    public void GamestateFileWithUnknownTypeTagThrows()
    {
        var path = NewTempPath();
        File.WriteAllText(path,
            """
            Entries:
            - Key: bad.key
              Type: Double
              Value: 1.5
            """);

        Assert.Throws<InvalidOperationException>(() => GlobalStateSerializer.Load(path));
    }

    [Fact]
    public void MissingGamestateFileLoadsEmptyStore()
    {
        var loaded = GlobalStateSerializer.Load(
            Path.Combine(Path.GetTempPath(), "T2D_GlobalStateTests", "does-not-exist.gamestate"));

        Assert.Empty(loaded.Values);
    }

    [Fact]
    public void WideningReadsAreAcceptedAndNarrowingRejected()
    {
        var store = new GlobalStateStore();
        store.Set("count", 7);
        store.Set("bigCount", 9_000_000_000L);

        Assert.Equal(7L, store.Get<long>("count"));
        Assert.Equal(7f, store.Get<float>("count"));
        Assert.True(store.TryGet<float>("bigCount", out var bigFloat));
        Assert.Equal((float)9_000_000_000L, bigFloat);

        // Narrowing / mismatched kinds are loud, never silent.
        Assert.Throws<InvalidCastException>(() => store.Get<int>("bigCount"));
        Assert.Throws<InvalidCastException>(() => store.Get<string>("count"));
        Assert.False(store.TryGet<int>("bigCount", out _));
        Assert.False(store.TryGet<bool>("count", out _));
    }

    [Fact]
    public void UnsetKeysThrowOnGetAndStayQuietOnTryGet()
    {
        var store = new GlobalStateStore();

        Assert.Throws<KeyNotFoundException>(() => store.Get<int>("player.gold"));
        Assert.False(store.TryGet<int>("player.gold", out var value));
        Assert.Equal(0, value);

        Assert.Throws<ArgumentException>(() => store.Set("nope", 1.5d));
        Assert.Throws<ArgumentNullException>(() => store.Set("nada", (int?)null));
    }

    [Fact]
    public void ChangeEventsFireOnSetButNotOnUnchangedWrites()
    {
        var store = new GlobalStateStore();
        var fired = new List<string>();
        using var subscription = store.Subscribe("player.gold", key => fired.Add(key));

        store.Set("player.gold", 250);
        Assert.Equal(new[] { "player.gold" }, fired);

        // Same kind and value: no event.
        store.Set("player.gold", 250);
        Assert.Equal(new[] { "player.gold" }, fired);

        // Different value: event fires again.
        store.Set("player.gold", 500);
        Assert.Equal(new[] { "player.gold", "player.gold" }, fired);

        // Unsubscribed: no more events for the key handler.
        subscription.Dispose();
        store.Set("player.gold", 999);
        Assert.Equal(new[] { "player.gold", "player.gold" }, fired);
    }

    [Fact]
    public void GlobalValueChangedEventFiresForEveryMutation()
    {
        var store = new GlobalStateStore();
        var fired = new List<string>();
        store.ValueChanged += fired.Add;

        store.Set("a", 1);
        store.Set("a", 1);
        store.Set("b", "x");
        store.Remove("a");
        Assert.False(store.Remove("a"));
        store.Clear();
        store.Clear();

        // Clear fires for every key still present ("b"), once.
        Assert.Equal(new[] { "a", "b", "a", "b" }, fired);
    }

    [Fact]
    public void RemoveAndClearPropagateToKeySubscribers()
    {
        var store = new GlobalStateStore();
        var fired = new List<string>();
        using var subscription = store.Subscribe("key.a", fired.Add);

        store.Set("key.a", 1);
        store.Remove("key.a");
        store.Clear();

        // The later Clear has nothing to remove, so only two events fire.
        Assert.Equal(new[] { "key.a", "key.a" }, fired);
    }

    [Fact]
    public void HandlerMayUnsubscribeAndSetReentrantly()
    {
        var store = new GlobalStateStore();
        var fired = new List<string>();
        IDisposable? subscription = null;

        subscription = store.Subscribe("re.entry", key =>
        {
            fired.Add(key);
            subscription!.Dispose();
            store.Set("other", "written-from-handler");
        });

        store.Set("re.entry", 1);
        Assert.Equal(new[] { "re.entry" }, fired);
        Assert.Equal("written-from-handler", store.Get<string>("other"));
    }

    // ------------------------------------------------------------ helpers

    private static GameHost NewHost()
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameHost(context, session, new NullFrameRenderer());
    }

    private static GameScene NewScene(GameHost host)
    {
        return new GameScene(host.Context, session: host.Session);
    }

    private static string NewTempPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "T2D_GlobalStateTests");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}.gamestate");
    }

    private class CountingGlobalManager : GlobalManager
    {
        public int InitializeCount { get; private set; }
        public int UpdateCount { get; private set; }
        public int ShutdownCount { get; private set; }

        public override void Initialize() => InitializeCount++;

        public override void Update(float deltaTime) => UpdateCount++;

        public override void Shutdown() => ShutdownCount++;
    }

    private class ActionGlobalManager : GlobalManager
    {
        public Action? OnUpdate { get; set; }
        public int InitializeCount { get; private set; }
        public int UpdateCount { get; private set; }
        public int ShutdownCount { get; private set; }

        public override void Initialize() => InitializeCount++;

        public override void Update(float deltaTime)
        {
            UpdateCount++;
            OnUpdate?.Invoke();
        }

        public override void Shutdown() => ShutdownCount++;
    }

    private sealed class SecondActionGlobalManager : ActionGlobalManager
    {
    }

    private sealed class DerivedCountingGlobalManager : CountingGlobalManager
    {
    }

    private sealed class CountingSceneGameManager : GameManager
    {
        public int InitializeCount { get; private set; }
        public int UpdateCount { get; private set; }
        public int ShutdownCount { get; private set; }

        public override void Initialize() => InitializeCount++;

        public override void Update(float deltaTime) => UpdateCount++;

        public override void Shutdown() => ShutdownCount++;
    }
}
