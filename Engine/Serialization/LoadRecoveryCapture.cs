using System;
using System.Collections.Generic;
using Engine.Core.Utilities;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Captures the warning/error entries a lenient load logs through the
    /// built-in <see cref="Log"/> as the recovery notes of a
    /// <see cref="LoadRecoveryReport"/>. Nested captures divert entries to the
    /// innermost open scope only, so a nested loader (scene → tilemap, scene →
    /// database folder) does not double-report the same note into the outer
    /// report.
    /// </summary>
    public static class LoadRecoveryCapture
    {
        private static readonly Stack<Scope> Active = new();

        /// <summary>
        /// Runs <paramref name="load"/> while capturing Warning/Error log
        /// entries. Captures must stay on the load call's thread; the engine
        /// loads scenes/databases on the caller's thread today, so no locking
        /// beyond the stack itself.
        /// </summary>
        public static (T Result, List<string> Notes) Run<T>(Func<T> load)
        {
            var scope = new Scope();
            Active.Push(scope);
            Log.OnLogEntry += scope.Handler;
            try
            {
                return (load(), scope.Notes);
            }
            finally
            {
                Log.OnLogEntry -= scope.Handler;
                Active.Pop();
            }
        }

        private sealed class Scope
        {
            public readonly List<string> Notes = new();

            public void Handler(LogEntry entry)
            {
                // Only the innermost open capture records; outer captures skip
                // entries that a nested loader already diverted.
                if(Active.Count == 0 || !ReferenceEquals(Active.Peek(), this))
                    return;

                if(entry.Severity == LogSeverity.Warning || entry.Severity == LogSeverity.Error)
                    Notes.Add(entry.Message);
            }
        }
    }
}
