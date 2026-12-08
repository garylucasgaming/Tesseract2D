using System.Drawing;
using Engine.Frontend.Bridge;
using Engine.Frontend.Interop;
using Engine.Frontend.Viewport;
using Photino.NET;

namespace Engine.Frontend.Shell;

/// <summary>
/// First native window. It starts in launcher mode, then navigates the same webview
/// to the editor bundle when a project is opened. Reusing the message-loop-owning
/// window avoids a secondary WebView2 that paints black.
/// </summary>
public sealed class LauncherWindow : IDisposable
{
    private readonly ShellOptions _options;
    private readonly BackendBridge _bridge;
    private readonly ViewportWindowCoordinator _coordinator;
    private readonly EditorShellController _controller;
    private readonly PhotinoWindow _window;
    private IntPtr _handle;
    private int _activated;
    private bool _disposed;

    public LauncherWindow(
        ShellOptions options,
        BackendBridge bridge,
        ViewportWindowCoordinator coordinator,
        Action startViewport,
        Action onEditorClosing)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(startViewport);
        ArgumentNullException.ThrowIfNull(onEditorClosing);

        _options = options;
        _bridge = bridge;
        _coordinator = coordinator;

        PhotinoWindow window = null!;
        _controller = new EditorShellController(
            () => GetClientOrigin(window),
            startViewport,
            coordinator.ApplyPlacement,
            onEditorClosing,
            setViewportOccluded: coordinator.SetOccluded);

        _window = window = new PhotinoWindow()
            .SetTitle("Tesseract2D — Launcher")
            // The React header is the title bar: a chromeless window has no OS
            // frame, and the page reports drag/controls/resize through
            // window-control messages.
            .SetChromeless(true)
            // Silence Photino's per-message trace: Log() reads Title through a
            // blocking cross-thread Invoke on every SendWebMessage, which both
            // spams stdout and can deadlock during window teardown.
            .SetLogVerbosity(0)
            .SetUseOsDefaultLocation(false)
            .SetLocation(options.Location)
            .SetUseOsDefaultSize(false)
            .SetSize(new Size(1100, 760))
            .SetResizable(true)
            .SetDevToolsEnabled(true)
            .SetContextMenuEnabled(false)
            .RegisterWebMessageReceivedHandler(OnWebMessage)
            .RegisterWindowClosingHandler(OnWindowClosing)
            .RegisterLocationChangedHandler((_, _) => _controller.RefreshPlacement())
            .RegisterSizeChangedHandler((_, _) => OnSizeChanged())
            .RegisterMinimizedHandler((_, _) => _controller.SetMinimized(true))
            .RegisterRestoredHandler((_, _) => _controller.SetMinimized(false));

        _window.WindowCreated += (_, _) => OnWindowCreated();
    }

    public void Run()
    {
        _window.Load(_options.LauncherHtmlUri);
        _window.WaitForClose();
    }

    public void SendMessage(string message)
    {
        try
        {
            _window.SendWebMessage(message);
        }
        catch (ApplicationException)
        {
            // The webview is not ready or has already closed.
        }
    }

    /// <summary>
    /// Navigates the launcher webview to editor mode on Photino's UI thread and
    /// reshapes the window for the editor shell. Repeated calls are ignored.
    /// </summary>
    public void ActivateEditor()
    {
        if (Interlocked.Exchange(ref _activated, 1) != 0)
            return;

        _window.Invoke(() =>
        {
            _controller.Activate();
            TrySetShellHandle();
            // The launcher and editor reuse this native window; drop any custom
            // maximize/restore snapshot before applying the editor geometry.
            Win32Window.ClearFrameState(ResolveHandle());
            _window.Title = _options.Title;
            _window.MinSize = new Point(ShellOptions.EditorMinSize.Width, ShellOptions.EditorMinSize.Height);
            _window.Location = _options.Location;
            _window.Size = _options.Size;
            _window.Load(_options.EditorHtmlUri);
        });
    }

    public void Invoke(Action action) => _window.Invoke(action);

    public void Close() => _window.Close();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            _window.Close();
        }
        catch (ApplicationException)
        {
            // Already closed.
        }
    }

    private void OnWebMessage(object? sender, string message)
    {
        if (WindowControl.TryHandle(
                message,
                ResolveHandle(),
                ShellOptions.EditorMinSize.Width,
                ShellOptions.EditorMinSize.Height,
                SendMessage))
        {
            return;
        }

        if (_controller.TryHandleViewportSlot(message))
            return;

        if (_controller.TryHandleViewportOcclusion(message))
            return;

        _ = _bridge.HandleAsync(message);
    }

    private void OnWindowCreated()
    {
        try
        {
            _handle = _window.WindowHandle;
            // A chromeless top-level window is a WS_POPUP; without APPWINDOW it
            // would vanish from the taskbar and Alt+Tab while minimized.
            Win32Window.ShowInTaskbar(_handle, show: true);
            _coordinator.SetShellHandle(_handle);
        }
        catch (ApplicationException)
        {
            // The handle becomes available once the native window is created.
        }
        catch (PlatformNotSupportedException)
        {
            // Only Windows has a Win32 viewport handle.
        }
    }

    private IntPtr ResolveHandle()
    {
        if (_handle != IntPtr.Zero)
            return _handle;

        try
        {
            return _window.WindowHandle;
        }
        catch (ApplicationException)
        {
            return IntPtr.Zero;
        }
        catch (PlatformNotSupportedException)
        {
            return IntPtr.Zero;
        }
    }

    private bool OnWindowClosing(object? sender, EventArgs e)
    {
        if (_controller.IsActive)
        {
            _controller.HandleClosing();
            _coordinator.CloseViewport();
        }

        return false;
    }

    private void OnSizeChanged()
    {
        _controller.RefreshPlacement();
        try
        {
            _window.SendWebMessage("{\"type\":\"request-viewport-slot\"}");
        }
        catch (ApplicationException)
        {
            // The page or native window is not ready yet.
        }
    }

    private static Point GetClientOrigin(PhotinoWindow window)
    {
        try
        {
            return Win32Window.TryGetClientOrigin(window.WindowHandle, out var origin)
                ? origin
                : window.Location;
        }
        catch (ApplicationException)
        {
            return window.Location;
        }
        catch (PlatformNotSupportedException)
        {
            return window.Location;
        }
    }

    private void TrySetShellHandle()
    {
        try
        {
            _coordinator.SetShellHandle(_window.WindowHandle);
        }
        catch (ApplicationException)
        {
            // The handle becomes available once the native window is created.
        }
        catch (PlatformNotSupportedException)
        {
            // Only Windows has a Win32 viewport handle.
        }
    }
}
