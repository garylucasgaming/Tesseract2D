using Engine.Core.Utilities;

namespace Engine.Frontend.Shell;

/// <summary>
/// Holds the native windows that should receive bridge messages. Targets are copied
/// under the lock and invoked outside it, because a native send to a closing webview
/// can block and must never prevent another window from registering.
/// </summary>
public sealed class WindowBroadcaster
{
    private readonly object _gate = new();
    private readonly ShellWebviewGate? _shellGate;
    private Action<string>? _launcher;
    private Action<string>? _tools;

    public WindowBroadcaster(ShellWebviewGate? shellGate = null)
    {
        _shellGate = shellGate;
    }

    public void SetLauncher(Action<string>? send) => Set(ref _launcher, send);

    public void SetTools(Action<string>? send) => Set(ref _tools, send);

    public void Broadcast(string message)
    {
        Action<string>? launcher;
        Action<string>? tools;

        lock (_gate)
        {
            launcher = _launcher;
            tools = _tools;
        }

        // Teardown gate: while the shell webview is closing or reloading, a
        // message handed to Photino is natively buffered and flushes inside
        // the message loop where a fault is fatal (2026-12-14 crash).
        if (_shellGate is { IsClosed: true })
        {
            _shellGate.LogDropped("broadcaster fan-out", message);
            return;
        }

        if (DiagnosticSwitches.ToolDiag
            && (message.Contains("\"name\":\"ToolClosed\"") || message.Contains("\"name\":\"ToolOpened\"")))
        {
            Engine.Core.Utilities.Log.Warning(
                $"[Diag] broadcaster fan-out: launcher={launcher is not null} tools={tools is not null} msg={message}",
                "frontend",
                "diag");
        }

        launcher?.Invoke(message);
        tools?.Invoke(message);
    }

    private void Set(ref Action<string>? target, Action<string>? send)
    {
        lock (_gate)
        {
            target = send;
        }
    }
}
