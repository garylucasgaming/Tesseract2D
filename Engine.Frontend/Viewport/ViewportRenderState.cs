namespace Engine.Frontend.Viewport;

public sealed class ViewportRenderState
{
    private readonly object _gate = new();
    private IntPtr _shellHandle;
    private IntPtr _viewportHandle;
    private bool _shutdownRequested;

    public void SetShellHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
            return;

        lock (_gate)
            _shellHandle = handle;
    }

    public void SetViewportHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
            return;

        lock (_gate)
            _viewportHandle = handle;
    }

    public bool TryGetWindowHandles(out IntPtr shellHandle, out IntPtr viewportHandle)
    {
        lock (_gate)
        {
            shellHandle = _shellHandle;
            viewportHandle = _viewportHandle;
            return shellHandle != IntPtr.Zero && viewportHandle != IntPtr.Zero;
        }
    }

    public void RequestShutdown()
    {
        lock (_gate)
            _shutdownRequested = true;
    }

    public bool ShutdownRequested
    {
        get
        {
            lock (_gate)
                return _shutdownRequested;
        }
    }
}
