using System;

namespace Engine.Core.Utilities
{
    /// <summary>
    /// Diagnostic on/off switches for the heavy load-path passes, so a session
    /// can bisect a load stall (e.g. a uniform per-step delay across
    /// DatabaseSerializer → TileMapSerializer → scene load) by turning one
    /// pass off and reloading.
    ///
    /// Every switch is read from its environment variable AT THE POINT OF USE
    /// (never cached in a static initializer) — the gated passes run at scene
    /// boundaries / per load, so a cheap <c>GetEnvironmentVariable</c> per call
    /// is fine and tests can flip a variable per-test. A static helper of pure
    /// env reads is acceptable because it holds no state; the one-per-session
    /// "disabled" Log.Info line is guarded at the call sites instead.
    ///
    /// Accepted values: the variable set to "0" (or "false", any of the common
    /// casings) turns the pass OFF; unset, empty, or any other value leaves
    /// the pass ON, so the default behavior is byte-identical to before.
    /// </summary>
    public static class DiagnosticSwitches
    {
        /// <summary>
        /// <c>TESSERACT2D_ASSET_SWEEP</c> — the BF35 scene-boundary mark/sweep
        /// of unreferenced assets (dispose + evict in the tracked content
        /// manager) AND the inactive-scene cache release that follows it. Off:
        /// the tracker keeps recording, but nothing is swept or evicted at
        /// scene boundaries.
        /// </summary>
        public static bool AssetSweep => !IsDisabled("TESSERACT2D_ASSET_SWEEP");

        /// <summary>
        /// <c>TESSERACT2D_RECOVERY</c> — the lenient-load recovery machinery:
        /// note capture, <c>LoadRecoveryReport</c> construction/aggregation and
        /// (downstream of the reports) the editor's backup-intent registration.
        /// Off: loads stay LENIENT under the current rules, they just produce
        /// no recovery reports and no <c>.bak</c> prep intent.
        /// </summary>
        public static bool LoadRecovery => !IsDisabled("TESSERACT2D_RECOVERY");

        /// <summary>
        /// <c>TESSERACT2D_REF_REGISTRY</c> — the cross-database reference
        /// machinery: the registry consult in the resolve pass (cross-file
        /// Database/row <c>$ref</c> re-wiring), the unresolved-cross-database
        /// reference detector, and the deferred rewire pass. Off: only
        /// same-file references re-wire (pre-registry behavior).
        /// </summary>
        public static bool RefRegistry => !IsDisabled("TESSERACT2D_REF_REGISTRY");

        /// <summary>
        /// <c>TESSERACT2D_TOOL_DIAG</c> — opt-in tool-window lifecycle tracing
        /// (<c>[Diag]</c> lines in the tool open/close paths). OFF by default:
        /// these lines sit on the tool-event delivery path, and every emitted
        /// line itself becomes a forwarded <c>LogEntryReceived</c> event, which
        /// used to grow exponentially and bury the shell webview in messages.
        /// </summary>
        public static bool ToolDiag => IsEnabled("TESSERACT2D_TOOL_DIAG");

        private static bool IsDisabled(string variable)
        {
            var raw = Environment.GetEnvironmentVariable(variable);
            return raw is "0" or "false" or "False" or "FALSE";
        }

        // Inverse default of IsDisabled: unset/empty means OFF, only an
        // affirmative value turns the switch on.
        private static bool IsEnabled(string variable)
        {
            var raw = Environment.GetEnvironmentVariable(variable);
            return raw is "1" or "true" or "True" or "TRUE";
        }
    }
}
