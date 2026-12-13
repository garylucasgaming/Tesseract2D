using Engine.Frontend.Interop;

namespace Engine.Frontend.Shell;

/// <summary>
/// Applies parsed <see cref="WindowControlMessage"/> gestures to a chromeless
/// native window. Shared by the launcher/editor shell and every tool window so
/// the in-app header controls behave identically.
/// </summary>
public static class WindowControl
{
    /// <summary>
    /// Consumes a web message when it is a window-control gesture. Returns false
    /// for every other message so the caller can dispatch it as a backend
    /// command. <paramref name="reply"/> receives any state acknowledgement.
    /// </summary>
    public static bool TryHandle(
        string message,
        IntPtr window,
        int minWidth,
        int minHeight,
        Action<string>? reply)
    {
        if (!WindowControlMessage.TryParse(message, out var control))
            return false;

        if (window != IntPtr.Zero && OperatingSystem.IsWindows())
        {
            Apply(control, window, minWidth, minHeight, reply);
        }
        else if (control.Action == WindowControlAction.QueryState)
        {
            // The page asks for the initial glyph state on mount; answer even
            // before the native handle has been cached.
            reply?.Invoke(StateMessage(IntPtr.Zero));
        }

        return true;
    }

    public static string StateMessage(IntPtr window)
        => Win32Window.IsMaximized(window)
            ? """{"type":"window-state","maximized":true}"""
            : """{"type":"window-state","maximized":false}""";

    private static void Apply(
        WindowControlMessage control,
        IntPtr window,
        int minWidth,
        int minHeight,
        Action<string>? reply)
    {
        switch (control.Action)
        {
            case WindowControlAction.Drag:
                Win32Window.BeginMove(window);
                // A drag out of a custom-maximized frame restores it; refresh the
                // header glyph so it does not keep showing "restore".
                reply?.Invoke(StateMessage(window));
                break;

            case WindowControlAction.Minimize:
                Win32Window.Minimize(window);
                break;

            case WindowControlAction.Maximize:
                _ = Win32Window.ToggleMaximize(window);
                reply?.Invoke(StateMessage(window));
                break;

            case WindowControlAction.Close:
                Win32Window.PostClose(window);
                break;

            case WindowControlAction.Raise:
                _ = Win32Window.Raise(window);
                break;

            case WindowControlAction.ResizeStart:
                _ = Win32Window.BeginResize(
                    window,
                    ToNativeEdges(control.Edges),
                    control.ScreenX,
                    control.ScreenY,
                    minWidth,
                    minHeight);
                reply?.Invoke(StateMessage(window));
                break;

            case WindowControlAction.ResizeMove:
                _ = Win32Window.UpdateResize(window, control.ScreenX, control.ScreenY);
                break;

            case WindowControlAction.ResizeEnd:
                Win32Window.EndResize(window);
                break;

            case WindowControlAction.QueryState:
                reply?.Invoke(StateMessage(window));
                break;
        }
    }

    private static int ToNativeEdges(int edges)
    {
        var native = 0;
        if ((edges & WindowControlMessage.EdgeLeft) != 0)
            native |= Win32Window.EdgeLeft;
        if ((edges & WindowControlMessage.EdgeRight) != 0)
            native |= Win32Window.EdgeRight;
        if ((edges & WindowControlMessage.EdgeTop) != 0)
            native |= Win32Window.EdgeTop;
        if ((edges & WindowControlMessage.EdgeBottom) != 0)
            native |= Win32Window.EdgeBottom;
        return native;
    }
}
