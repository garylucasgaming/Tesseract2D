namespace Engine.Frontend.Shell;

/// <summary>
/// Holds the native windows that should receive bridge messages. Targets are copied
/// under the lock and invoked outside it, because a native send to a closing webview
/// can block and must never prevent another window from registering.
/// </summary>
public sealed class WindowBroadcaster
{
    private readonly object _gate = new();
    private Action<string>? _launcher;
    private Action<string>? _tools;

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
