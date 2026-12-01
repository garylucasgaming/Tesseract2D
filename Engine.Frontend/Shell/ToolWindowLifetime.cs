namespace Engine.Frontend.Shell;

/// <summary>
/// Keeps a secondary Photino window's creating thread alive. Win32 destroys a window
/// when its creating thread exits, and WaitForClose returns immediately for windows
/// that do not own the shared Photino message loop.
/// </summary>
public sealed class ToolWindowLifetime
{
    private readonly TaskCompletionSource<bool> _closed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closeRequested;

    public bool IsClosed => _closed.Task.IsCompleted;

    public void WaitForClose() => _closed.Task.GetAwaiter().GetResult();

    public void OnClosing()
    {
        if (Interlocked.Exchange(ref _closeRequested, 1) == 0)
            _closed.TrySetResult(true);
    }
}
