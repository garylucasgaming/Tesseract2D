using System.Drawing;
using Engine.Frontend.Interop;
using Engine.Frontend.Viewport;
using Photino.NET;

namespace Engine.Frontend.Shell;

public sealed class PhotinoShell
{
    private readonly ShellOptions _options;
    private readonly ViewportWindowCoordinator _coordinator;
    private readonly Action<IntPtr> _onShellHandleReady;
    private readonly Action _startViewport;
    private readonly Action _onClosing;
    private readonly PhotinoWindow _window;
    private ViewportSlotMessage? _lastSlot;
    private bool _minimized;

    public PhotinoShell(
        ShellOptions options,
        ViewportWindowCoordinator coordinator,
        Action<IntPtr> onShellHandleReady,
        Action startViewport,
        Action onClosing)
    {
        _options = options;
        _coordinator = coordinator;
        _onShellHandleReady = onShellHandleReady;
        _startViewport = startViewport;
        _onClosing = onClosing;

        _window = new PhotinoWindow()
            .SetTitle(_options.Title)
            .SetUseOsDefaultLocation(false)
            .SetLocation(_options.Location)
            .SetUseOsDefaultSize(false)
            .SetSize(_options.Size)
            .SetMinSize(1024, 700)
            .SetResizable(true)
            .SetDevToolsEnabled(true)
            .SetContextMenuEnabled(false)
            .RegisterWindowCreatedHandler(OnWindowCreated)
            .RegisterWebMessageReceivedHandler(OnWebMessage)
            .RegisterLocationChangedHandler(OnLocationChanged)
            .RegisterSizeChangedHandler(OnSizeChanged)
            .RegisterMinimizedHandler((_, _) => OnMinimizedChanged(true))
            .RegisterRestoredHandler((_, _) => OnMinimizedChanged(false))
            .RegisterWindowClosingHandler(OnClosing);
    }

    public void Run()
    {
        _window.Load(_options.ShellHtmlPath);
        _window.WaitForClose();
    }

    private void OnWindowCreated(object? sender, EventArgs e)
    {
        try
        {
            var handle = _window.WindowHandle;
            _onShellHandleReady(handle);
        }
        catch (Exception exception) when (exception is ApplicationException or PlatformNotSupportedException)
        {
            Console.WriteLine($"[Frontend] Photino handle unavailable: {exception.Message}");
        }

        _startViewport();
    }

    private void OnWebMessage(object? sender, string message)
    {
        if (!ViewportSlotMessage.TryParse(message, out var slot))
            return;

        _lastSlot = slot;
        ApplySlot(slot);
    }

    private void OnLocationChanged(object? sender, Point location)
    {
        if (_lastSlot is { } slot)
            ApplySlot(slot);
    }

    private void OnSizeChanged(object? sender, Size size)
    {
        try
        {
            _window.SendWebMessage("{\"type\":\"request-viewport-slot\"}");
        }
        catch (ApplicationException)
        {
            // The page or native window is not ready yet; the webview reports its slot on load.
        }
    }

    private void OnMinimizedChanged(bool minimized)
    {
        _minimized = minimized;
        _coordinator.SetMinimized(minimized);

        if (!minimized && _lastSlot is { } slot)
            ApplySlot(slot);
    }

    private bool OnClosing(object? sender, EventArgs e)
    {
        _onClosing();
        _coordinator.CloseViewport();

        // Photino treats true as "veto close"; return false so the shell exits.
        return false;
    }

    private void ApplySlot(ViewportSlotMessage slot)
    {
        if (_minimized)
            return;

        try
        {
            var shellLocation = _window.Location;
            var clientOrigin = Win32Window.TryGetClientOrigin(_window.WindowHandle, out var origin)
                ? origin
                : shellLocation;
            var placement = ViewportPlacement.FromShellGeometry(shellLocation, clientOrigin, slot);
            _coordinator.ApplyPlacement(placement);
        }
        catch (ApplicationException)
        {
            // The native window is not initialized yet; the next web message will retry.
        }
    }
}
