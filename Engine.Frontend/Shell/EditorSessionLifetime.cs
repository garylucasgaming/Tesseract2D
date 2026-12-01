namespace Engine.Frontend.Shell;

/// <summary>
/// Coordinates shutdown between the host window that owns Photino's single message
/// loop and the editor shell window that is created as its child. A child window's
/// WaitForClose returns immediately, so the shell thread ending is not a shutdown
/// signal; only an actual shell close or host close is.
/// </summary>
public sealed class EditorSessionLifetime
{
    private readonly TaskCompletionSource<bool> _closed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action _requestShutdown;
    private readonly Action _closeHost;
    private int _closeRequested;

    public EditorSessionLifetime(Action requestShutdown, Action closeHost)
    {
        _requestShutdown = requestShutdown ?? throw new ArgumentNullException(nameof(requestShutdown));
        _closeHost = closeHost ?? throw new ArgumentNullException(nameof(closeHost));
    }

    public bool IsClosed => _closed.Task.IsCompleted;

    public void WaitForClose() => _closed.Task.GetAwaiter().GetResult();

    public void OnShellClosing()
    {
        if (!TryBeginClose())
            return;

        _requestShutdown();
        _closeHost();
    }

    public void OnHostRunReturned()
    {
        if (!TryBeginClose())
            return;

        _requestShutdown();
    }

    private bool TryBeginClose()
    {
        if (Interlocked.Exchange(ref _closeRequested, 1) != 0)
            return false;

        _closed.TrySetResult(true);
        return true;
    }
}
