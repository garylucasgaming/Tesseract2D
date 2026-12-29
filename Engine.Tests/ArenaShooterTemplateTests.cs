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
using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Template verification for ArenaShooter (Templates/ArenaShooter):
/// manifest (startup scene + multiplayer settings), Lobby/Arena scene
/// deserialization including the 8 compass spawn points, the
/// Weapons/Enemies/Waves/Pickups databases (row counts, asset ids and
/// &lt;sheet&gt;:&lt;slice&gt; sprite references resolving to real spritesheet
/// cells), and a headless boot of both scenes. The static test does not touch
/// the gameplay assembly so it stays valid while template scripts evolve.
/// </summary>
public sealed class ArenaShooterTemplateTests
{
    private static readonly string[] SpawnPointNames =
    {
        "SpawnPoint_NW", "SpawnPoint_N", "SpawnPoint_NE",
        "SpawnPoint_W", "SpawnPoint_E",
        "SpawnPoint_SW", "SpawnPoint_S", "SpawnPoint_SE",
    };

    private static readonly string[] DatabaseNames = { "Weapons", "Enemies", "Waves", "Pickups" };

    // ---------------------------------------------------------------- project plumbing

    private static string ProjectRoot()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "ArenaShooter");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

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
        // Register the project's gameplay assembly as its context so file
        // loads resolve same-named component types against the owning project.
        TypeResolver.RegisterContextAssembly(ProjectRoot(), Assembly.LoadFrom(dll));
    }

    private static EngineContext NewContext(string root) => new() { CurrentProjectRoot = root };

    // ---------------------------------------------------------------- manifest + scenes

    [Fact]
    public void ManifestRegistersBothScenesWithStartupLobbyAndMultiplayer()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Equal("ArenaShooter", manifest.ProjectName);
        Assert.Equal("Content/Assets/Scenes/Lobby.scene", manifest.StartupScene);
        Assert.Contains("Content/Assets/Scenes/Lobby.scene", manifest.RegisteredScenes);
        Assert.Contains("Content/Assets/Scenes/Arena.scene", manifest.RegisteredScenes);

        var multiplayer = manifest.Multiplayer;
        Assert.Equal(20, multiplayer.TickRate);
        Assert.Equal(4, multiplayer.MaxPlayers);
        Assert.Equal("Arena", multiplayer.JoinScene);
    }

    [Fact]
    public void LobbyAndArenaScenesDeserializeAndArenaHasEightSpawnPoints()
    {
        var root = ProjectRoot();
        var context = NewContext(root);

        var lobby = SceneSerializer.LoadScene(
            Path.Combine(root, "Content", "Assets", "Scenes", "Lobby.scene"),
            strict: false, context: context);
        Assert.Equal("Lobby", lobby.SceneName);

        var arena = SceneSerializer.LoadScene(
            Path.Combine(root, "Content", "Assets", "Scenes", "Arena.scene"),
            strict: false, context: context);
        Assert.Equal("Arena", arena.SceneName);

        var seenPositions = new HashSet<Vector2>();
        foreach (var name in SpawnPointNames)
        {
            var entity = FindEntity(arena, name);
            Assert.True(entity != null, $"Arena scene is missing entity '{name}'.");
            var transform = entity!.GetComponent<TransformComponent>();
            Assert.True(transform != null, $"Spawn point '{name}' has no TransformComponent.");
            Assert.True(seenPositions.Add(transform!.WorldPosition),
                $"Spawn point '{name}' shares its position {transform.WorldPosition} with another spawn point.");
        }
    }

    // ---------------------------------------------------------------- databases (typed)

    [Fact]
    public void DatabasesLoadTypedRowsWithExpectedCountsAndResolvableSpriteRefs()
    {
        RegisterGameplayAssembly();
        TypeResolver.ClearCache();

        var root = ProjectRoot();
        var context = NewContext(root);
        var seenAssetIds = new HashSet<Guid>();
        var resolvedSheets = new Dictionary<string, Spritesheet>();

        AssertDatabaseTyped("Weapons", "ArenaWeaponDataComponent", 3, "ProjectileSprite",
            context, seenAssetIds, resolvedSheets);
        AssertDatabaseTyped("Enemies", "ArenaEnemyDataComponent", 4, "EnemySprite",
            context, seenAssetIds, resolvedSheets);
        AssertDatabaseTyped("Waves", "ArenaWaveDataComponent", 8, spriteField: null,
            context, seenAssetIds, resolvedSheets);
        AssertDatabaseTyped("Pickups", "ArenaPickupDataComponent", 9, "PickupSprite",
            context, seenAssetIds, resolvedSheets);
    }

    private static void AssertDatabaseTyped(
        string name,
        string expectedDataType,
        int expectedRows,
        string? spriteField,
        EngineContext context,
        HashSet<Guid> seenAssetIds,
        Dictionary<string, Spritesheet> resolvedSheets)
    {
        var path = Path.Combine(ProjectRoot(), "Content", "Assets", "Databases", name + ".database");
        var database = DatabaseSerializer.LoadDatabase(path, strict: true);
        Assert.True(database != null, $"Database '{name}' failed to load from {path}.");
        Assert.Equal(name, database!.Name);
        Assert.Equal(expectedDataType, database.DatabaseType);
        Assert.False(database.IsPlaceholder, $"Database '{name}' loaded as a placeholder (row type unresolved).");
        Assert.Equal(expectedRows, database.ComponentDatabase.Count);
        Assert.All(database.ComponentDatabase.Values, row => Assert.Equal(expectedDataType, row.GetType().Name));

        foreach (var row in database.ComponentDatabase.Values)
        {
            Assert.False(string.IsNullOrWhiteSpace(row.DisplayName), $"{name} row {row.AssetID} has an empty DisplayName.");
            Assert.NotEqual(Guid.Empty, row.AssetID);
            Assert.True(seenAssetIds.Add(row.AssetID), $"Duplicate AssetID {row.AssetID} across ArenaShooter databases.");

            if (spriteField == null)
                continue;
            var spriteRef = Prop<string>(row, spriteField);
            Assert.True(!string.IsNullOrWhiteSpace(spriteRef),
                $"{name} row '{row.DisplayName}' has an empty {spriteField}.");
            AssertSpriteRefResolves(spriteRef!, resolvedSheets, $"{name}.{row.DisplayName}.{spriteField}");
        }
    }

    /// <summary>
    /// Resolves a <c>&lt;sheetName&gt;:&lt;sliceIndex&gt;</c> sprite reference:
    /// the sheet asset must exist under Content/Assets/Spritesheets/, the
    /// referenced texture must exist and cut into a cell grid that contains
    /// the slice index, and the index must map to a named slice.
    /// </summary>
    private static void AssertSpriteRefResolves(
        string spriteRef,
        Dictionary<string, Spritesheet> resolvedSheets,
        string source)
    {
        var match = Regex.Match(spriteRef, @"^(\w+):(\d+)$");
        Assert.True(match.Success, $"{source}: sprite ref '{spriteRef}' is not in <sheetName>:<sliceIndex> form.");
        var sheetName = match.Groups[1].Value;
        var sliceIndex = int.Parse(match.Groups[2].Value);

        if (!resolvedSheets.TryGetValue(sheetName, out var sheet))
        {
            var sheetPath = Path.Combine(ProjectRoot(), "Content", "Assets", "Spritesheets", sheetName + ".sprsheet");
            Assert.True(File.Exists(sheetPath), $"{source}: spritesheet asset '{sheetPath}' is missing.");
            sheet = SpritesheetSerializer.Load(sheetPath);
            var texturePath = Path.Combine(ProjectRoot(), "Content", "Assets", "Textures", sheet.TexturePath + ".png");
            Assert.True(File.Exists(texturePath), $"{source}: sheet '{sheetName}' texture '{texturePath}' is missing.");
            var (width, height) = ReadPngDimensions(texturePath);
            sheet.ConfigureGrid(width, height);
            resolvedSheets[sheetName] = sheet;
        }

        var cellCount = sheet.Columns * sheet.Rows;
        Assert.True(sliceIndex >= 0 && sliceIndex < cellCount,
            $"{source}: slice {sliceIndex} of sheet '{sheetName}' is out of range ({cellCount} cells).");
        Assert.True(sheet.Slices.Any(slice => slice.Index == sliceIndex && !string.IsNullOrWhiteSpace(slice.Name)),
            $"{source}: sheet '{sheetName}' has no named slice at index {sliceIndex}.");
    }

    private static (int Width, int Height) ReadPngDimensions(string texturePath)
    {
        using var stream = File.OpenRead(texturePath);
        var header = new byte[24];
        if (stream.Read(header, 0, header.Length) < header.Length || header[12] != 'I')
            throw new InvalidOperationException($"'{texturePath}' is not a PNG with an IHDR header.");
        int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
        int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
        return (width, height);
    }

    // ---------------------------------------------------------------- headless boot

    [Fact]
    public void LobbyAndArenaScenesBootHeadlesslyWithSpawnPointsIntact()
    {
        using var harness = new ArenaHarness();
        Assert.Equal("Lobby", harness.Scene.SceneName);

        harness.LoadArena();
        Assert.Equal("Arena", harness.Scene.SceneName);
        foreach (var name in SpawnPointNames)
            Assert.True(FindEntity(harness.Scene, name) != null, $"Spawn point '{name}' missing after boot.");
    }

    private sealed class ArenaHarness : IDisposable
    {
        public GameHost Host { get; }
        public EngineContext Context { get; }
        public InputScript Input { get; }
        public GameScene Scene => Host.Scene!;
        private string Root { get; }

        public ArenaHarness()
        {
            RegisterGameplayAssembly();
            TypeResolver.ClearCache();

            Root = ProjectRoot();
            Context = new EngineContext { CurrentProjectRoot = Root, PlayState = true };
            Context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(Root));
            Input = new InputScript();
            var session = new SessionGlobals(Context, new ScriptedInputSource(() => Input.Snapshot()));
            Host = new GameHost(Context, session, new NullFrameRenderer());

            var databases = new DatabaseManager();
            databases.LoadAllDatabasesFromFolder(Context.DatabasePath);
            Host.LoadScene(Path.Combine(Root, "Content", "Assets", "Scenes", "Lobby.scene"), databases);
            BindHeadlessSheetResolvers();
            Host.Render();
            Host.RunFrames(2, 1f / 60f);
        }

        public void LoadArena()
        {
            var databases = new DatabaseManager();
            databases.LoadAllDatabasesFromFolder(Context.DatabasePath);
            Host.LoadScene(Path.Combine(Root, "Content", "Assets", "Scenes", "Arena.scene"), databases);
            BindHeadlessSheetResolvers();
            Host.Render();
            // Stay inside the WaveDirector's FirstWaveDelay (2.5s = 150 frames):
            // a few frames only, no spawns, no gameplay state to race against.
            Host.RunFrames(5, 1f / 60f);
        }

        public void Frames(int count, float dt = 1f / 60f) => Host.RunFrames(count, dt);

        private void BindHeadlessSheetResolvers()
        {
            var animSystem = Host.Scene?.Systems.GetSystem<AnimationSystem>();
            if (animSystem != null)
                animSystem.SheetResolver = path => ResolveHeadlessSheet(Context, path);
            var treeSystem = Host.Scene?.Systems.GetSystem<AnimTreeSystem>();
            if (treeSystem != null)
                treeSystem.SheetResolver = path => ResolveHeadlessSheet(Context, path);
        }

        public void Dispose() => Host.Shutdown();
    }

    private static Spritesheet? ResolveHeadlessSheet(EngineContext context, string path)
    {
        var sheet = Spritesheet.TryLoad(null!, path, context);
        if (sheet == null) return null;
        var textureFile = Path.Combine(context.TexturesPath, sheet.TexturePath + ".png");
        if (!File.Exists(textureFile)) return sheet;
        var (width, height) = ReadPngDimensions(textureFile);
        sheet.ConfigureGrid(width, height);
        return sheet;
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

        public InputSnapshot Snapshot() => new(
            MousePosition,
            leftButtonDown: LeftButtonDown,
            new KeyboardState(Keys.ToArray()),
            gamePadState: new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, 0),
            hasFocus: true);
    }

    // ---------------------------------------------------------------- helpers

    private static IEnumerable<GameObject> AllEntities(GameScene scene)
    {
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            yield return entity;
            foreach (var child in entity.GetAllChildren())
            {
                if (child != null)
                    yield return child;
            }
        }
    }

    private static GameObject? FindEntity(GameScene scene, string name)
    {
        var direct = scene.Entities.FindByName(name);
        if (direct != null) return direct;
        return AllEntities(scene).FirstOrDefault(e => e.Name == name);
    }

    private static object? PropObj(object target, string name)
    {
        var type = target.GetType();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var prop = type.GetProperty(name, flags);
        if (prop != null) return prop.GetValue(target);
        var field = type.GetField(name, flags)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        return field.GetValue(target);
    }

    private static T Prop<T>(object target, string name) => (T)PropObj(target, name)!;
}
