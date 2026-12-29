using System.Diagnostics;
using System.Text.Json;
using Editor.Backend.Builds;
using Editor.Backend.Commands;
using Editor.Backend.Processes;
using Editor.Backend.Scenes;

namespace Editor.Backend.MultiplayerTest;

/// <summary>One game instance this tool spawned: pid, spawn time, liveness.</summary>
public sealed record SpawnedClientDto(int Pid, DateTimeOffset StartedAt, bool Alive, string ExecutablePath);

/// <summary>Result of <c>multiplayer.test.spawnClients</c>.</summary>
public sealed record MultiplayerSpawnResultDto(
    bool Success,
    string Message,
    string ExecutablePath,
    IReadOnlyList<SpawnedClientDto> Spawned);

/// <summary>Result of <c>multiplayer.test.listSpawned</c>.</summary>
public sealed record MultiplayerListResultDto(IReadOnlyList<SpawnedClientDto> Instances, string ExecutablePath);

/// <summary>Result of <c>multiplayer.test.stopAll</c>.</summary>
public sealed record MultiplayerStopResultDto(int Stopped, int AlreadyExited);

/// <summary>
/// Tracks the game instances the Multiplayer Test tool launched. Only processes
/// this service started are ever listed or killed — never arbitrary pids.
/// </summary>
public sealed class MultiplayerTestService
{
    private const int MaxClients = 8;

    private readonly object _gate = new();
    private readonly List<Process> _spawned = new();
    private readonly Dictionary<int, DateTimeOffset> _startedAt = new();
    private readonly Dictionary<int, string> _executablePaths = new();

    /// <summary>
    /// Launches <paramref name="count"/> copies of the project's packaged DesktopGL
    /// game. The tool does NOT build: it launches the same artifact the Build tool
    /// produces (Build/desktopgl/&lt;Name&gt;.Desktop.exe), so the workflow is
    /// "build once, spawn N". No role arguments are passed — every instance starts
    /// the game normally and the user hosts/joins from inside each one.
    /// </summary>
    public MultiplayerSpawnResultDto SpawnClients(
        int count,
        string? extraArgs,
        string projectRoot,
        string projectName)
    {
        if (count is < 1 or > MaxClients)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, $"Client count must be between 1 and {MaxClients}.");
        }

        var (executablePath, _, artifactFound) = ProjectBuildService.GetRevealTarget(
            projectRoot,
            projectName,
            BuildTargets.DesktopGl);
        if (!artifactFound || !File.Exists(executablePath))
        {
            throw new InvalidOperationException(
                $"No DesktopGL package was found at '{executablePath}'. "
                + "Open the Build tool, run 'Build package' (DesktopGL target), then spawn clients again.");
        }

        var spawnedNow = new List<SpawnedClientDto>();
        var lockTaken = false;
        try
        {
            Monitor.Enter(_gate, ref lockTaken);
            for (var index = 0; index < count; index++)
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    // User-supplied pass-through args only (empty by default). No
                    // role/argv conventions: the session API is user gameplay code.
                    Arguments = extraArgs ?? string.Empty,
                    UseShellExecute = false,
                    // Start each copy in the package folder so the packaged manifest
                    // and content resolve the same way as a normal double-click run.
                    WorkingDirectory = Path.GetDirectoryName(executablePath)!,
                };
                // UseShellExecute=false is deliberate: ShellExecuteEx's nested
                // message pump can re-enter WebView2 when this runs on a
                // Photino tool-window thread (see ProjectFileCommands
                // .LaunchProcessDefault crash evidence).
                var process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException($"Unable to launch '{executablePath}'.");
                var startedAt = DateTimeOffset.Now;
                // User-facing game instances: tracked for diagnostics and for this
                // tool's stopAll, but NOT killed when the editor exits
                // (see EditorProcessRegistry's detached-registration contract).
                EditorProcessRegistry.RegisterDetached(
                    process,
                    $"multiplayer test client {index + 1}/{count}: {executablePath}");
                _spawned.Add(process);
                _startedAt[process.Id] = startedAt;
                _executablePaths[process.Id] = executablePath;
                spawnedNow.Add(new SpawnedClientDto(process.Id, startedAt, Alive: true, executablePath));
            }
        }
        finally
        {
            if (lockTaken)
            {
                Monitor.Exit(_gate);
            }
        }

        return new MultiplayerSpawnResultDto(
            Success: true,
            Message: $"Launched {count} game instance{(count == 1 ? string.Empty : "s")} from '{Path.GetFileName(executablePath)}'. "
                + "Host a session in one instance (NetworkSession.Host) and connect from the others (NetworkSession.Connect).",
            ExecutablePath: executablePath,
            Spawned: spawnedNow);
    }

    /// <summary>PIDs + start times + alive state for every instance this tool launched.</summary>
    public MultiplayerListResultDto ListSpawned(string projectRoot, string projectName)
    {
        lock (_gate)
        {
            var instances = new List<SpawnedClientDto>();
            foreach (var process in _spawned)
            {
                var alive = !process.HasExited;
                instances.Add(new SpawnedClientDto(
                    process.Id,
                    _startedAt.TryGetValue(process.Id, out var startedAt) ? startedAt : DateTimeOffset.Now,
                    Alive: alive,
                    _executablePaths.TryGetValue(process.Id, out var path) ? path : string.Empty));
            }

            var (executablePath, _, artifactFound) = ProjectBuildService.GetRevealTarget(
                projectRoot,
                projectName,
                BuildTargets.DesktopGl);
            return new MultiplayerListResultDto(
                instances,
                artifactFound ? executablePath : string.Empty);
        }
    }

    /// <summary>
    /// Kills the spawned instances this tool launched (only ones it launched).
    /// Exited instances are pruned from tracking.
    /// </summary>
    public MultiplayerStopResultDto StopAll()
    {
        lock (_gate)
        {
            var stopped = 0;
            var alreadyExited = 0;
            foreach (var process in _spawned)
            {
                try
                {
                    if (process.HasExited)
                    {
                        alreadyExited++;
                        continue;
                    }

                    process.Kill(entireProcessTree: true);
                    stopped++;
                }
                catch (Exception)
                {
                    // A kill racing the process's own exit (or an access-denied on
                    // an already-dead pid) must not fail the whole stopAll.
                    if (process.HasExited)
                    {
                        alreadyExited++;
                    }
                }
            }

            _spawned.Clear();
            _startedAt.Clear();
            _executablePaths.Clear();
            return new MultiplayerStopResultDto(stopped, alreadyExited);
        }
    }
}

/// <summary>
/// Registers the Multiplayer Test tool commands (Phase 1 item 7b; React path
/// only — WinForms is frozen and gets no new UI). The tool spawns copies of the
/// project's packaged DesktopGL game for manual multiplayer connection testing;
/// it does not build, auto-connect, or pass role arguments.
/// </summary>
public static class MultiplayerTestCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        var service = new MultiplayerTestService();

        catalog.Register(
            CreateMetadata(
                "multiplayer.test.spawnClients",
                "Spawn Game Clients",
                new[] { "count" },
                new[] { "project:manage" },
                runsOnWorker: true),
            (input, _) =>
            {
                var request = Deserialize<SpawnClientsRequest>(input);
                var dto = service.SpawnClients(
                    request.Count,
                    request.ExtraArgs,
                    session.RequireProjectRootPath(),
                    session.RequireProjectName());
                return Serialize(dto);
            });

        catalog.Register(
            CreateMetadata(
                "multiplayer.test.listSpawned",
                "List Spawned Game Clients",
                Array.Empty<string>(),
                new[] { "project:read" }),
            (_, _) => Serialize(service.ListSpawned(
                session.RequireProjectRootPath(),
                session.RequireProjectName())));

        catalog.Register(
            CreateMetadata(
                "multiplayer.test.stopAll",
                "Stop Spawned Game Clients",
                Array.Empty<string>(),
                new[] { "project:manage" }),
            (_, _) => Serialize(service.StopAll()));
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] permissions,
        bool runsOnWorker = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: permissions,
            Undoable: false,
            MutatesScene: false,
            RunsOnWorker: runsOnWorker);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class SpawnClientsRequest
    {
        public int Count { get; set; }

        public string? ExtraArgs { get; set; }
    }
}
