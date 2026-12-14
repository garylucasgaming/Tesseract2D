using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Editor.Backend.Serialization;

/// <summary>
/// Retains the recovery reports of lenient editor opens (scene files, sibling
/// map files, database files) and backs each recovered file up before a save
/// overwrites it.
///
/// The backup copies the ORIGINAL bytes recorded at load time
/// (<see cref="LoadRecoveryReport.OriginalBytes"/>) — not a <c>File.Copy</c> of
/// the on-disk file — because the on-disk content may already differ from what
/// the user opened (an earlier save in a previous session, or an external
/// process); the recorded bytes are the ones the user actually had. The record
/// is consumed (cleared) once its backup is written, so a save only ever
/// produces one <c>.bak</c> per recovered load.
/// </summary>
public sealed class RecoveredLoadRegistry
{
    private readonly object _lock = new();
    private readonly Dictionary<string, LoadRecoveryReport> _pending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Retains the recovery reports of one lenient load; latest report per path wins.</summary>
    public void Retain(IEnumerable<LoadRecoveryReport>? reports)
    {
        if (reports is null)
        {
            return;
        }

        lock (_lock)
        {
            foreach (var report in reports)
            {
                _pending[Normalize(report.SourcePath)] = report;
            }
        }
    }

    /// <summary>Drops any pending recovery for a path, e.g. after a clean (non-recovered) reload.</summary>
    public void Clear(string fullPath)
    {
        lock (_lock)
        {
            _pending.Remove(Normalize(fullPath));
        }
    }

    /// <summary>
    /// Returns the pending recovery report for a path WITHOUT consuming it
    /// (unlike <see cref="PrepareSave"/>, which clears the record). Callers use
    /// this to inspect what a load recovered — e.g. whether it skipped
    /// components — before deciding whether a save over that path is safe.
    /// </summary>
    public LoadRecoveryReport? Peek(string fullPath)
    {
        lock (_lock)
        {
            return _pending.TryGetValue(Normalize(fullPath), out var report) ? report : null;
        }
    }

    /// <summary>
    /// Called before a save overwrites <paramref name="fullPath"/>: writes
    /// <c>&lt;file&gt;.bak</c> with the recorded original bytes for every pending
    /// recovery on that path and clears those records. Returns the .bak paths
    /// written (empty when the path has no pending recovery).
    /// </summary>
    public IReadOnlyList<string> PrepareSave(string fullPath)
    {
        LoadRecoveryReport report;
        lock (_lock)
        {
            var key = Normalize(fullPath);
            if (!_pending.TryGetValue(key, out report!))
            {
                return Array.Empty<string>();
            }
            _pending.Remove(key);
        }

        if (report.OriginalBytes is not { Length: > 0 } originalBytes)
        {
            return Array.Empty<string>();
        }

        var backupPath = fullPath + ".bak";
        RotateBackups(backupPath);
        File.WriteAllBytes(backupPath, originalBytes);
        Log.Info(
            $"[RecoveredLoadRegistry] Backed up the original bytes of the recovered file '{report.SourcePath}' to '{backupPath}' before the save overwrote it.",
            source: "RecoveredLoadRegistry",
            category: "Serialization");
        return new[] { backupPath };
    }

    /// <summary>
    /// Number of prior backup generations kept per file: <c>&lt;file&gt;.bak</c>
    /// is the newest, <c>&lt;file&gt;.bak.1</c> the previous, and so on. Rotation
    /// matters because a save of an ALREADY-degraded file (e.g. a scene whose
    /// script components were skipped at load) would otherwise overwrite the
    /// single .bak holding the last intact copy.
    /// </summary>
    private const int MaxBackupVersions = 3;

    /// <summary>
    /// Shifts existing backups down one slot (<c>.bak</c> → <c>.bak.1</c> →
    /// <c>.bak.2</c>) and drops the oldest. Best-effort: a locked or undeletable
    /// backup must never block the upcoming save, so failures are swallowed.
    /// </summary>
    private static void RotateBackups(string backupPath)
    {
        for (var version = MaxBackupVersions - 1; version >= 1; version--)
        {
            var source = version == 1 ? backupPath : $"{backupPath}.{version - 1}";
            var target = $"{backupPath}.{version}";
            try
            {
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                if (File.Exists(source))
                {
                    File.Move(source, target);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Rotation is opportunistic; the primary .bak write below still
                // proceeds even if an older generation could not be shifted.
            }
        }
    }

    private static string Normalize(string path)
        => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Environment.CurrentDirectory, path));
}
