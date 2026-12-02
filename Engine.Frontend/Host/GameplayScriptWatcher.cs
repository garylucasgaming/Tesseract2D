using Editor.Backend.Events;
using Engine.Core.Runtime;
using Engine.Core.Utilities;

namespace Engine.Frontend.Host;

/// <summary>
/// Background gameplay-script watcher (A29 stage 2) — the React-editor port of
/// the frozen WinForms watcher (<c>Editor/Form1.cs:173-260</c>): a
/// <see cref="FileSystemWatcher"/> over <c>Content/Assets</c> with a one-second
/// throttle that rebuilds the gameplay project and hot-reloads its assembly.
/// Changes are forwarded as <c>scripts.reloadTypes</c> dispatches through the
/// host command dispatcher, so mode guards, dirty marking, and event fan-out use
/// the same path as the manual Reload button. Build errors surface through the
/// normal command failure/log path; the previous assembly stays loaded.
/// </summary>
public sealed class GameplayScriptWatcher : IDisposable
{
    private readonly CommandDispatcherBridge _dispatch;
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private DateTimeOffset _lastTrigger = DateTimeOffset.MinValue;
    private string? _projectRoot;
    private string? _projectName;
    private bool _disposed;

    /// <summary>
    /// Seam between this host class and the command dispatcher. Implemented in
    /// <see cref="EditorBackendHost"/> as an async dispatch of the reload command.
    /// </summary>
    public delegate void CommandDispatcherBridge(string commandId);

    public GameplayScriptWatcher(CommandDispatcherBridge dispatch)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
    }

    /// <summary>
    /// Handles a project-open notification: restarts the watcher for the new
    /// project root, or stops watching when the project carries no source root.
    /// </summary>
    public void OnProjectOpened(string rootPath, string projectName)
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _projectRoot = rootPath;
            _projectName = projectName;
            RestartLocked();
        }
    }

    /// <summary>Stops watching without disposing the watcher instance.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _projectRoot = null;
            _projectName = null;
            StopWatcherLocked();
        }
    }

    private void RestartLocked()
    {
        StopWatcherLocked();
        var sourceRoot = ProjectPaths.GetScriptSourceRoot(_projectRoot!);
        if (!Directory.Exists(sourceRoot))
        {
            return;
        }

        var watcher = new FileSystemWatcher(sourceRoot, "*.cs")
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
            "[ScriptWatcher] Background watcher active on Content/Assets scripts.",
            source: "ScriptWatcher",
            category: "Scripts");
    }

    private void OnSourceChanged(object sender, FileSystemEventArgs e)
    {
        // WinForms parity throttle (Form1.cs:201-214): bursts of save events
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
            "Code changes detected. Compiling in background...",
            source: "ScriptWatcher",
            category: "Scripts");
        _dispatch("scripts.reloadTypes");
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
