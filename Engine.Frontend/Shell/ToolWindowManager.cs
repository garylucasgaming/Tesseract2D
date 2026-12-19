using System.Threading;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Bridge;
using Engine.Frontend.Interop;

namespace Engine.Frontend.Shell;

/// <summary>
/// Owns the Photino windows for built-in and project-local tool windows. Each tool
/// gets its own webview loading the shared bundle in tool mode. Opening a tool
/// that is already present replaces its native window; the highest generation
/// wins when overlapping opens publish their events out of order. A normal
/// window close reports its final geometry and generation through the supplied callback;
/// the host decides whether that close also needs a ToolClosed event. An open
/// that fails before a window exists rolls back through the same callback (with
/// no geometry) only when it still owns the backend record. Shutdown closes
/// windows with the callback suppressed so persisted open state survives.
/// </summary>
public sealed class ToolWindowManager
{
    private readonly ShellOptions _options;
    private readonly BackendBridge _bridge;
    private readonly IToolWindowFactory _factory;
    private readonly Action<string, long, WindowGeometryDto?> _onWindowClosed;
    private readonly Action<Action> _postToUiThread;
    private readonly ShellWebviewGate _shellGate;
    // Fan-out to the launcher and every tool window (WindowBroadcaster.Broadcast);
    // used to broadcast the live dock-zone preview during floating-window drags.
    private readonly Action<string>? _broadcastAll;
    private readonly object _gate = new();
    private readonly Dictionary<string, PendingOpen> _opens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _installedGenerationById = new(StringComparer.Ordinal);
    private bool _suppressWindowClosedCallbacks;

    public ToolWindowManager(
        ShellOptions options,
        BackendBridge bridge,
        Action<string, long, WindowGeometryDto?> onWindowClosed,
        Action<Action>? postToUiThread = null,
        IToolWindowFactory? windowFactory = null,
        Func<IntPtr>? ownerHandleProvider = null,
        ShellWebviewGate? shellGate = null,
        Action<string>? broadcastAll = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(onWindowClosed);

        _options = options;
        _bridge = bridge;
        _onWindowClosed = onWindowClosed;
        _postToUiThread = postToUiThread ?? StartDedicatedThread;
        _factory = windowFactory ?? new PhotinoToolWindowFactory(options, ownerHandleProvider);
        _shellGate = shellGate ?? new ShellWebviewGate();
        _broadcastAll = broadcastAll;
    }

    public void OpenAll(IEnumerable<ToolWindowDto> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);

        foreach (var window in windows)
            Open(window);
    }

    public void Open(ToolWindowDto window)
    {
        ArgumentNullException.ThrowIfNull(window);

        PendingOpen open = new(window, new ToolWindowLifetime());
        PendingOpen? previous;
        IToolWindowHandle? previousNative;
        lock (_gate)
        {
            // Dispatch events can arrive out of order when opens overlap. The
            // backend generation is monotonic, so an older open must not replace
            // a newer native window that is already installed.
            if (_installedGenerationById.TryGetValue(window.Id, out var installedGeneration)
                && window.Generation <= installedGeneration)
            {
                if (Engine.Core.Utilities.DiagnosticSwitches.ToolDiag)
                {
                    Engine.Core.Utilities.Log.Warning(
                        $"[Diag] open ignored (stale generation): id={window.Id} incoming={window.Generation} installed={installedGeneration}",
                        "frontend",
                        "diag");
                }

                return;
            }

            _installedGenerationById[window.Id] = window.Generation;
            _opens.TryGetValue(window.Id, out previous);
            previousNative = previous?.Native;
            if (previous is not null)
            {
                previous.Cancelled = true;
                previous.Ready = false;
            }

            _opens[window.Id] = open;
        }

        if (previous is not null)
        {
            // Each open is a distinct native window generation. Retire the old
            // surface so its late close callback cannot target the replacement.
            // A native close can throw if the surface is already gone; the
            // lifetime still has to be released so its waiter can finish.
            try
            {
                CloseQuietly(previousNative);
            }
            finally
            {
                previous.Lifetime.OnClosing();
            }
        }

        if (window.IsDocked)
        {
            // Docked tools render inside the editor shell webview; no native
            // window or close waiter exists. The shell receives the ToolOpened
            // event (which carried this docked generation) and mounts the panel.
            lock (_gate)
            {
                if (open.Cancelled ||
                    !_opens.TryGetValue(window.Id, out var current) ||
                    !ReferenceEquals(current, open))
                {
                    open.Lifetime.OnClosing();
                    return;
                }

                open.Docked = true;
                open.Ready = true;
            }

            return;
        }

        // WebView2 paints only when the native window is created on the thread that
        // owns Photino's shared message loop. The waiter runs separately so that
        // closing a tool cannot block the UI thread.
        try
        {
            _postToUiThread(() => StartWindow(open));
        }
        catch (Exception)
        {
            FailOpen(open);
            return;
        }

        var waiter = new Thread(() => CompleteOnClose(open))
        {
            IsBackground = true,
            Name = $"T2D.Frontend.Tool.{window.Id}",
        };
        waiter.Start();
    }

    public void Close(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        PendingOpen? open;
        bool docked = false;
        lock (_gate)
        {
            if (!_opens.TryGetValue(id, out open))
                return;

            open.Cancelled = true;
            open.Ready = false;
            if (open.Docked)
            {
                docked = true;
                _opens.Remove(id);
            }
        }

        if (docked)
        {
            bool suppressCallback;
            lock (_gate)
                suppressCallback = _suppressWindowClosedCallbacks;

            if (!suppressCallback)
                _onWindowClosed(open.Window.Id, open.Window.Generation, null);

            open.Lifetime.OnClosing();
            return;
        }

        try
        {
            CloseQuietly(open.Native);
        }
        finally
        {
            open.Lifetime.OnClosing();
        }
    }

    public void CloseAll()
    {
        List<string> ids;
        lock (_gate)
        {
            ids = _opens.Keys.ToList();
        }

        foreach (var id in ids)
            Close(id);
    }

    public void CloseAllForShutdown()
    {
        lock (_gate)
        {
            _suppressWindowClosedCallbacks = true;
        }

        CloseAll();
    }

    /// <summary>
    /// Exit-time teardown, run after the shell's message pump has returned.
    /// Posts the normal shutdown closes first so any window that can still
    /// process them takes its regular WM_CLOSE path, waits briefly for the
    /// bookkeeping to drain, then destroys every surface still standing.
    /// Photino's shared loop is already dead at this point, so a posted
    /// WM_CLOSE is never delivered — the direct Win32 destroy on the cached
    /// HWND (legal: tool windows are created on the main thread) is what
    /// actually tears down the WebView2 surface before the process exits. The
    /// manager must never touch Photino property getters here (blocking
    /// cross-thread Invokes with no pump = guaranteed freeze).
    /// </summary>
    public void Shutdown(TimeSpan closeTimeout)
    {
        List<IToolWindowHandle> natives;
        lock (_gate)
        {
            natives = _opens.Values
                .Where(open => open.Native is not null)
                .Select(open => open.Native!)
                .ToList();
        }

        CloseAllForShutdown();

        var deadline = DateTime.UtcNow + closeTimeout;
        while (true)
        {
            lock (_gate)
            {
                if (_opens.Count == 0 || DateTime.UtcNow >= deadline)
                    break;
            }

            Thread.Sleep(20);
        }

        foreach (var native in natives)
            DestroyQuietly(native);

        // Retire whatever bookkeeping survived (destroyed windows whose closing
        // handler never ran) so waiter threads finish and nothing is held open.
        List<PendingOpen> remaining;
        lock (_gate)
        {
            remaining = _opens.Values.ToList();
        }

        foreach (var open in remaining)
        {
            bool removed;
            lock (_gate)
            {
                removed = TryRemove(open);
            }

            if (removed)
                open.Lifetime.OnClosing();
        }
    }

    /// <summary>
    /// Direct native destroy with no message pump. A no-op for surfaces with no
    /// Win32 handle (fakes, non-Windows) or windows that are already gone.
    /// </summary>
    private static void DestroyQuietly(IToolWindowHandle native)
    {
        try
        {
            if (native.NativeHandle != IntPtr.Zero && OperatingSystem.IsWindows())
                Win32Window.DestroyWindow(native.NativeHandle);
        }
        catch (Exception)
        {
            // The surface may already be gone; nothing else to tear down.
        }
    }

    public bool IsOpen(string id)
    {
        lock (_gate)
        {
            // Close marks an open as cancelled synchronously; its waiter removes
            // it from the registry a moment later. A cancelled open is no longer
            // usable, so report it as closed immediately.
            return _opens.TryGetValue(id, out var open) && !open.Cancelled;
        }
    }

    /// <summary>
    /// Lifts the native window of an already open tool above the viewport and its
    /// sibling tool windows without recreating it. Unlike tools.open (which
    /// replaces the webview and reloads the tool body), this keeps the tool's
    /// live state; it is a native z-order move only and can never put DOM
    /// content over a native window. Returns false for unknown or closed tools.
    /// </summary>
    public bool Raise(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        IToolWindowHandle? native;
        lock (_gate)
        {
            if (!_opens.TryGetValue(id, out var open) ||
                open.Cancelled ||
                open.Native is null)
            {
                return false;
            }

            native = open.Native;
        }

        try
        {
            return Win32Window.Raise(native.NativeHandle);
        }
        catch (Exception)
        {
            // A raise must never break input; the next activation refreshes Z order.
            return false;
        }
    }

    /// <summary>
    /// Keeps every open tool window above <paramref name="windowHandle"/> (the
    /// native viewport). Only the viewport itself moves: it is placed directly
    /// below the bottom-most tool in the Z order, so tool relative order and
    /// focus are untouched. A no-op when no tools are open or the handle is
    /// unknown (including a fake test surface). Safe to call from the viewport
    /// thread; SetWindowPos marshals to each window's own thread.
    /// </summary>
    public void KeepBelow(IntPtr windowHandle)
    {
        List<IntPtr> handles;
        lock (_gate)
        {
            handles = _opens.Values
                .Where(open => open.Ready && open.Native is not null)
                .Select(open => open.Native!.NativeHandle)
                .Where(handle => handle != IntPtr.Zero)
                .Distinct()
                .ToList();
        }

        if (handles.Count == 0 || windowHandle == IntPtr.Zero)
            return;

        try
        {
            // Walk down the Z chain from any tool until the next window is no
            // longer one of ours; that window is the bottom-most tool.
            var liveTools = new HashSet<IntPtr>(handles);
            var bottomTool = handles[0];
            while (true)
            {
                var next = Win32Window.GetNextWindowBelow(bottomTool);
                if (next == IntPtr.Zero || !liveTools.Contains(next))
                    break;

                bottomTool = next;
            }

            Win32Window.SetWindowPosAfter(windowHandle, bottomTool);
        }
        catch (Exception)
        {
            // A closing tool or a dead viewport handle must never break input.
        }
    }

    public void Broadcast(string message)
    {
        // Teardown gate: while the shell webview is closing or reloading, a
        // message handed to Photino is natively buffered and flushes inside
        // the message loop where a fault is fatal (2026-12-14 crash).
        if (_shellGate.IsClosed)
        {
            _shellGate.LogDropped("toolWindowManager.Broadcast", message);
            return;
        }

        List<IToolWindowHandle> windows;
        lock (_gate)
        {
            windows = _opens.Values
                .Where(open => open.Ready && open.Native is not null)
                .Select(open => open.Native!)
                .ToList();

            if (Engine.Core.Utilities.DiagnosticSwitches.ToolDiag && _opens.Count > windows.Count)
            {
                var skippedIds = string.Join(
                    ",",
                    _opens.Values
                        .Where(open => !(open.Ready && open.Native is not null))
                        .Select(open => open.Window.Id));
                Engine.Core.Utilities.Log.Warning(
                    $"[Diag] broadcast skipped {_opens.Count - windows.Count}/{_opens.Count} window(s) not ready/native: {skippedIds}",
                    "frontend",
                    "diag");
            }
        }

        foreach (var window in windows)
        {
            try
            {
                window.SendWebMessage(message);
            }
            catch (ApplicationException exception)
            {
                // The webview is not ready or has already closed.
                if (Engine.Core.Utilities.DiagnosticSwitches.ToolDiag)
                {
                    Engine.Core.Utilities.Log.Warning(
                        $"[Diag] broadcast send THREW for a tool window: {exception.Message}",
                        "frontend",
                        "diag");
                }
            }
        }
    }

    private void StartWindow(PendingOpen open)
    {
        if (!TryClaimStart(open))
            return;

        IToolWindowHandle native;
        try
        {
            native = _factory.Create(
                open.Window,
                message => OnMessage(open, message),
                () => OnNativeClosing(open));
        }
        catch (Exception)
        {
            FailOpen(open);
            return;
        }

        bool stale;
        lock (_gate)
        {
            stale = IsCancelledOrReplaced(open);
            if (!stale)
                open.Native = native;
        }

        if (stale)
        {
            CloseQuietly(native);
            return;
        }

        bool cancelledBeforeLoad;
        lock (_gate)
        {
            cancelledBeforeLoad = IsCancelledOrReplaced(open);
        }

        if (cancelledBeforeLoad)
        {
            CloseQuietly(native);
            return;
        }

        try
        {
            native.Load(_options.ToolHtmlUri(open.Window.Id));

            bool cancelledAfterLoad;
            lock (_gate)
            {
                cancelledAfterLoad = IsCancelledOrReplaced(open);
            }

            if (cancelledAfterLoad)
            {
                CloseQuietly(native);
                return;
            }

            // Photino needs one message-loop pump to present the secondary WebView,
            // but its WaitForClose returns immediately for a window that does not
            // own the shared loop. Pump here, then watch the real close off-thread;
            // the closing handler or a manager close signals the lifetime.
            native.EnsurePresented();
            _ = Task.Run(() =>
            {
                var closed = false;
                try
                {
                    native.WaitForClose();
                    closed = native.IsClosed;
                }
                catch (Exception)
                {
                    // A failed native wait must not retire a live tool.
                }

                if (closed)
                    open.Lifetime.OnClosing();
            });
        }
        catch (Exception)
        {
            FailOpen(open);
            CloseQuietly(native);
        }
    }

    private bool TryClaimStart(PendingOpen open)
    {
        lock (_gate)
        {
            return !IsCancelledOrReplaced(open);
        }
    }

    /// <summary>
    /// Native teardown has begun: drop the window from the Broadcast/KeepBelow
    /// sets immediately, before the close waiter retires it. Otherwise a dying
    /// window keeps receiving SendWebMessage calls (each a blocking cross-thread
    /// Photino Invoke) that can never complete — the 2026-12-01 freeze.
    /// </summary>
    private void OnNativeClosing(PendingOpen open)
    {
        lock (_gate)
        {
            open.Ready = false;
            open.Cancelled = true;
        }

        open.Lifetime.OnClosing();
    }

    private bool IsCancelledOrReplaced(PendingOpen open)
        => open.Cancelled ||
           !_opens.TryGetValue(open.Window.Id, out var current) ||
           !ReferenceEquals(current, open);

    private void OnMessage(PendingOpen open, string message)
    {
        IToolWindowHandle? native;
        lock (_gate)
        {
            if (IsCancelledOrReplaced(open))
            {
                if (Engine.Core.Utilities.DiagnosticSwitches.ToolDiag)
                {
                    var prefix = message.Length <= 80 ? message : message[..80];
                    Engine.Core.Utilities.Log.Warning(
                        $"[Diag] dropped message from cancelled/replaced tool window: id={open.Window.Id} generation={open.Window.Generation} message={prefix}",
                        "frontend",
                        "diag");
                }

                return;
            }

            open.Ready = true;
            native = open.Native;
        }

        // In-app window chrome (drag/minimize/maximize/close/resize/raise) is
        // handled by the surface itself; it never reaches the backend command
        // catalog.
        if (native is not null && native.HandleWindowControl(message))
        {
            // While a floating tool window is dragged, fan the live dock-zone
            // preview to every window so the editor shell can light the strip
            // a release would dock into. WindowControl builds it with the same
            // predicate as the on-release DragEndMessage, so preview and
            // outcome always agree.
            if (_broadcastAll is not null)
            {
                var preview = WindowControl.BuildDragPreviewMessage(message, native.NativeHandle);
                if (preview is not null) _broadcastAll(preview);
            }

            return;
        }

        if (!BridgeMessages.IsViewportSlotMessage(message))
            _ = _bridge.HandleAsync(message);
    }

    /// <summary>
    /// Rolls a failed native-window creation back. When the failing attempt is
    /// still the current open for its id, it notifies the backend through the
    /// same close callback as a real close (with null geometry — nothing was
    /// created) so the record and tool-strip state do not stay open forever.
    /// A cancelled or replaced attempt stays silent; the newer attempt owns the
    /// backend record.
    /// </summary>
    private void FailOpen(PendingOpen open)
    {
        bool suppressCallback;
        lock (_gate)
        {
            if (!TryRemove(open))
            {
                open.Lifetime.OnClosing();
                return;
            }

            open.Cancelled = true;
            suppressCallback = _suppressWindowClosedCallbacks;
        }

        if (!suppressCallback)
            _onWindowClosed(open.Window.Id, open.Window.Generation, null);

        open.Lifetime.OnClosing();
    }

    private void CompleteOnClose(PendingOpen open)
    {
        open.Lifetime.WaitForClose();

        IToolWindowHandle? native;
        bool suppressCallback;
        bool removed;
        lock (_gate)
        {
            removed = TryRemove(open);
            native = open.Native;
            open.Cancelled = true;
            open.Ready = false;
            suppressCallback = _suppressWindowClosedCallbacks;
        }

        // Native properties must not be read here: Photino marshals them back to
        // its UI thread, which deadlocks the close waiter. The closing handler
        // captured geometry on that thread before signalling the lifetime.
        var geometry = native?.CapturedGeometry;

        if (!removed)
        {
            // A host switch (native -> docked) already replaced the registry
            // entry with a newer generation. Still deliver the final floating
            // geometry so popping the tool back out restores its last rectangle;
            // the generation check in ToolSession rejects it if it is too stale,
            // and tools.close is rejected because the generation changed.
            if (geometry is not null && !suppressCallback)
                _onWindowClosed(open.Window.Id, open.Window.Generation, geometry);
            return;
        }

        if (!suppressCallback)
        {
            if (Engine.Core.Utilities.DiagnosticSwitches.ToolDiag)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Diag] tool-window close callback fired: id={open.Window.Id} generation={open.Window.Generation}",
                    "frontend",
                    "diag");
            }

            _onWindowClosed(open.Window.Id, open.Window.Generation, geometry);
        }
    }

    private bool TryRemove(PendingOpen open)
    {
        if (!_opens.TryGetValue(open.Window.Id, out var current) || !ReferenceEquals(current, open))
            return false;

        _opens.Remove(open.Window.Id);
        return true;
    }

    private static void CloseQuietly(IToolWindowHandle? native)
    {
        if (native is null)
            return;

        try
        {
            native.Close();
        }
        catch (ApplicationException)
        {
            // The native window may already be gone.
        }
    }

    private static void StartDedicatedThread(Action action)
    {
        var thread = new Thread(() => action())
        {
            IsBackground = true,
            Name = "T2D.Frontend.Tool.Ui",
        };
        thread.Start();
    }

    private sealed class PendingOpen(ToolWindowDto window, ToolWindowLifetime lifetime)
    {
        public ToolWindowDto Window { get; } = window;

        public ToolWindowLifetime Lifetime { get; } = lifetime;

        public bool Cancelled { get; set; }

        public bool Ready { get; set; }

        public bool Docked { get; set; }

        public IToolWindowHandle? Native { get; set; }
    }
}
