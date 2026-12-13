using Engine.Frontend.Interop;
using Engine.Frontend.Shell;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Hands viewport visibility requests from the shell thread to the MonoGame
/// thread. Win32 owner/show/hide calls are made on the viewport thread so they
/// never block Photino's native message loop. Placement and back-buffer size
/// are applied by <see cref="FrontendGame"/> from the returned placement.
/// </summary>
public sealed class ViewportWindowCoordinator
{
    private readonly ViewportRenderState _state;
    private readonly object _gate = new();
    private ViewportPlacement? _latestPlacement;
    private bool _attached;
    private bool _hidden;
    private bool _occluded;
    private bool _dirty = true;

    public ViewportWindowCoordinator(ViewportRenderState state)
    {
        _state = state;
    }

    public void SetShellHandle(IntPtr handle)
    {
        _state.SetShellHandle(handle);
        MarkDirty();
    }

    public void SetViewportHandle(IntPtr handle)
    {
        _state.SetViewportHandle(handle);
        MarkDirty();
    }

    public bool TryGetShellHandle(out IntPtr shellHandle)
        => _state.TryGetShellHandle(out shellHandle);

    public bool TryGetViewportHandle(out IntPtr viewportHandle)
        => _state.TryGetViewportHandle(out viewportHandle);

    public void ApplyPlacement(ViewportPlacement placement)
    {
        lock (_gate)
            _latestPlacement = placement;

        MarkDirty();
    }

    public void SetMinimized(bool minimized)
    {
        lock (_gate)
            _hidden = minimized;

        MarkDirty();
    }

    /// <summary>
    /// Webview overlay occlusion (ALL TOOLS palette). Combined with the closed
    /// flag so a palette open during minimize/closing still hides the HWND.
    /// </summary>
    public void SetOccluded(bool occluded)
    {
        lock (_gate)
            _occluded = occluded;

        MarkDirty();
    }

    public void CloseViewport()
    {
        lock (_gate)
            _hidden = true;

        MarkDirty();
    }

    /// <summary>
    /// Clears the launcher-return hide: the next slot report shows the viewport
    /// again. A no-op while no viewport handle exists (first startup, where the
    /// game thread has nothing to show yet).
    /// </summary>
    public void RestoreViewport()
    {
        lock (_gate)
            _hidden = false;

        MarkDirty();
    }

    /// <summary>
    /// Applies one pending placement change. Called from the MonoGame update loop.
    /// </summary>
    public ViewportPlacement? ApplyPending()
    {
        IntPtr viewportHandle;
        ViewportPlacement? placement;
        bool hidden;
        bool needsOwner;

        lock (_gate)
        {
            if (!_dirty || !_state.TryGetWindowHandles(out var shellHandle, out viewportHandle))
                return null;

            needsOwner = !_attached;
            placement = _latestPlacement;
            hidden = _hidden || _occluded;
            _dirty = false;
            _attached = true;

            if (needsOwner)
                Win32Window.SetOwner(viewportHandle, shellHandle);
        }

        if (hidden)
        {
            Win32Window.Hide(viewportHandle);
            return null;
        }

        Win32Window.Show(viewportHandle);
        return placement;
    }

    private void MarkDirty()
    {
        lock (_gate)
            _dirty = true;
    }
}
