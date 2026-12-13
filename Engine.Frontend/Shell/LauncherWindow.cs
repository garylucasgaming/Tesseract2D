using System.Drawing;
using Engine.Core.Utilities;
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
    /// <summary>Launcher-mode window geometry; restored when the editor returns.</summary>
    private static readonly Size LauncherSize = new(1100, 760);
    private IntPtr _handle;
    private int _activated;
    private bool _disposed;

    public LauncherWindow(
        ShellOptions options,
        BackendBridge bridge,
        ViewportWindowCoordinator coordinator,
        Action startViewport,
        Action onEditorClosing,
        Action? onReturnToLauncher = null)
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
            setViewportOccluded: coordinator.SetOccluded,
            onReturnToLauncher: onReturnToLauncher is null
                ? null
                : () =>
                {
                    onReturnToLauncher();
                    ReturnToLauncher();
                },
            restoreViewport: coordinator.RestoreViewport);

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
            .SetSize(LauncherSize)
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
            if (DiagnosticSwitches.ToolDiag
                && (message.Contains("\"name\":\"ToolClosed\"") || message.Contains("\"name\":\"ToolOpened\"")))
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Diag] launcher.SendMessage sending: {message}",
                    "frontend",
                    "diag");
            }
            _window.SendWebMessage(message);
            if (DiagnosticSwitches.ToolDiag
                && (message.Contains("\"name\":\"ToolClosed\"") || message.Contains("\"name\":\"ToolOpened\"")))
            {
                Engine.Core.Utilities.Log.Warning(
                    "[Diag] launcher.SendMessage returned",
                    "frontend",
                    "diag");
            }
        }
        catch (ApplicationException)
        {
            // The webview is not ready or has already closed.
            if (DiagnosticSwitches.ToolDiag
                && (message.Contains("\"name\":\"ToolClosed\"") || message.Contains("\"name\":\"ToolOpened\"")))
            {
                Engine.Core.Utilities.Log.Warning(
                    "[Diag] launcher.SendMessage ApplicationException (webview not ready/closed)",
                    "frontend",
                    "diag");
            }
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

    /// <summary>
    /// Navigates the shared webview back to launcher mode on Photino's UI thread
    /// and reshapes the window for the launcher shell. The frontend dispatched
    /// <c>project.close</c> before sending the native message, so the editor
    /// session is already torn down. Re-arms <see cref="ActivateEditor"/> by
    /// resetting the activation latch.
    /// </summary>
    public void ReturnToLauncher()
    {
        _window.Invoke(() =>
        {
            _controller.Deactivate();
            // The native viewport hides instead of dying: its game thread keeps
            // running (a one-shot thread that cannot be restarted) and is
            // un-hidden on the next editor activation's first slot report.
            _coordinator.CloseViewport();
            Win32Window.ClearFrameState(ResolveHandle());
            _window.Title = "Tesseract2D — Launcher";
            _window.Size = LauncherSize;
            _window.Load(_options.LauncherHtmlUri);
            Interlocked.Exchange(ref _activated, 0);
        });
    }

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

        if (_controller.TryHandleReturnToLauncher(message))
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
