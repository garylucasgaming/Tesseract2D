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

            case WindowControlAction.MoveStart:
                Win32Window.BeginMoveDrag(window, control.ScreenX, control.ScreenY);
                break;

            case WindowControlAction.MoveMove:
                Win32Window.UpdateMoveDrag(window, control.ScreenX, control.ScreenY);
                break;

            case WindowControlAction.MoveEnd:
                Win32Window.EndMoveDrag(window);
                reply?.Invoke(DragEndMessage(window, control.ScreenX, control.ScreenY));
                break;

            case WindowControlAction.QueryState:
                reply?.Invoke(StateMessage(window));
                break;
        }
    }

    /// <summary>
    /// Dock drop-zone predicate over the shell window rect: a release docks
    /// only when the pointer is inside the outer strip of the shell window
    /// (outer 15% per axis; bottom checked first so corners resolve to bottom).
    /// Anywhere else — including the viewport center — returns null and the
    /// dragged tool window stays floating. MIRROR of dockZoneForPoint in
    /// Engine.Frontend/frontend/src/dockLayout.js: the strip ratios must stay
    /// in lockstep when editing either side (C# ↔ dockLayout.js).
    /// </summary>
    public static string? ComputeDockEdge(int relativeX, int relativeY, int shellWidth, int shellHeight)
    {
        if (shellWidth <= 0 || shellHeight <= 0 ||
            relativeX < 0 || relativeX >= shellWidth ||
            relativeY < 0 || relativeY >= shellHeight)
        {
            return null;
        }

        const double strip = 0.15; // outer 15% per axis; mirrors DOCK_ZONE_STRIP_RATIO
        var xRatio = relativeX / (double)shellWidth;
        var yRatio = relativeY / (double)shellHeight;
        if (yRatio >= 1 - strip) return "bottom";
        if (xRatio <= strip) return "left";
        if (xRatio >= 1 - strip) return "right";
        return null;
    }

    private static string DragEndMessage(IntPtr window, int screenX, int screenY)
    {
        var dockJson = "null";
        var owner = Win32Window.GetParentWindow(window);
        if (owner != IntPtr.Zero &&
            Win32Window.TryGetClientRect(owner, out var shellX, out var shellY, out var shellWidth, out var shellHeight))
        {
            var edge = ComputeDockEdge(screenX - shellX, screenY - shellY, shellWidth, shellHeight);
            if (edge is not null)
                dockJson = $"\"{edge}\"";
        }

        return $"{{\"type\":\"window-drag-end\",\"dock\":{dockJson}}}";
    }

    /// <summary>
    /// Live dock-zone preview for a floating tool window drag: while the
    /// move-drag gesture is in flight (phase move/end), the ToolWindowManager
    /// broadcasts this to every window so the editor shell can light the strip
    /// that a release would dock into. Built with the same predicate as
    /// DragEndMessage, so the preview and the drop outcome always agree.
    /// </summary>
    public static string? BuildDragPreviewMessage(string message, IntPtr toolWindow)
    {
        if (!WindowControlMessage.TryParse(message, out var control) ||
            control.Action is not (WindowControlAction.MoveMove or WindowControlAction.MoveEnd) ||
            toolWindow == IntPtr.Zero ||
            !OperatingSystem.IsWindows())
        {
            return null;
        }

        var phase = control.Action == WindowControlAction.MoveMove ? "move" : "end";
        var edgeJson = "null";
        var owner = Win32Window.GetParentWindow(toolWindow);
        if (owner != IntPtr.Zero &&
            Win32Window.TryGetClientRect(owner, out var shellX, out var shellY, out var shellWidth, out var shellHeight))
        {
            var edge = ComputeDockEdge(control.ScreenX - shellX, control.ScreenY - shellY, shellWidth, shellHeight);
            if (edge is not null)
                edgeJson = $"\"{edge}\"";
        }

        return $$"""{"type":"window-drag-preview","phase":"{{phase}}","edge":{{edgeJson}}}""";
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
