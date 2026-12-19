using Engine.Frontend.Interop;
using Engine.Frontend.Shell;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Hands viewport visibility requests from the shell thread to the MonoGame
/// thread. The viewport is a child window of the shell, so Win32 moves and clips
/// it with the editor; show/hide calls are still made on the viewport thread so
/// they never block Photino's native message loop.
/// </summary>
public sealed class ViewportWindowCoordinator
{
    private readonly ViewportRenderState _state;
    private readonly object _gate = new();
    private ViewportPlacement? _latestPlacement;
    private bool _hidden;
    private bool _occluded;
    private bool _composited;
    private bool _dirty = true;

    public ViewportWindowCoordinator(
        ViewportRenderState state,
        ViewportFrameHub? frameHub = null,
        ViewportInputForwarder? inputForwarder = null)
    {
        _state = state;
        FrameHub = frameHub;
        InputForwarder = inputForwarder;
    }

    public ViewportFrameHub? FrameHub { get; }

    public ViewportInputForwarder? InputForwarder { get; }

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

    /// <summary>
    /// When true the native viewport HWND stays hidden while frames are
    /// presented inside the main editor webview by <see cref="FrameHub"/>.
    /// </summary>
    public void SetComposited(bool composited)
    {
        lock (_gate)
            _composited = composited;

        FrameHub?.SetStreaming(composited);
        InputForwarder?.SetActive(composited);
        MarkDirty();
    }

    /// <summary>Whether the shell's current state wants the native viewport HWND hidden.</summary>
    public bool TargetHidden
    {
        get
        {
            lock (_gate)
                return _hidden || _occluded || _composited;
        }
    }

    public bool IsComposited
    {
        get
        {
            lock (_gate)
                return _composited;
        }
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

        lock (_gate)
        {
            if (!_dirty || !_state.TryGetWindowHandles(out _, out viewportHandle))
                return null;

            placement = _latestPlacement;
            hidden = _hidden || _occluded || _composited;
            _dirty = false;
        }

        if (hidden)
        {
            Win32Window.Hide(viewportHandle);
            return placement;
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
