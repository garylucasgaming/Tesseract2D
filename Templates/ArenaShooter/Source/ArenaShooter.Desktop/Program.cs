using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Desktop.Host;

// Project-owned DesktopGL host for the ArenaShooter template. Gameplay code is
// compile-time linked and copied next to this executable; the gameplay assembly
// is force-loaded before scene deserialization so the project's components,
// managers, and systems resolve.
//
// WHY A TEMPLATE-OWNED HOST: the multiplayer lobby needs a GameHost
// (NetworkSession.Host/Connect take one, see
// Engine.Networking/Session/NetworkSession.cs), and DesktopGame (the generic
// host in Engine.Desktop.Host) keeps its bootstrap private. This composition
// root mirrors DesktopGame's documented initialize sequence (GameBootstrap →
// window sizing → TrackedContentManager → MonoGameFrameRenderer → StartHost).
// Gameplay scripts reach the host through the engine's session seam
// (GameScene.Session.Host, wired by GameHost itself); Program.cs only assigns
// the --autotest-* flags. The generic DesktopGame host remains available (the
// Gameplay project still references Engine.Desktop.Host transitively).
var autotest = ArenaAutotestOptions.Parse(args);

var options = DesktopLaunchOptions.Parse(args, AppContext.BaseDirectory);
options.GameplayAssemblyName = "ArenaShooter.Gameplay";
ArenaNetRuntime.AutotestHost = autotest.Host;
ArenaNetRuntime.AutotestJoinAddress = autotest.JoinAddress;
ArenaNetRuntime.AutotestExitSeconds = autotest.ExitSeconds;
ArenaNetRuntime.AutotestPlayerName = autotest.PlayerName;
ArenaNetRuntime.AutotestPunchKey = autotest.PunchKey;

using var game = new ArenaDesktopGame(options);
game.Run();

/// <summary>Parsed --autotest-* flags for the two-instance loopback smoke test.</summary>
internal sealed record ArenaAutotestOptions(bool Host, string? JoinAddress, int ExitSeconds, string? PlayerName, string? PunchKey = null)
{
    public static ArenaAutotestOptions Parse(string[] args)
    {
        var host = false;
        string? join = null;
        var exit = 0;
        string? playerName = null;
        string? punchKey = null;
        for(var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if(string.Equals(arg, "--autotest-host", StringComparison.OrdinalIgnoreCase))
                host = true;
            else if(arg.StartsWith("--autotest-join", StringComparison.OrdinalIgnoreCase))
            {
                join = "127.0.0.1";
                // --autotest-join=<address> (or "--autotest-join <address>")
                if(arg.StartsWith("--autotest-join=", StringComparison.OrdinalIgnoreCase))
                    join = arg["--autotest-join=".Length..].Trim();
                else if(i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    join = args[++i].Trim();
                if(string.IsNullOrWhiteSpace(join))
                    join = "127.0.0.1";
            }
            else if(arg.StartsWith("--autotest-exit-seconds=", StringComparison.OrdinalIgnoreCase))
                _ = int.TryParse(arg["--autotest-exit-seconds=".Length..], out exit);
            else if(arg.StartsWith("--autotest-name=", StringComparison.OrdinalIgnoreCase))
                playerName = arg["--autotest-name=".Length..].Trim();
            else if(arg.StartsWith("--autotest-punch-key=", StringComparison.OrdinalIgnoreCase))
                punchKey = arg["--autotest-punch-key=".Length..].Trim();
        }
        return new ArenaAutotestOptions(host, join, exit, playerName, punchKey);
    }
}

/// <summary>
/// The template's DesktopGL Game. Mirrors Engine.Desktop.Host's DesktopGame
/// initialize sequence (with the same PreparingDeviceSettings contract: the
/// lighting composite unbind needs PreserveContents because hosts clear at
/// frame start), owns the per-project log file, and links the GameHost into
/// the gameplay assembly so the lobby can host/join.
/// </summary>
internal sealed class ArenaDesktopGame : Microsoft.Xna.Framework.Game
{
    private readonly DesktopLaunchOptions _options;
    private readonly Microsoft.Xna.Framework.GraphicsDeviceManager _graphics;
    private GameBootstrap _bootstrap = null!;
    private GameHost _host = null!;
    private ArenaLogFile _logFile = null!;

    public ArenaDesktopGame(DesktopLaunchOptions options)
    {
        _options = options;
        _graphics = new Microsoft.Xna.Framework.GraphicsDeviceManager(this);
        _graphics.PreparingDeviceSettings += (_, args) =>
            args.GraphicsDeviceInformation.PresentationParameters.RenderTargetUsage =
                Microsoft.Xna.Framework.Graphics.RenderTargetUsage.PreserveContents;
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        Window.AllowUserResizing = true;
    }

    protected override void Initialize()
    {
        base.Initialize();

        _logFile = ArenaLogFile.TryCreate(_options.ProjectRoot);
        Log.Info($"[ArenaDesktop] Desktop log: {_logFile.FilePath ?? "(file logging unavailable)"}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error($"[ArenaDesktop] Unhandled exception: {e.ExceptionObject}");

        _bootstrap = GameBootstrap.Initialize(new GameBootstrapOptions
        {
            ProjectRoot = _options.ProjectRoot,
            ScenePath = _options.ScenePath,
            GameplayAssemblyName = _options.GameplayAssemblyName,
            Input = new MonoGameInputSource { IsActiveProvider = () => IsActive },
            Content = Content,
            LogPrefix = "[ArenaDesktop]"
        });

        // Bridge OS text input into the engine input manager so focused
        // UITextFieldComponents receive characters as typed (including fast
        // keystrokes, shifted/punctuated keys and non-US layouts); the engine
        // falls back to keyboard polling only when no OS text event arrived.
        Window.TextInput += (_, args) =>
        {
            var character = args.Character;
            if(character >= ' ' && character != '\u007f')
                _bootstrap.Session.InputManager.QueueTextInput(character.ToString());
        };

        var manifest = _bootstrap.Manifest;
        if(manifest?.Rendering is { } rendering && rendering.TargetWidth > 0 && rendering.TargetHeight > 0)
        {
            _graphics.PreferredBackBufferWidth = rendering.TargetWidth;
            _graphics.PreferredBackBufferHeight = rendering.TargetHeight;
            _graphics.ApplyChanges();
        }

        Window.Title = string.IsNullOrWhiteSpace(_bootstrap.ProjectName)
            ? "Tesseract2D"
            : $"{_bootstrap.ProjectName} - Tesseract2D";

        Log.Info($"[ArenaDesktop] Project root: {_options.ProjectRoot ?? "(none)"}");

        var trackedContent = new TrackedContentManager(Content.ServiceProvider, Content.RootDirectory);
        var renderer = new MonoGameFrameRenderer(GraphicsDevice, trackedContent);
        _host = _bootstrap.StartHost(renderer, trackedContent);
        Log.Info("[ArenaDesktop] GameHost started (lobby hosting/joining available via SessionGlobals.Host)");

        Exiting += (_, _) =>
        {
            AppDomain.CurrentDomain.UnhandledException -= (_, e) =>
                Log.Error($"[ArenaDesktop] Unhandled exception: {e.ExceptionObject}");
            _host.Shutdown();
            _logFile.Dispose();
        };
    }

    protected override void Update(Microsoft.Xna.Framework.GameTime gameTime)
    {
        // Smoke-test harness: clean self-exit so the loopback test leaves no
        // stray processes and each instance's log file flushes on Exiting.
        if(ArenaNetRuntime.AutotestExitSeconds > 0 &&
           gameTime.TotalGameTime.TotalSeconds >= ArenaNetRuntime.AutotestExitSeconds)
        {
            Log.Info($"[ArenaDesktop] Autotest exit at {ArenaNetRuntime.AutotestExitSeconds}s");
            Exit();
        }

        _bootstrap.RunFrame((float)gameTime.ElapsedGameTime.TotalSeconds);
        base.Update(gameTime);
    }

    protected override void Draw(Microsoft.Xna.Framework.GameTime gameTime)
    {
        _host.Render();
        base.Draw(gameTime);
    }
}

/// <summary>
/// Per-project log file sink (mirrors Engine.Desktop.Host's internal
/// DesktopLogFile, which a template exe cannot reach): appends engine log
/// entries to <c>&lt;projectRoot&gt;/Temp/desktop.log</c>, or next to the
/// executable when there is no project root.
/// </summary>
internal sealed class ArenaLogFile : IDisposable
{
    private readonly System.IO.StreamWriter? _writer;
    private readonly object _sync = new();

    private ArenaLogFile(string? filePath, System.IO.StreamWriter? writer)
    {
        FilePath = filePath;
        _writer = writer;
        if(writer != null)
            Log.OnLogEntry += OnLogEntry;
    }

    public string? FilePath { get; }

    public static ArenaLogFile TryCreate(string? projectRoot)
    {
        var directory = string.IsNullOrWhiteSpace(projectRoot)
            ? AppContext.BaseDirectory
            : System.IO.Path.Combine(projectRoot, "Temp");

        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var filePath = System.IO.Path.Combine(directory, "desktop.log");
            var writer = new System.IO.StreamWriter(filePath, append: false) { AutoFlush = true };
            return new ArenaLogFile(filePath, writer);
        }
        catch(Exception)
        {
            // Logging must never prevent the game from starting.
            return new ArenaLogFile(null, null);
        }
    }

    private void OnLogEntry(LogEntry entry)
    {
        lock(_sync)
        {
            try
            {
                _writer?.WriteLine($"[{entry.Timestamp:HH:mm:ss}] [{entry.Severity.ToString().ToUpperInvariant()}] {entry.Message}");
            }
            catch(Exception)
            {
                // A failing log sink must not escape into engine callers.
            }
        }
    }

    public void Dispose()
    {
        if(_writer == null)
            return;
        Log.OnLogEntry -= OnLogEntry;
        lock(_sync)
        {
            _writer.Dispose();
        }
    }
}
