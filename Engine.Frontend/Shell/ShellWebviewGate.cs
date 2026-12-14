using Engine.Core.Utilities;

namespace Engine.Frontend.Shell;

/// <summary>
/// Shared gate marking the shell webview as closing or reloading. While the
/// gate is closed, message send sites drop outgoing messages instead of
/// handing them to Photino.
///
/// Rationale: Photino natively buffers outgoing web messages and flushes the
/// queue inside its own message loop (Photino_WaitForExit). A message queued
/// to a webview that is being torn down faults natively there — the
/// 2026-12-14 crash — and the exception surfaces on the pump thread inside
/// WaitForClose, where no caller-side catch can reach it.
///
/// Photino.NET 4.0.16 exposes no load-complete or navigation-finished
/// handler (verified against the 4.0.16 assembly: only WebMessageReceived,
/// WindowCreating/Created/Closing, FocusIn/Out, LocationChanged,
/// Minimized/Maximized/Restored and SizeChanged handlers exist), so reloads
/// close the gate before <c>Load</c> and reopen it right after <c>Load</c>
/// returns; <c>LauncherWindow.OnWebMessage</c> reopens again on the next
/// registered handler activity. Residual race: a message sent between
/// <c>Load</c> returning and the new page running script is still buffered
/// by the webview and could fault if the webview dies before flushing it.
/// </summary>
public sealed class ShellWebviewGate
{
    private int _closed;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>
    /// Marks the shell webview as closing or reloading. Idempotent; only the
    /// first call on a closed gate logs.
    /// </summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        if (DiagnosticSwitches.ToolDiag)
        {
            Engine.Core.Utilities.Log.Warning(
                "[Diag] shell webview gate closed (window closing/reload): outgoing messages are dropped",
                "frontend",
                "diag");
        }
    }

    /// <summary>
    /// Marks the shell webview as live again after a reload. Idempotent; only
    /// the first call on an open gate logs.
    /// </summary>
    public void Reopen()
    {
        if (Interlocked.Exchange(ref _closed, 0) != 1)
            return;

        if (DiagnosticSwitches.ToolDiag)
        {
            Engine.Core.Utilities.Log.Warning(
                "[Diag] shell webview gate reopened (page live again)",
                "frontend",
                "diag");
        }
    }

    /// <summary>Logs a dropped message at send sites under ToolDiag.</summary>
    public void LogDropped(string site, string message)
    {
        if (!DiagnosticSwitches.ToolDiag)
            return;

        var prefix = message.Length <= 80 ? message : message[..80];
        Engine.Core.Utilities.Log.Warning(
            $"[Diag] {site} dropped message while the shell webview is closing/reloading: {prefix}",
            "frontend",
            "diag");
    }
}
