using System.Diagnostics;

namespace Editor.Backend.Processes;

/// <summary>
/// Registry of editor-owned child processes so nothing the editor spawned
/// (dotnet build/publish/test, the AI doctor/probe, later tooling) survives the
/// editor process. Windows does not kill children when a parent exits, and the
/// observed symptom was orphaned msbuild/conhost processes persisting minutes
/// after the editor closed.
///
/// Spawn sites register their <see cref="Process"/> right after Start and
/// unregister when the process is reaped (cancellation or normal completion);
/// the registry only needs to cover processes still running when the editor
/// exits. User-facing spawns (files.reveal's explorer, LaunchProcessDefault's
/// shell-opened documents and launched games) must NOT be registered — use
/// <see cref="RegisterDetached"/> if such a site ever needs tracking without
/// kill-on-exit.
/// All members are thread-safe: spawns happen on build-job and dispatcher
/// threads while KillAllOnExit runs on the exiting UI thread.
/// </summary>
public static class EditorProcessRegistry
{
    private sealed record Entry(Process Process, string Purpose, bool KillOnExit);

    private static readonly object Gate = new();
    private static readonly List<Entry> Entries = new();

    /// <summary>Number of processes currently tracked (any kind). Test seam.</summary>
    public static int RegisteredCount
    {
        get
        {
            lock (Gate)
                return Entries.Count;
        }
    }

    /// <summary>
    /// Registers an editor-owned process for kill-on-exit (entire process tree).
    /// </summary>
    public static void Register(Process process, string purpose)
        => Add(process, purpose, killOnExit: true);

    /// <summary>
    /// Registers a deliberately detached, user-facing process: tracked for
    /// diagnostics but excluded from <see cref="KillAllOnExit"/>.
    /// </summary>
    public static void RegisterDetached(Process process, string purpose)
        => Add(process, purpose, killOnExit: false);

    /// <summary>
    /// Drops a registration. Call in the spawn site's finally (or rely on it
    /// being a no-op once the process has been reaped by the site itself).
    /// </summary>
    public static void Unregister(Process process)
    {
        if (process is null)
            return;

        lock (Gate)
            Entries.RemoveAll(entry => ReferenceEquals(entry.Process, process));
    }

    /// <summary>
    /// Best-effort Kill(entireProcessTree: true) for every registered,
    /// editor-owned process that is still alive. Called LAST in the editor's
    /// exit sequence — after tool-window webviews are closed and the backend
    /// host is disposed. Swallows every failure: an exited or already-reaped
    /// process, or one whose handle was disposed by the spawn site, must never
    /// break shutdown. Returns how many live trees were killed (test seam).
    /// </summary>
    public static int KillAllOnExit()
    {
        List<Entry> snapshot;
        lock (Gate)
        {
            snapshot = new List<Entry>(Entries);
            Entries.Clear();
        }

        var killed = 0;
        foreach (var entry in snapshot)
        {
            if (!entry.KillOnExit)
                continue;

            try
            {
                if (!entry.Process.HasExited)
                {
                    entry.Process.Kill(entireProcessTree: true);
                    killed++;
                }
            }
            catch (Exception)
            {
                // Best effort: ObjectDisposedException (site disposed its handle),
                // InvalidOperationException (no handle), Win32Exception (gone).
            }
        }

        return killed;
    }

    private static void Add(Process process, string purpose, bool killOnExit)
    {
        if (process is null)
            return;

        lock (Gate)
        {
            // A replaced process object for the same purpose (should not happen)
            // still leaves the older registration; KillAllOnExit tolerates
            // already-exited processes, so no dedup needed.
            Entries.Add(new Entry(process, purpose, killOnExit));
        }
    }
}
