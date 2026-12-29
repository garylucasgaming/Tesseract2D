using System.Drawing;
using System.Text.Json;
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
    private readonly ShellWebviewGate _shellGate;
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
        Action? onReturnToLauncher = null,
        ShellWebviewGate? shellGate = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(startViewport);
        ArgumentNullException.ThrowIfNull(onEditorClosing);

        _options = options;
        _bridge = bridge;
        _coordinator = coordinator;
        _shellGate = shellGate ?? new ShellWebviewGate();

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
        // Teardown gate: a message handed to Photino while the webview is
        // closing or reloading is natively buffered and flushes inside the
        // message loop where a fault is fatal (2026-12-14 crash) — drop it.
        if (_shellGate.IsClosed)
        {
            _shellGate.LogDropped("launcher.SendMessage", message);
            return;
        }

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
            // Oversized payloads are chunked (see WebMessageFraming): a single
            // huge Photino_SendWebMessage call faults in the native bridge.
            foreach (var frame in WebMessageFraming.Frame(message))
            {
                _window.SendWebMessage(frame);
            }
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
            // The reload tears the current document down; Photino buffers
            // messages sent during that window and flushes them inside its
            // message loop where a fault is fatal (2026-12-14 crash). Close
            // the gate before Load and reopen after it returns; OnWebMessage
            // reopens again on the next handler activity. Photino.NET 4.0.16
            // exposes no load-complete handler (residual race documented in
            // ShellWebviewGate).
            _shellGate.Close();
            _window.Load(_options.EditorHtmlUri);
            _shellGate.Reopen();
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
            // See ActivateEditor: gate the webview reload so queued sends
            // cannot fault natively during the document swap.
            _shellGate.Close();
            _window.Load(_options.LauncherHtmlUri);
            _shellGate.Reopen();
            Interlocked.Exchange(ref _activated, 0);
        });
    }

    public void Close() => _window.Close();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _shellGate.Close();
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
        // A message from the webview proves the pump is alive and a page is
        // running: reopen the gate if a reload is still holding it. This is
        // the closest available load-complete signal; Photino.NET 4.0.16 has
        // no navigation-finished handler (see ShellWebviewGate).
        _shellGate.Reopen();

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

        if (TryHandleViewportServices(message))
            return;

        _ = _bridge.HandleAsync(message);
    }

    /// <summary>
    /// Handles viewport compositor/stream/input messages. These are shell-level
    /// transport controls rather than backend catalog commands.
    /// </summary>
    private bool TryHandleViewportServices(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message[0] != '{')
            return false;

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var type = typeElement.GetString();
            switch (type)
            {
                case "viewport-snapshot-request":
                {
                    _coordinator.FrameHub?.RequestSnapshot();
                    return true;
                }

                case "viewport-compositor":
                {
                    if (root.TryGetProperty("enabled", out var enabled) &&
                        enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        _coordinator.SetComposited(enabled.GetBoolean());
                    }

                    return true;
                }

                case "viewport-input":
                {
                    HandleViewportInput(root);
                    return true;
                }

                case "viewport-focus":
                {
                    // Play-mode entry focus: hand keyboard focus to the viewport
                    // child so game input flows without an extra click.
                    if (_coordinator.TryGetViewportHandle(out var viewportHandle))
                        Win32Window.Focus(viewportHandle);
                    return true;
                }

                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void HandleViewportInput(JsonElement root)
    {
        var forwarder = _coordinator.InputForwarder;
        if (forwarder is null)
            return;

        if (!root.TryGetProperty("kind", out var kindElement) ||
            kindElement.ValueKind != JsonValueKind.String)
        {
            return;
        }

        switch (kindElement.GetString())
        {
            case "mouse":
            {
                var x = ReadFloat(root, "x");
                var y = ReadFloat(root, "y");
                var buttons = ReadInt(root, "buttons");
                forwarder.SetMouse(
                    x,
                    y,
                    (buttons & 1) != 0,
                    (buttons & 2) != 0,
                    (buttons & 4) != 0);
                break;
            }
            case "wheel":
                forwarder.AddWheel(ReadInt(root, "delta"));
                break;
            case "mouse-delta":
            {
                // Pointer-lock relative movement (movementX/movementY).
                var dx = ReadFloat(root, "dx");
                var dy = ReadFloat(root, "dy");
                var buttons = ReadInt(root, "buttons");
                forwarder.AddMouseDelta(
                    dx,
                    dy,
                    (buttons & 1) != 0,
                    (buttons & 2) != 0,
                    (buttons & 4) != 0);
                break;
            }
            case "key":
            {
                var name = root.TryGetProperty("name", out var nameElement) &&
                    nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                var down = root.TryGetProperty("down", out var downElement) &&
                    downElement.ValueKind == JsonValueKind.True;
                forwarder.SetKey(name, down);
                break;
            }
            case "paste":
            {
                // Browser paste event forwarded as a text-insert payload for the
                // focused engine text field (ContentKind/MaxLength still apply).
                var text = root.TryGetProperty("text", out var textElement) &&
                    textElement.ValueKind == JsonValueKind.String
                    ? textElement.GetString()
                    : null;
                forwarder.QueueTextInput(text);
                break;
            }
            case "focus":
            {
                // Real window focus (WebView window focus/blur). Losing it clears
                // held game input and arms the engine's focus-loss guard.
                var focused = root.TryGetProperty("focused", out var focusedElement) &&
                    focusedElement.ValueKind == JsonValueKind.True;
                forwarder.SetWindowFocused(focused);
                break;
            }
            case "clear":
                forwarder.Clear();
                break;
        }
    }

    private static float ReadFloat(JsonElement root, string name)
        => root.TryGetProperty(name, out var element) &&
           element.ValueKind == JsonValueKind.Number &&
           element.TryGetDouble(out var value)
            ? (float)value
            : 0f;

    private static int ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var element) &&
           element.ValueKind == JsonValueKind.Number &&
           element.TryGetInt32(out var value)
            ? value
            : 0;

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
        // The webview is being torn down: drop every outgoing message from
        // now on. A message queued here flushes inside Photino's message
        // loop during close, where a native fault kills the process
        // (2026-12-14 crash).
        _shellGate.Close();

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
        // Route through SendMessage so the teardown gate applies: a slot
        // request queued into a closing/reloading webview faults natively.
        SendMessage("{\"type\":\"request-viewport-slot\"}");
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
