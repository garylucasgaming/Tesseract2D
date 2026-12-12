using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.Utilities
{
    // Dictates the severity layer of an engine log message.
    public enum LogSeverity
    {
        Info,
        Warning,
        Error,
        Print
    }

    //global utility for handling engine wide diagnostic logging, bridges directly into the winforms editor ui console. 
    public static class Log
    {
        // BF28 verbosity gate for high-frequency, per-event diagnostic lines
        // (per-contact collision logs and similar). OFF by default so chatty
        // per-event lines cannot churn the editor console's fixed log buffer.
        // Enable with the TESSERACT2D_VERBOSE environment variable ("1" or
        // "true"), read exactly one time in the static initializer — same
        // env-gate pattern as FrameProfiler (Engine/Utilities/FrameProfiler.cs).
        // Nothing in Engine.Core depends on the editor. Tests and tools may
        // assign the field directly, like FrameProfiler.Enabled.
        public static bool Verbose = ReadVerboseFromEnvironment();

        private static bool ReadVerboseFromEnvironment()
        {
            var raw = Environment.GetEnvironmentVariable("TESSERACT2D_VERBOSE");
            return raw is "1" or "true" or "True" or "TRUE";
        }

        // Logs a message with the specified severity level. binds to winforms event
        public static event Action<LogSeverity, string>? OnLogMessage;

        // Structured log entry broadcast for consumers that need severity, source, category, data, and timestamp.
        public static event Action<LogEntry>? OnLogEntry;

        // Logs an informational message with the specified severity level. 
        public static void Info(string message, string source = "engine", string category = "general", IReadOnlyDictionary<string, object?>? data = null)
        {
            Publish(new LogEntry(DateTimeOffset.Now, LogSeverity.Info, source, category, message, data));
        }

        // Logs an informational message with the specified severity level. 
        public static void Warning(string message, string source = "engine", string category = "general", IReadOnlyDictionary<string, object?>? data = null)
        {
            Publish(new LogEntry(DateTimeOffset.Now, LogSeverity.Warning, source, category, message, data));
        }

        // Logs an informational message with the specified severity level. 
        public static void Error(string message, string source = "engine", string category = "general", IReadOnlyDictionary<string, object?>? data = null)
        {
            Publish(new LogEntry(DateTimeOffset.Now, LogSeverity.Error, source, category, message, data));
        }

        //a generic print function for logging messages to the console without severity
        public static void Print(string message, string source = "engine", string category = "general", IReadOnlyDictionary<string, object?>? data = null)
        {
            Publish(new LogEntry(DateTimeOffset.Now, LogSeverity.Print, source, category, message, data));
        }


        // Assembles the timestamp, tags the severity, and pushes it out to listeners.
        private static void FormatAndBroadcast(LogSeverity severity, string message) 
        {
            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            string severityTag = severity.ToString().ToUpper();
            string formattedMessage = $"[{timestamp}] [{severityTag}] {message}";

            if(severity == LogSeverity.Print)
            {
                 formattedMessage = $"[{timestamp}] {message}";
            }

            System.Diagnostics.Debug.WriteLine(formattedMessage); // fallback to debug output if no listeners are attached

            OnLogMessage?.Invoke(severity, formattedMessage);
        }

        // Publishes the structured entry, then broadcasts the legacy formatted line to legacy listeners.
        private static void Publish(LogEntry entry)
        {
            FormatAndBroadcast(entry.Severity, entry.Message);

            try
            {
                OnLogEntry?.Invoke(entry);
            }
            catch (Exception)
            {
                // A throwing structured listener must not suppress the legacy line or escape into engine callers.
            }
        }

    }
}
