using System.Runtime.InteropServices;

namespace Engine.Frontend.Interop;

internal static class Win32Window
{
    private const int GWLP_HWNDPARENT = -8;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int GW_HWNDNEXT = 2;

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
        => IsWindow(window) && IsZoomedNative(window);

    [DllImport("user32.dll", EntryPoint = "IsWindow", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowNative(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "IsZoomed", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomedNative(IntPtr hWnd);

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
}
