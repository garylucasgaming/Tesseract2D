using System.Drawing;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using System.Threading;
using Engine.Frontend.Shell;

namespace Engine.Frontend.Tests;

internal sealed class FakeToolWindowFactory : IToolWindowFactory
{
    private readonly ManualResetEventSlim _created = new(false);

    public IReadOnlyList<FakeToolWindowHandle> Created => CreatedList;

    public WaitHandle CreatedSignal => _created.WaitHandle;

    private List<FakeToolWindowHandle> CreatedList { get; } = new();

    public bool InvokeClosingHandlerOnClose { get; init; } = true;

    public bool WaitForCloseReturnsImmediately { get; init; }

    public bool CloseThrows { get; init; }

    public bool CreateThrows { get; init; }

    public Action? BeforeLoad { get; init; }

    public IToolWindowHandle Create(
        ToolWindowDto window,
        Action<string> onMessage,
        Action onClosing)
    {
        if (CreateThrows)
            throw new ApplicationException("native window creation failed");

        var handle = new FakeToolWindowHandle(window.Id, onMessage, onClosing)
        {
            InvokeClosingHandlerOnClose = InvokeClosingHandlerOnClose,
            WaitForCloseReturnsImmediately = WaitForCloseReturnsImmediately,
            CloseThrows = CloseThrows,
            BeforeLoad = BeforeLoad,
        };
        CreatedList.Add(handle);
        _created.Set();
        return handle;
    }
}

internal sealed class FakeToolWindowHandle : IToolWindowHandle
{
    private readonly ManualResetEventSlim _closed = new(false);
    private readonly ManualResetEventSlim _waitStarted = new(false);
    private readonly Action<string> _onMessage;
    private readonly Action _onClosing;
    private int _loadCount;
    private int _closeCount;

    public FakeToolWindowHandle(string id, Action<string> onMessage, Action onClosing)
    {
        Id = id;
        _onMessage = onMessage;
        _onClosing = onClosing;
    }

    public bool InvokeClosingHandlerOnClose { get; init; } = true;

    public bool WaitForCloseReturnsImmediately { get; init; }

    public bool CloseThrows { get; init; }

    public bool ThrowOnGeometryRead { get; set; }

    public WindowGeometryDto? CapturedGeometry { get; set; }

    public Action? BeforeLoad { get; init; }

    public int LoadCount => Volatile.Read(ref _loadCount);

    public int CloseCount => Volatile.Read(ref _closeCount);

    public bool IsClosed => _closed.IsSet;

    public IntPtr NativeHandle => IntPtr.Zero;

    public string Id { get; }

    public Point Location => ThrowOnGeometryRead
        ? throw new InvalidOperationException("Native geometry cannot be read from the close waiter.")
        : new(11, 22);

    public Size Size => new(333, 444);

    public bool Maximized => false;

    public void CaptureGeometry()
        => CapturedGeometry = new WindowGeometryDto(Location.X, Location.Y, Size.Width, Size.Height, Maximized);

    public IReadOnlyList<string> Messages => MessageList;

    public WaitHandle WaitStartedSignal => _waitStarted.WaitHandle;

    private List<string> MessageList { get; } = new();

    public void Load(Uri uri)
    {
        Interlocked.Increment(ref _loadCount);
        BeforeLoad?.Invoke();
    }

    public void EnsurePresented()
    {
    }

    public void WaitForClose()
    {
        _waitStarted.Set();
        if (WaitForCloseReturnsImmediately)
            return;

        _closed.Wait();
    }

    public void Close()
    {
        Interlocked.Increment(ref _closeCount);
        if (_closed.IsSet)
            return;

        _closed.Set();
        if (CloseThrows)
            throw new ApplicationException("native close failed");

        if (InvokeClosingHandlerOnClose)
            _onClosing();
    }

    public void SendWebMessage(string message)
        => MessageList.Add(message);

    public IReadOnlyList<string> WindowControlMessages => WindowControlList;

    private List<string> WindowControlList { get; } = new();

    public bool HandleWindowControl(string message)
    {
        if (!WindowControlMessage.TryParse(message, out _))
            return false;

        WindowControlList.Add(message);
        return true;
    }

    public void DeliverMessage(string message)
        => _onMessage(message);
}
