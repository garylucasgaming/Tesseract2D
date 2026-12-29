using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Regression coverage for ArenaShooter pickups: every Pickups.database row
/// must collect when the player touches the visible sprite (reach = body
/// radius + half pickup size + margin), every apply path must consume the
/// pickup and log its effect, re-granting the held weapon must still do
/// something useful (ammo top-up), fixed station pickups must collect, and a
/// real kill-drop spawned through PickupSpawner.MaybeSpawnDrop must collect.
/// </summary>
public sealed class ArenaShooterPickupTests
{
    private static string ProjectRoot()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Templates", "ArenaShooter"));

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "ArenaShooter.Gameplay", "bin",
            "Debug", "net8.0", "ArenaShooter.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (TemplateBuildGate.BuildLock)
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var newest = DateTime.MinValue;
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            if (Directory.Exists(scriptsDir))
                newest = Directory.GetFiles(scriptsDir, "*.cs", SearchOption.AllDirectories)
                    .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            var sourceDir = Path.Combine(root, "Source", "ArenaShooter.Gameplay");
            foreach (var file in Directory.GetFiles(sourceDir, "*.cs"))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    continue;
                var writeTime = File.GetLastWriteTimeUtc(file);
                if (writeTime > newest)
                    newest = writeTime;
            }
            var csproj = Path.Combine(sourceDir, "ArenaShooter.Gameplay.csproj");
            var projectFile = new FileInfo(csproj);
            if (projectFile.Exists && projectFile.LastWriteTimeUtc > newest)
                newest = projectFile.LastWriteTimeUtc;
            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newest)
                return;

            var info = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -v q --nologo --no-restore")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var tail = string.Join("\n", output.Split('\n')
                    .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException(
                    $"Building the template's ArenaShooter.Gameplay assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
            }
        }
    }

    private static void RegisterGameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        TypeResolver.RegisterContextAssembly(ProjectRoot(), Assembly.LoadFrom(dll));
        TypeResolver.ClearCache();
    }

    private sealed class PickupHarness : IDisposable
    {
        private static readonly string[] StationRows =
            { "Health", "Ammo_Shotgun", "Ammo_SMG", "Ammo_Pistol" };

        public GameHost Host { get; }
        public GameScene Scene => Host.Scene!;
        public List<string> Logs { get; } = new();
        public GameObject Player => FindEntity(Scene, "Player")
            ?? throw new InvalidOperationException("Player entity missing after Arena boot.");
        public TransformComponent PlayerTransform => Player.GetComponent<TransformComponent>()!;
        public object Spawner { get; }
        public object Weapon { get; }
        public object Health =>
            Player.Components.Values.First(c => c.GetType().Name == "HealthComponent");
        public int HealthCurrentHp => Prop<int>(Health, "CurrentHp");
        public int HealthTakeDamage(int amount) => (int)Invoke(Health, "TakeDamage", amount)!;

        private Action<LogSeverity, string>? _logHandler;

        public PickupHarness()
        {
            RegisterGameplayAssembly();
            var root = ProjectRoot();
            var context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
            context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
            var input = new InputScript();
            var session = new SessionGlobals(context, new ScriptedInputSource(() => input.Snapshot()));
            Host = new GameHost(context, session, new NullFrameRenderer());

            var databases = new DatabaseManager();
            databases.LoadAllDatabasesFromFolder(context.DatabasePath);
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "Lobby.scene"), databases);
            BindHeadlessSheetResolvers(context);
            Host.Render();
            Host.RunFrames(2, 1f / 60f);

            var arenaDatabases = new DatabaseManager();
            arenaDatabases.LoadAllDatabasesFromFolder(context.DatabasePath);
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "Arena.scene"), arenaDatabases);
            BindHeadlessSheetResolvers(context);
            Host.Render();
            Host.RunFrames(5, 1f / 60f);

            var director = FindEntity(Scene, "GameDirector")
                ?? throw new InvalidOperationException("GameDirector entity missing.");
            var coordinator = director.Components.Values
                .OfType<ScriptComponent>()
                .FirstOrDefault(s => s.GetType().Name == "ArenaGameCoordinator")
                ?? throw new InvalidOperationException("ArenaGameCoordinator script missing.");
            Spawner = Prop<object>(coordinator, "PickupSpawner");
            Weapon = Player.Components.Values.First(c => c.GetType().Name == "WeaponSystem");
        }

        public void StartLogCapture()
        {
            _logHandler = (_, message) => Logs.Add(message);
            Log.OnLogMessage += _logHandler;
        }

        public void Frames(int count, float dt = 1f / 60f) => Host.RunFrames(count, dt);

        public void SetPlayerPosition(Vector2 position) => PlayerTransform.WorldPosition = position;
        public Vector2 PlayerPosition => PlayerTransform.WorldPosition;

        public object SpawnPickup(string rowName, Vector2 position)
        {
            var pickup = Invoke(Spawner, "SpawnPickup", rowName, position);
            Assert.NotNull(pickup);
            return pickup!;
        }

        public GameObject PickupEntity(object pickup)
            => (GameObject)Prop<object>(pickup, "gameObject");

        public bool PickupConsumed(object pickup) => Prop<bool>(pickup, "Consumed");
        public string PickupMessage(object pickup) => Prop<string>(pickup, "LastMessage");

        public string CurrentWeaponName => Prop<string>(Weapon, "CurrentWeaponName");
        public string ActiveModifier => Prop<string>(Weapon, "ActiveModifier");

        public int Ammo(string ammoType)
        {
            var pools = (IReadOnlyDictionary<string, int>)Prop<object>(Weapon, "AmmoPools");
            return pools.TryGetValue(ammoType, out var count) ? count : 0;
        }

        public object EquipWeapon(string rowName)
            => Invoke(Weapon, "EquipWeapon", rowName)!;

        public void ApplyUpgrade(string modifier) => Invoke(Weapon, "ApplyUpgrade", modifier);

        public void SetRandomSeed(int seed)
        {
            var field = Spawner.GetType().GetField("_random", BindingFlags.NonPublic | BindingFlags.Instance)!;
            field.SetValue(Spawner, new Random(seed));
        }

        public void MaybeSpawnDrop(Vector2 position) => Invoke(Spawner, "MaybeSpawnDrop", position);

        public IEnumerable<GameObject> PickupEntities()
        {
            foreach (var entity in Scene.Entities.GetSerializableEntities())
            {
                if (entity != null && !entity._isDestroyed &&
                    entity.Name.StartsWith("Pickup_", StringComparison.Ordinal))
                    yield return entity;
            }
        }

        private void BindHeadlessSheetResolvers(EngineContext context)
        {
            var animSystem = Scene.Systems.GetSystem<AnimationSystem>();
            if (animSystem != null)
                animSystem.SheetResolver = path => ResolveHeadlessSheet(context, path);
            var treeSystem = Scene.Systems.GetSystem<AnimTreeSystem>();
            if (treeSystem != null)
                treeSystem.SheetResolver = path => ResolveHeadlessSheet(context, path);
        }

        private static Spritesheet? ResolveHeadlessSheet(EngineContext context, string path)
        {
            var sheet = Spritesheet.TryLoad(null!, path, context);
            if (sheet == null) return null;
            var textureFile = Path.Combine(context.TexturesPath, sheet.TexturePath + ".png");
            if (!File.Exists(textureFile)) return sheet;
            using var stream = File.OpenRead(textureFile);
            var header = new byte[24];
            if (stream.Read(header, 0, header.Length) < header.Length || header[12] != 'I')
                return sheet;
            int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            sheet.ConfigureGrid(width, height);
            return sheet;
        }

        public void Dispose()
        {
            if (_logHandler != null)
                Log.OnLogMessage -= _logHandler;
            Host.Shutdown();
        }

        public static IReadOnlyList<string> StationRowNames => StationRows;
    }

    [Fact]
    public void EveryPickupRowCollectsAtVisualOverlapAndLogsItsAppliedEffect()
    {
        using var h = new PickupHarness();
        h.StartLogCapture();
        h.SetPlayerPosition(Vector2.Zero);

        // 40px offset: beyond the old 31.6px reach and beyond body+half-size
        // (36px), i.e. the sprite is visibly overlapping the player's body.
        var offset = new Vector2(40f, 0f);

        // Health at full HP must still collect (consume), not sit forever.
        Assert.Equal(100, h.HealthCurrentHp);
        var fullHp = h.SpawnPickup("Health", h.PlayerPosition + offset);
        h.Frames(2);
        Assert.True(h.PickupEntity(fullHp)._isDestroyed, "Health pickup at full HP did not collect.");
        Assert.True(h.PickupConsumed(fullHp));
        Assert.Equal("Health already full", h.PickupMessage(fullHp));
        Assert.Contains(h.Logs, l => l.Contains("picked up Health (HP already full)"));

        // Health at partial HP heals and logs the amount.
        Assert.Equal(40, h.HealthTakeDamage(40));
        var heal = h.SpawnPickup("Health", h.PlayerPosition + offset);
        h.Frames(2);
        Assert.True(h.PickupEntity(heal)._isDestroyed, "Health pickup at partial HP did not collect.");
        Assert.Equal("Healed 25", h.PickupMessage(heal));
        Assert.Equal(85, h.HealthCurrentHp);
        Assert.Contains(h.Logs, l => l.Contains("picked up Health (+25 HP)"));

        // Ammo rows all collect and add their rounds to the right pool.
        foreach (var (row, ammoType, amount) in new[]
                 {
                     ("Ammo_Pistol", "Pistol", 24),
                     ("Ammo_Shotgun", "Shotgun", 12),
                     ("Ammo_SMG", "SMG", 60),
                 })
        {
            var before = h.Ammo(ammoType);
            var pickup = h.SpawnPickup(row, h.PlayerPosition + offset);
            h.Frames(2);
            Assert.True(h.PickupEntity(pickup)._isDestroyed, $"{row} did not collect.");
            Assert.Equal(before + amount, h.Ammo(ammoType));
            Assert.Contains(h.Logs, l => l.Contains($"picked up {row} (+{amount} {ammoType} ammo)"));
        }

        // Weapon grants switch the held weapon the first time.
        var shotgunGrant = h.SpawnPickup("Weapon_Shotgun", h.PlayerPosition + offset);
        h.Frames(2);
        Assert.True(h.PickupEntity(shotgunGrant)._isDestroyed, "Weapon_Shotgun did not collect.");
        Assert.Equal("Shotgun", h.CurrentWeaponName);
        Assert.Equal("Equipped Shotgun", h.PickupMessage(shotgunGrant));
        Assert.Contains(h.Logs, l => l.Contains("picked up Weapon_Shotgun (granted Shotgun)"));

        // Active upgrade survives a held-weapon re-grant; re-grant adds ammo on top.
        h.ApplyUpgrade("Pierce");
        var shotgunAmmoBefore = h.Ammo("Shotgun");
        var shotgunRegrant = h.SpawnPickup("Weapon_Shotgun", h.PlayerPosition + offset);
        h.Frames(2);
        Assert.True(h.PickupEntity(shotgunRegrant)._isDestroyed, "Held Weapon_Shotgun re-grant did not collect.");
        Assert.Equal("Shotgun", h.CurrentWeaponName);
        Assert.Equal("Pierce", h.ActiveModifier);
        Assert.Equal(shotgunAmmoBefore + 6, h.Ammo("Shotgun"));
        Assert.Contains(h.Logs, l => l.Contains("picked up Weapon_Shotgun (Shotgun already held, +6 Shotgun ammo)"));

        var smgGrant = h.SpawnPickup("Weapon_SMG", h.PlayerPosition + offset);
        h.Frames(2);
        Assert.True(h.PickupEntity(smgGrant)._isDestroyed, "Weapon_SMG did not collect.");
        Assert.Equal("SMG", h.CurrentWeaponName);
        Assert.Contains(h.Logs, l => l.Contains("picked up Weapon_SMG (granted SMG)"));

        // Upgrade rows apply their modifier, consume, and log.
        foreach (var (row, modifier) in new[]
                 {
                     ("Upgrade_Pierce", "Pierce"),
                     ("Upgrade_Explosive", "Explosive"),
                     ("Upgrade_Enlarged", "Enlarged"),
                 })
        {
            var pickup = h.SpawnPickup(row, h.PlayerPosition + offset);
            h.Frames(2);
            Assert.True(h.PickupEntity(pickup)._isDestroyed, $"{row} did not collect.");
            Assert.Equal(modifier, h.ActiveModifier);
            Assert.Equal($"Weapon upgrade: {modifier}", h.PickupMessage(pickup));
            Assert.Contains(h.Logs, l => l.Contains($"picked up {row} (modifier {modifier})"));
        }
    }

    [Fact]
    public void ReachIsBoundedToPlayerRadiusPlusHalfPickupPlusMargin()
    {
        using var h = new PickupHarness();
        h.SetPlayerPosition(Vector2.Zero);

        // 44px pickup => 14 + 22 + 6 = 42px reach. 43px must not collect, 41px must.
        var tooFar = h.SpawnPickup("Ammo_Pistol", new Vector2(43f, 0f));
        h.Frames(2);
        Assert.False(h.PickupEntity(tooFar)._isDestroyed, "Pickup collected beyond the designed reach.");
        Assert.False(h.PickupConsumed(tooFar));

        h.SetPlayerPosition(new Vector2(2f, 0f));
        h.Frames(2);
        Assert.True(h.PickupEntity(tooFar)._isDestroyed, "Pickup did not collect inside the designed reach.");
        Assert.True(h.PickupConsumed(tooFar));
    }

    [Fact]
    public void EveryFixedStationPickupCollectsWhenThePlayerWalksOverIt()
    {
        using var h = new PickupHarness();
        h.StartLogCapture();

        // Hurt first so the Health station exercises a real heal, then walk the
        // player onto each station's visible sprite edge (+40px offset).
        Assert.Equal(40, h.HealthTakeDamage(40));
        foreach (var row in PickupHarness.StationRowNames)
        {
            var entity = h.PickupEntities()
                .FirstOrDefault(e => string.Equals(e.Name, "Pickup_" + row, StringComparison.Ordinal));
            Assert.True(entity != null, $"Station pickup 'Pickup_{row}' was not spawned.");
            var stationPos = entity!.GetComponent<TransformComponent>()!.WorldPosition;
            h.SetPlayerPosition(stationPos + new Vector2(40f, 0f));
            h.Frames(2);
            Assert.True(entity._isDestroyed, $"Station pickup '{row}' did not collect.");
            Assert.Contains(h.Logs, l => l.Contains($"picked up {row}"));
        }
        Assert.Equal(85, h.HealthCurrentHp);
    }

    [Fact]
    public void KillDropWeaponAndUpgradePickupsCollectThroughMaybeSpawnDrop()
    {
        using var h = new PickupHarness();
        h.StartLogCapture();
        h.SetPlayerPosition(Vector2.Zero);

        // Weapon drop branch: roll in [0.22, 0.26).
        var weaponSeed = FindSeed(roll => roll >= 0.22 && roll < 0.26);
        var before = h.PickupEntities().ToHashSet();
        h.SetRandomSeed(weaponSeed);
        var dropPos = new Vector2(120f, 60f);
        h.MaybeSpawnDrop(dropPos);
        var drop = h.PickupEntities().FirstOrDefault(e => !before.Contains(e));
        Assert.True(drop != null, "Kill drop did not spawn a weapon pickup.");
        Assert.StartsWith("Pickup_Weapon_", drop!.Name);
        h.SetPlayerPosition(dropPos + new Vector2(40f, 0f));
        h.Frames(2);
        Assert.True(drop._isDestroyed, "Kill-drop weapon pickup did not collect.");
        Assert.Contains(h.Logs, l => l.Contains("picked up Weapon_"));

        // Upgrade drop branch: roll in [0.26, 0.29).
        var upgradeSeed = FindSeed(roll => roll >= 0.26 && roll < 0.29);
        before = h.PickupEntities().ToHashSet();
        h.SetRandomSeed(upgradeSeed);
        var upgradePos = new Vector2(-120f, 60f);
        h.MaybeSpawnDrop(upgradePos);
        var upgradeDrop = h.PickupEntities().FirstOrDefault(e => !before.Contains(e));
        Assert.True(upgradeDrop != null, "Kill drop did not spawn an upgrade pickup.");
        Assert.StartsWith("Pickup_Upgrade_", upgradeDrop!.Name);
        h.SetPlayerPosition(upgradePos + new Vector2(40f, 0f));
        h.Frames(2);
        Assert.True(upgradeDrop._isDestroyed, "Kill-drop upgrade pickup did not collect.");
        Assert.Contains(h.Logs, l => l.Contains("picked up Upgrade_"));
        Assert.Contains(h.ActiveModifier, new[] { "Pierce", "Explosive", "Enlarged" });
    }

    private static int FindSeed(Func<double, bool> predicate)
    {
        for (var seed = 0; seed < 10000; seed++)
        {
            if (predicate(new Random(seed).NextDouble()))
                return seed;
        }
        throw new InvalidOperationException("No Random seed matched the requested drop roll.");
    }

    // ---------------------------------------------------------------- helpers

    private static object PropObj(object target, string name)
    {
        var type = target.GetType();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var prop = type.GetProperty(name, flags);
        if (prop != null) return prop.GetValue(target)!;
        var field = type.GetField(name, flags)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        return field.GetValue(target)!;
    }

    private static T Prop<T>(object target, string name) => (T)PropObj(target, name);

    private static object? Invoke(object target, string method, params object?[] args)
    {
        var info = target.GetType().GetMethod(method,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{method} missing");
        return info.Invoke(target, args);
    }

    private static IEnumerable<GameObject> AllEntities(GameScene scene)
    {
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            yield return entity;
            foreach (var child in entity.GetAllChildren())
                if (child != null) yield return child;
        }
    }

    private static GameObject? FindEntity(GameScene scene, string name)
    {
        var direct = scene.Entities.FindByName(name);
        if (direct != null) return direct;
        return AllEntities(scene).FirstOrDefault(e => e.Name == name);
    }

    private sealed class ScriptedInputSource : IInputSource
    {
        private readonly Func<InputSnapshot> _capture;
        public ScriptedInputSource(Func<InputSnapshot> capture) => _capture = capture;
        public InputSnapshot Capture() => _capture();
    }

    private sealed class InputScript
    {
        public Vector2 MousePosition { get; set; }
        public bool LeftButtonDown { get; set; }
        public HashSet<Keys> Keys { get; } = new();
        public InputSnapshot Snapshot() => new(MousePosition, leftButtonDown: LeftButtonDown,
            new KeyboardState(Keys.ToArray()),
            gamePadState: new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, 0),
            hasFocus: true);
    }
}
