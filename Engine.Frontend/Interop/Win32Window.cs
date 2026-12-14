using System.Runtime.InteropServices;

namespace Engine.Frontend.Interop;

internal static class Win32Window
{
    private const int GWLP_HWNDPARENT = -8;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int SW_MINIMIZE = 6;
    private const int GW_HWNDNEXT = 2;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WM_CLOSE = 0x0010;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public const int HTCAPTION = 2;

    /// <summary>Resize-edge flags: left/right/top/bottom, combined for corners.</summary>
    public const int EdgeLeft = 1;
    public const int EdgeRight = 2;
    public const int EdgeTop = 4;
    public const int EdgeBottom = 8;
    public const int EdgeAll = EdgeLeft | EdgeRight | EdgeTop | EdgeBottom;

    private static readonly object FrameGate = new();
    private static readonly Dictionary<IntPtr, WindowBounds> MaximizedRestore = new();
    private static readonly Dictionary<IntPtr, ResizeSession> ResizeSessions = new();

    public static bool IsWindow(IntPtr handle) => handle != IntPtr.Zero && IsWindowNative(handle);

    public static void SetOwner(IntPtr window, IntPtr owner)
    {
        if (!IsWindow(window) || !IsWindow(owner))
            return;

        _ = SetWindowLongPtr(window, GWLP_HWNDPARENT, owner);
    }

    /// <summary>
    /// Returns the window immediately below <paramref name="window"/> in the Z
    /// order, or IntPtr.Zero when there is none.
    /// </summary>
    public static IntPtr GetNextWindowBelow(IntPtr window)
    {
        if (!IsWindow(window))
            return IntPtr.Zero;

        return GetWindowNative(window, GW_HWNDNEXT);
    }

    /// <summary>
    /// Moves <paramref name="window"/> to sit directly below
    /// <paramref name="insertAfter"/> in the Z order without moving, resizing, or
    /// activating anything. Used to keep the viewport under the tool windows.
    /// </summary>
    public static bool SetWindowPosAfter(IntPtr window, IntPtr insertAfter)
    {
        if (!IsWindow(window) || insertAfter == IntPtr.Zero)
            return false;

        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOACTIVATE = 0x0010;

        return SetWindowPos(window, insertAfter, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Raises the window to the top of its Z band without moving or resizing it,
    /// letting it activate so it also gains keyboard focus. Used to lift an
    /// already open tool window above the viewport and its sibling tool windows;
    /// it cannot put DOM content over a native window.
    /// </summary>
    public static bool Raise(IntPtr window)
    {
        if (!IsWindow(window))
            return false;

        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;

        // HWND_TOP is the constant 0.
        return SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE);
    }

    public static bool MoveTo(IntPtr window, int x, int y, int width, int height)
    {
        if (!IsWindow(window))
            return false;

        return MoveWindow(window, x, y, width, height, true);
    }

    /// <summary>
    /// Places the window so its client area exactly covers the requested screen rectangle.
    /// SDL/Win32 chrome sizes are measured from the live window rather than assumed.
    /// </summary>
    public static bool MoveClientTo(IntPtr window, int clientX, int clientY, int clientWidth, int clientHeight)
    {
        if (!IsWindow(window) ||
            !GetWindowRect(window, out var outer) ||
            !GetClientRect(window, out var client))
        {
            return false;
        }

        var clientOrigin = new Point { X = 0, Y = 0 };
        if (!ClientToScreen(window, ref clientOrigin))
            return false;

        var outerWidth = outer.Right - outer.Left;
        var outerHeight = outer.Bottom - outer.Top;
        var left = clientOrigin.X - outer.Left;
        var top = clientOrigin.Y - outer.Top;
        var right = outerWidth - left - (client.Right - client.Left);
        var bottom = outerHeight - top - (client.Bottom - client.Top);

        return MoveWindow(
            window,
            clientX - left,
            clientY - top,
            clientWidth + left + right,
            clientHeight + top + bottom,
            true);
    }

    /// <summary>
    /// Reads the window's client rectangle in screen coordinates (origin plus
    /// size). The viewport is an owned top-level window, so this is the shell
    /// rectangle it must never paint outside of.
    /// </summary>
    public static bool TryGetClientRect(IntPtr window, out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        if (!IsWindow(window) || !GetClientRect(window, out var client))
            return false;

        var origin = new Point();
        if (!ClientToScreen(window, ref origin))
            return false;

        x = origin.X;
        y = origin.Y;
        width = Math.Max(0, client.Right - client.Left);
        height = Math.Max(0, client.Bottom - client.Top);
        return width > 0 && height > 0;
    }

    internal static bool TryGetClientOrigin(IntPtr window, out System.Drawing.Point origin)
    {
        var nativeOrigin = new Point();
        if (!IsWindow(window) || !ClientToScreen(window, ref nativeOrigin))
        {
            origin = default;
            return false;
        }

        origin = new System.Drawing.Point(nativeOrigin.X, nativeOrigin.Y);
        return true;
    }

    public static void Show(IntPtr window)
    {
        if (IsWindow(window))
            _ = ShowWindow(window, SW_SHOW);
    }

    public static void Hide(IntPtr window)
    {
        if (IsWindow(window))
            _ = ShowWindow(window, SW_HIDE);
    }

    /// <summary>
    /// Hands the pointer to the native window move loop. The webview owns mouse
    /// capture for a chromeless window, so the in-app drag surface reports a
    /// pointer-down and this turns it into the standard HTCAPTION drag.
    /// </summary>
    public static void BeginMove(IntPtr window)
    {
        if (!IsWindow(window))
            return;

        // A custom-maximized window must drop back to its floating bounds before
        // the OS move loop takes over, mirroring a native title-bar drag.
        RestoreIfMaximized(window);

        // WebView2 158.0.4370.61 fail-fasts (0xC000041D user-callback exception)
        // when the modal move loop starts re-entrantly inside a WebView2
        // web-message callback. Post instead of SendMessage so the drag begins
        // from the next normal pump iteration, outside the WebView2 callback.
        _ = ReleaseCapture();
        _ = PostMessage(window, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
    }

    public static void Minimize(IntPtr window)
    {
        if (IsWindow(window))
            _ = ShowWindow(window, SW_MINIMIZE);
    }

    /// <summary>
    /// Toggles a self-managed maximize. Photino's chromeless frame has no
    /// WS_MAXIMIZEBOX, so the OS zoom path is unreliable; this snapshots the
    /// floating bounds and covers the monitor work area instead. Returns the new
    /// maximized state.
    /// </summary>
    public static bool ToggleMaximize(IntPtr window)
    {
        if (!IsWindow(window))
            return false;

        lock (FrameGate)
        {
            if (MaximizedRestore.Remove(window, out var restore))
            {
                MoveWindow(window, restore.X, restore.Y, restore.Width, restore.Height, true);
                return false;
            }

            if (!TryGetWindowRect(window, out var x, out var y, out var width, out var height) ||
                !TryGetWorkArea(window, out var work))
            {
                return false;
            }

            MaximizedRestore[window] = new WindowBounds(x, y, width, height);
            MoveWindow(window, work.X, work.Y, work.Width, work.Height, true);
            return true;
        }
    }

    public static bool IsMaximized(IntPtr window)
    {
        lock (FrameGate)
            return MaximizedRestore.ContainsKey(window);
    }

    /// <summary>
    /// Maximizes with an explicit floating restore rectangle. Used when reopening
    /// a tool that was saved maximized, where the current native bounds are still
    /// the floating ones.
    /// </summary>
    public static bool Maximize(IntPtr window, int restoreX, int restoreY, int restoreWidth, int restoreHeight)
    {
        if (!IsWindow(window) || !TryGetWorkArea(window, out var work))
            return false;

        lock (FrameGate)
        {
            MaximizedRestore[window] = new WindowBounds(restoreX, restoreY, restoreWidth, restoreHeight);
            return MoveWindow(window, work.X, work.Y, work.Width, work.Height, true);
        }
    }

    /// <summary>
    /// Returns the floating bounds when the window is maximized, otherwise its
    /// live outer rectangle. Closing a maximized window must persist the restore
    /// rectangle so reopening it does not bake in full-screen dimensions.
    /// </summary>
    public static bool TryGetRestoreBounds(IntPtr window, out int x, out int y, out int width, out int height)
    {
        lock (FrameGate)
        {
            if (MaximizedRestore.TryGetValue(window, out var restore))
            {
                x = restore.X;
                y = restore.Y;
                width = restore.Width;
                height = restore.Height;
                return width > 0 && height > 0;
            }
        }

        return TryGetWindowRect(window, out x, out y, out width, out height);
    }

    private static void RestoreIfMaximized(IntPtr window)
    {
        lock (FrameGate)
        {
            if (MaximizedRestore.Remove(window, out var restore))
                MoveWindow(window, restore.X, restore.Y, restore.Width, restore.Height, true);
        }
    }

    /// <summary>
    /// Starts an absolute-coordinate resize. The webview reports screen-space
    /// pointer coordinates for every pointermove, so the native side only has to
    /// translate the delta from the captured start rectangle. Edge is a mask of
    /// <see cref="EdgeLeft"/>, <see cref="EdgeRight"/>, <see cref="EdgeTop"/> and
    /// <see cref="EdgeBottom"/>.
    /// </summary>
    public static bool BeginResize(IntPtr window, int edges, int screenX, int screenY, int minWidth, int minHeight)
    {
        if (!IsWindow(window) || (edges & EdgeAll) == 0)
            return false;

        lock (FrameGate)
        {
            // A custom-maximized window has no floating rectangle to resize from.
            // Drop it back to the saved bounds and let the next gesture resize;
            // starting a session from the full work area would otherwise bake in
            // monitor-sized dimensions.
            if (MaximizedRestore.Remove(window, out var restore))
            {
                ResizeSessions.Remove(window);
                MoveWindow(window, restore.X, restore.Y, restore.Width, restore.Height, true);
                return true;
            }
        }

        if (!TryGetWindowRect(window, out var x, out var y, out var width, out var height))
            return false;

        lock (FrameGate)
        {
            ResizeSessions[window] = new ResizeSession(
                edges,
                new WindowBounds(x, y, width, height),
                screenX,
                screenY,
                Math.Max(1, minWidth),
                Math.Max(1, minHeight));
        }

        return true;
    }

    /// <summary>Applies the running resize to the supplied pointer position.</summary>
    public static bool UpdateResize(IntPtr window, int screenX, int screenY)
    {
        if (!IsWindow(window))
            return false;

        ResizeSession? session;
        lock (FrameGate)
        {
            if (!ResizeSessions.TryGetValue(window, out session))
                return false;
        }

        if (session is null)
            return false;

        var dx = screenX - session.PointerX;
        var dy = screenY - session.PointerY;
        var left = session.Start.X;
        var top = session.Start.Y;
        var right = session.Start.X + session.Start.Width;
        var bottom = session.Start.Y + session.Start.Height;

        if ((session.Edges & EdgeLeft) != 0)
            left = Math.Min(left + dx, right - session.MinWidth);
        if ((session.Edges & EdgeRight) != 0)
            right = Math.Max(right + dx, left + session.MinWidth);
        if ((session.Edges & EdgeTop) != 0)
            top = Math.Min(top + dy, bottom - session.MinHeight);
        if ((session.Edges & EdgeBottom) != 0)
            bottom = Math.Max(bottom + dy, top + session.MinHeight);

        return MoveWindow(window, left, top, Math.Max(1, right - left), Math.Max(1, bottom - top), true);
    }

    public static void EndResize(IntPtr window)
    {
        lock (FrameGate)
            ResizeSessions.Remove(window);
    }

    /// <summary>
    /// Drops the per-window frame state once geometry has been captured during
    /// teardown, so a recycled HWND cannot inherit a stale maximize/restore rect.
    /// </summary>
    public static void ClearFrameState(IntPtr window)
    {
        lock (FrameGate)
        {
            MaximizedRestore.Remove(window);
            ResizeSessions.Remove(window);
        }
    }

    /// <summary>
    /// A chromeless top-level window is a WS_POPUP, which otherwise has no
    /// taskbar button. Marking it as an app window keeps minimize/restore
    /// reachable from the shell taskbar.
    /// </summary>
    public static void ShowInTaskbar(IntPtr window, bool show)
    {
        if (!IsWindow(window))
            return;

        var style = GetWindowLongPtr(window, GWL_EXSTYLE).ToInt64();
        var updated = show
            ? (style | WS_EX_APPWINDOW) & ~WS_EX_TOOLWINDOW
            : (style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;

        if (updated != style)
            _ = SetWindowLongPtr(window, GWL_EXSTYLE, new IntPtr(updated));
    }

    /// <summary>
    /// Asks the window to close through its normal WM_CLOSE path so Photino's
    /// closing handlers still capture geometry and publish the close event.
    /// </summary>
    public static void PostClose(IntPtr window)
    {
        if (IsWindow(window))
            _ = PostMessage(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>
    /// Destroys a window directly, synchronously, with no message pump. Used at
    /// editor exit for tool windows whose Photino loop is already gone and can
    /// no longer deliver a posted WM_CLOSE; destroying the HWND tears down its
    /// WebView2 child surface with it. Returns false for an unknown handle.
    /// </summary>
    public static bool DestroyWindow(IntPtr window)
    {
        if (!IsWindow(window))
            return false;

        return DestroyWindowImpl(window);
    }

    [DllImport("user32.dll", EntryPoint = "DestroyWindow", SetLastError = true)]
    private static extern bool DestroyWindowImpl(IntPtr hWnd);

    /// <summary>
    /// Reads the outer window rectangle (position + size) with a pure P/Invoke —
    /// no cross-thread Photino Invoke, safe during teardown.
    /// </summary>
    public static bool TryGetWindowRect(IntPtr window, out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        if (!IsWindow(window) || !GetWindowRect(window, out var rect))
            return false;

        x = rect.Left;
        y = rect.Top;
        width = rect.Right - rect.Left;
        height = rect.Bottom - rect.Top;
        return width > 0 && height > 0;
    }

    /// <summary>Whether the window is maximized (pure P/Invoke, teardown-safe).</summary>
    public static bool GetIsZoomed(IntPtr window)
        => IsWindow(window) && (IsZoomedNative(window) || IsMaximized(window));

    private static bool TryGetWorkArea(IntPtr window, out WindowBounds bounds)
    {
        bounds = default;
        var monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return false;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
            return false;

        bounds = new WindowBounds(
            info.Work.Left,
            info.Work.Top,
            info.Work.Right - info.Work.Left,
            info.Work.Bottom - info.Work.Top);

        return bounds.Width > 0 && bounds.Height > 0;
    }

    [DllImport("user32.dll", EntryPoint = "IsWindow", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowNative(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "IsZoomed", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomedNative(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW", SetLastError = true)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "GetWindow", SetLastError = true)]
    private static extern IntPtr GetWindowNative(IntPtr hWnd, int nCmd);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int width, int height, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private readonly record struct WindowBounds(int X, int Y, int Width, int Height);

    private sealed record ResizeSession(
        int Edges,
        WindowBounds Start,
        int PointerX,
        int PointerY,
        int MinWidth,
        int MinHeight);
}
