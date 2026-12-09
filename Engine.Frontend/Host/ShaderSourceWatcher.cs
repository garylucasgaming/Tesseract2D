using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Engine.Frontend.Host;

/// <summary>
/// Background shader-source watcher (Phase 4): a <see cref="FileSystemWatcher"/>
/// over the project's <c>Assets/Effects</c> folder with a one-second throttle,
/// modeled on <see cref="GameplayScriptWatcher"/>. Any <c>.fx</c> change
/// dispatches the <c>shader.reloadEffects</c> command through the host command
/// dispatcher, which runs the coalesced in-process content build and queues a
/// fresh Effect load on every live ShaderComponent. The watcher intentionally
/// watches the whole Effects folder instead of tracking the include graph: a
/// file that others <c>#include</c> is not itself a loaded asset, and the
/// in-process rebuild of a small project is cheap.
/// </summary>
public sealed class ShaderSourceWatcher : IDisposable
{
    private readonly CommandDispatcherBridge _dispatch;
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private DateTimeOffset _lastTrigger = DateTimeOffset.MinValue;
    private string? _projectRoot;
    private bool _disposed;

    /// <summary>
    /// Seam between this host class and the command dispatcher. Implemented in
    /// <see cref="EditorBackendHost"/> as an async dispatch of the reload command.
    /// </summary>
    public delegate void CommandDispatcherBridge(string commandId);

    public ShaderSourceWatcher(CommandDispatcherBridge dispatch)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
    }

    /// <summary>
    /// Handles a project-open notification: restarts the watcher for the new
    /// project root, or stops watching when the project carries no assets root.
    /// </summary>
    public void OnProjectOpened(string rootPath)
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _projectRoot = rootPath;
            RestartLocked();
        }
    }

    private void RestartLocked()
    {
        StopWatcherLocked();
        var effectsRoot = ResolveEffectsRoot(_projectRoot!);
        if (!Directory.Exists(effectsRoot))
        {
            return;
        }

        var watcher = new FileSystemWatcher(effectsRoot, "*.fx")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        watcher.Changed += OnSourceChanged;
        watcher.Created += OnSourceChanged;
        watcher.Renamed += OnSourceChanged;
        watcher.EnableRaisingEvents = true;
        _watcher = watcher;

        Log.Info(
            "[ShaderWatcher] Background watcher active on Assets/Effects shaders.",
            source: "ShaderWatcher",
            category: "Content");
    }

    private static string ResolveEffectsRoot(string projectRoot)
    {
        try
        {
            var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(projectRoot));
            return Path.Combine(ProjectLayout.GetAssetsPath(projectRoot, manifest), "Effects");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A missing or unreadable manifest falls back to the default layout
            // so the watcher still covers conventionally laid-out projects.
            return Path.Combine(projectRoot, "Content", "Assets", "Effects");
        }
    }

    private void OnSourceChanged(object sender, FileSystemEventArgs e)
    {
        // Same parity throttle as the script watcher: bursts of save events
        // collapse into one rebuild.
        lock (_gate)
        {
            if (_disposed || _projectRoot is null)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if ((now - _lastTrigger).TotalMilliseconds < 1000)
            {
                return;
            }

            _lastTrigger = now;
        }

        Log.Info(
            "Shader source changes detected. Rebuilding content in background...",
            source: "ShaderWatcher",
            category: "Content");
        _dispatch("shader.reloadEffects");
    }

    private void StopWatcherLocked()
    {
        if (_watcher is null)
        {
            return;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _watcher = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopWatcherLocked();
        }
    }
}
