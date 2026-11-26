using System.Runtime.InteropServices;

namespace Engine.Frontend.Interop;

internal static class Win32Window
{
    private const int GWLP_HWNDPARENT = -8;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    public static bool IsWindow(IntPtr handle) => handle != IntPtr.Zero && IsWindowNative(handle);

    public static void SetOwner(IntPtr window, IntPtr owner)
    {
        if (!IsWindow(window) || !IsWindow(owner))
            return;

        _ = SetWindowLongPtr(window, GWLP_HWNDPARENT, owner);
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

    [DllImport("user32.dll", EntryPoint = "IsWindow", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowNative(IntPtr hWnd);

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
