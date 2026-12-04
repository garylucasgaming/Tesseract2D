using System.Drawing;
using Editor.Backend.Settings;
using Editor.Backend.Tools;

namespace Engine.Frontend.Shell;

/// <summary>
/// Creates the native surface for a built-in tool window. This seam keeps
/// Photino's native window out of the lifecycle unit tests.
/// </summary>
public interface IToolWindowFactory
{
    IToolWindowHandle Create(
        ToolWindowDto window,
        Action<string> onMessage,
        Action onClosing);
}

/// <summary>
/// The native operations the tool window manager needs from a tool surface.
/// </summary>
public interface IToolWindowHandle
{
    Point Location { get; }

    Size Size { get; }

    bool Maximized { get; }

    /// <summary>
    /// Geometry captured on the native closing thread; safe to read after the
    /// window is gone because it no longer calls back into Photino.
    /// </summary>
    WindowGeometryDto? CapturedGeometry { get; }

    bool IsClosed { get; }

    /// <summary>
    /// The native Win32 handle, or IntPtr.Zero when the surface has none (fakes).
    /// Z-order work reads this without touching Photino's marshalled properties.
    /// </summary>
    IntPtr NativeHandle { get; }

    void CaptureGeometry();

    void Load(Uri uri);

    void EnsurePresented();

    void WaitForClose();

    void Close();

    void SendWebMessage(string message);

    /// <summary>
    /// Consumes an in-app window-chrome gesture (drag/minimize/maximize/close/
    /// resize) for this surface. Returns false for ordinary backend messages so
    /// the manager can dispatch them normally.
    /// </summary>
    bool HandleWindowControl(string message);
}
