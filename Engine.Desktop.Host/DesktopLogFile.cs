using Engine.Core.Utilities;
using System;
using System.IO;

namespace Engine.Desktop.Host
{
    /// <summary>
    /// Appends engine log entries to a file under the project's <c>Temp</c> folder
    /// (or next to the host when there is no project). A WinExe has no console, so
    /// this is how a standalone run explains what it loaded or why it fell back.
    /// </summary>
    internal sealed class DesktopLogFile : IDisposable
    {
        private readonly StreamWriter _writer;
        private readonly object _sync = new();

        private DesktopLogFile(string filePath, StreamWriter writer)
        {
            FilePath = filePath;
            _writer = writer;
            Log.OnLogEntry += OnLogEntry;
        }

        public string FilePath { get; }

        public static DesktopLogFile? TryCreate(string? projectRoot)
        {
            var directory = string.IsNullOrWhiteSpace(projectRoot)
                ? AppContext.BaseDirectory
                : Path.Combine(projectRoot, "Temp");

            try
            {
                Directory.CreateDirectory(directory);
                var filePath = Path.Combine(directory, "desktop.log");
                var writer = new StreamWriter(filePath, append: false) { AutoFlush = true };
                return new DesktopLogFile(filePath, writer);
            }
            catch(Exception)
            {
                // Logging must never prevent the game from starting.
                return null;
            }
        }

        private void OnLogEntry(LogEntry entry)
        {
            lock(_sync)
            {
                try
                {
                    _writer.WriteLine(
                        $"[{entry.Timestamp:HH:mm:ss}] [{entry.Severity.ToString().ToUpperInvariant()}] {entry.Message}");
                }
                catch(Exception)
                {
                    // A failing log sink must not escape into engine callers.
                }
            }
        }

        public void Dispose()
        {
            Log.OnLogEntry -= OnLogEntry;

            lock(_sync)
            {
                _writer.Dispose();
            }
        }
    }
}
