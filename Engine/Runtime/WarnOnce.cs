using Engine.Core.Utilities;
using System.Collections.Concurrent;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Deduplicates engine warnings that would otherwise fire per evaluation
    /// call. Per-position graph evaluation (editor previews, world-gen
    /// sampling) executes nodes thousands of times per render, and the session
    /// log sink does synchronous file I/O per entry — an unthrottled warning
    /// there floods the log and stalls the editor. Each distinct key warns
    /// exactly once per process; the key set is capped so unbounded distinct
    /// values (e.g. per-position data) cannot grow it forever.
    /// </summary>
    internal static class WarnOnce
    {
        private const int MaxKeys = 256;

        private static readonly ConcurrentDictionary<string, byte> Warned = new();

        public static void Warn(string key, string message)
        {
            if (Warned.Count >= MaxKeys && !Warned.ContainsKey(key))
            {
                return;
            }

            if (!Warned.TryAdd(key, 0))
            {
                return;
            }

            Log.Warning(message);
        }
    }
}
