using System.Drawing;
using System.Threading;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Interop;
using Photino.NET;

namespace Engine.Frontend.Shell;

internal sealed class PhotinoToolWindowFactory : IToolWindowFactory
{
    private readonly ShellOptions _options;
    private readonly Func<IntPtr>? _ownerHandleProvider;

    public PhotinoToolWindowFactory(ShellOptions options, Func<IntPtr>? ownerHandleProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _ownerHandleProvider = ownerHandleProvider;
    }

    public IToolWindowHandle Create(
        ToolWindowDto window,
        Action<string> onMessage,
        Action onClosing)
    {
        var closeSignal = new ManualResetEventSlim(false);
        var nativeWindow = new PhotinoWindow();
        var handle = new PhotinoToolWindowHandle(
            nativeWindow,
            closeSignal,
            window.MinWidth,
            window.MinHeight);

        nativeWindow
            .SetTitle($"{window.Title} — Tesseract2D")
            // Every window ships chromeless: the React header owns the title bar
            // and reports drag/minimize/maximize/close/resize through window-control
            // messages handled by PhotinoToolWindowHandle.
            .SetChromeless(true)
            // Photino traces every SendWebMessage/Load through Log(), which reads
            // Title via a blocking cross-thread Invoke. During window teardown
            // that Invoke can never complete and froze the whole app. Verbosity 0
            // skips the title read entirely and also silences the stdout spam.
            .SetLogVerbosity(0)
            .SetUseOsDefaultLocation(window.Geometry is null)
            .SetUseOsDefaultSize(window.Geometry is null)
            .SetResizable(true)
            .SetDevToolsEnabled(true)
            .SetContextMenuEnabled(false)
            .RegisterWebMessageReceivedHandler((_, message) => onMessage(message));

        nativeWindow.WindowCreated += (_, _) =>
        {
            // Cache the HWND once, on the creation path: later foreign-thread
            // reads must never call WindowHandle again (another blocking Invoke).
            handle.CaptureHandle();
            TrySetOwner(nativeWindow);

            // Owned tool windows stay out of the taskbar; only the shell window is
            // an app window.
            Win32Window.ShowInTaskbar(handle.NativeHandle, show: false);

            if (window.Geometry is { IsMaximized: true } maximized)
            {
                // Photino's chromeless frame cannot be OS-zoomed, so restore the
                // saved floating rectangle and expand over the monitor work area
                // through the same path the in-app maximize button uses.
                _ = Win32Window.Maximize(
                    handle.NativeHandle,
                    maximized.X,
                    maximized.Y,
                    maximized.Width,
                    maximized.Height);
            }
        };

        nativeWindow
            .RegisterWindowClosingHandler((_, _) =>
            {
                // This handler runs on Photino's shared loop thread. Geometry is
                // captured through pure Win32 reads on the cached HWND; Photino
                // property getters would block on cross-thread Invokes here and
                // deadlock the loop mid-teardown.
                handle.CaptureGeometry();
                closeSignal.Set();
                onClosing();
                return false;
            });

        if (window.MinWidth > 0 && window.MinHeight > 0)
        {
            nativeWindow.MinSize = new Point(window.MinWidth, window.MinHeight);
        }

        if (window.Geometry is { } geometry && geometry.Width > 0 && geometry.Height > 0)
        {
            nativeWindow.SetLocation(new Point(geometry.X, geometry.Y));
            nativeWindow.SetSize(new Size(geometry.Width, geometry.Height));
        }

        return handle;
    }

    private void TrySetOwner(PhotinoWindow window)
    {
        if (_ownerHandleProvider is null)
            return;

        try
        {
            var owner = _ownerHandleProvider();
            if (owner != IntPtr.Zero)
                Win32Window.SetOwner(window.WindowHandle, owner);
        }
        catch (ApplicationException)
        {
            // The tool surface can close before its handle is readable.
        }
        catch (PlatformNotSupportedException)
        {
            // Owner wiring is a Win32-only concern.
        }
    }

    private sealed class PhotinoToolWindowHandle(
        PhotinoWindow window,
        ManualResetEventSlim closeSignal,
        int minWidth,
        int minHeight) : IToolWindowHandle
    {
        // Cached once in WindowCreated. Photino's WindowHandle getter is a
        // blocking cross-thread Invoke; reading it during teardown deadlocks.
        private IntPtr _nativeHandle;

        public Point Location => window.Location;

        public Size Size => window.Size;

        public bool Maximized => Win32Window.GetIsZoomed(_nativeHandle);

        public WindowGeometryDto? CapturedGeometry { get; private set; }

        public bool IsClosed => closeSignal.IsSet;

        public IntPtr NativeHandle => _nativeHandle;

        /// <summary>Must run on the window's creation path; caches the HWND.</summary>
        public void CaptureHandle()
        {
            try
            {
                _nativeHandle = window.WindowHandle;
            }
            catch (Exception)
            {
                // A window that dies before presentation has no handle.
                _nativeHandle = IntPtr.Zero;
            }
        }

        /// <summary>
        /// Pure Win32 reads on the cached HWND. Photino property getters
        /// (Location/Size/Maximized) each block on a cross-thread Invoke, which
        /// deadlocks the shared loop when the closing handler runs during
        /// teardown.
        /// </summary>
        public void CaptureGeometry()
        {
            if (Win32Window.TryGetRestoreBounds(_nativeHandle, out var x, out var y, out var width, out var height))
            {
                CapturedGeometry = new WindowGeometryDto(
                    x,
                    y,
                    width,
                    height,
                    Win32Window.GetIsZoomed(_nativeHandle));
            }
            else
            {
                // A window already being torn down has no geometry worth saving.
                CapturedGeometry = null;
            }

            Win32Window.ClearFrameState(_nativeHandle);
        }

        public void Load(Uri uri) => window.Load(uri);

        // Photino presents a secondary WebView only after its message loop is
        // pumped once. WaitForClose returns immediately for windows that do not
        // own the shared loop, so this call is safe on the UI thread.
        public void EnsurePresented() => window.WaitForClose();

        // Photino's WaitForClose returns immediately for secondary windows that do
        // not own the shared message loop. Wait for the closing signal instead so
        // the manager does not retire a live tool before its first command arrives.
        public void WaitForClose() => closeSignal.Wait();

        public void Close() => window.Close();

        // Oversized payloads are chunked (see WebMessageFraming): a single huge
        // Photino_SendWebMessage call faults in the native bridge. Chunks are
        // enqueued in order, so the webview reassembles them deterministically.
        public void SendWebMessage(string message)
        {
            foreach (var frame in WebMessageFraming.Frame(message))
            {
                window.SendWebMessage(frame);
            }
        }

        public bool HandleWindowControl(string message)
        {
            // WindowControl already consumes the gesture and replies to a state
            // query when the native handle is not cached yet.
            return WindowControl.TryHandle(
                message,
                _nativeHandle,
                minWidth,
                minHeight,
                reply =>
                {
                    try
                    {
                        SendWebMessage(reply);
                    }
                    catch (ApplicationException)
                    {
                        // The webview can vanish between the gesture and the reply.
                    }
                });
        }
    }
}
