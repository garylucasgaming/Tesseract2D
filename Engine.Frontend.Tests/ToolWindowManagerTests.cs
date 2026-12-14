using System.Collections.Concurrent;
using System.Drawing;
using System.Threading;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Bridge;
using Engine.Frontend.Shell;
using Engine.Core.Utilities;
using Xunit;

namespace Engine.Frontend.Tests;

public class ToolWindowManagerTests
{
    [Fact]
    public void OpenCreatesNativeWindowOnTheUiThread()
    {
        var posted = new List<Action>();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add);

        manager.Open(CreateWindow());

        Assert.Single(posted);
    }

    [Fact]
    public void OpenClearsPendingWhenUiThreadDispatchFails()
    {
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            _ => throw new InvalidOperationException("closed"));

        manager.Open(CreateWindow());

        Assert.False(manager.IsOpen("hierarchy"));
    }

    [Fact]
    public void OpenDoesNotCreateNativeWindowWhenClosedBeforePostedStartRuns()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        var start = Assert.Single(posted);

        manager.Close("hierarchy");
        start();

        Assert.Empty(factory.Created);
        Assert.False(manager.IsOpen("hierarchy"));
    }

    [Fact]
    public async Task OpenDoesNotRegisterNativeWindowWhenClosedWhileItIsStarting()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        var start = Assert.Single(posted);
        var starting = Task.Run(start);
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var native = Assert.Single(factory.Created);
        Assert.True(native.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        manager.Close("hierarchy");

        await starting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(manager.IsOpen("hierarchy"));
        manager.Broadcast("{\"type\":\"probe\"}");
        Assert.Empty(native.Messages);
    }

    [Fact]
    public void BroadcastDropsMessagesWhileTheShellWebviewGateIsClosed()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory { WaitForCloseReturnsImmediately = true };
        var gate = new ShellWebviewGate();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory,
            shellGate: gate);

        manager.Open(CreateWindow());
        var start = Assert.Single(posted);
        start();

        var native = Assert.Single(factory.Created);
        native.DeliverMessage("""
        {"type":"command","requestId":"req-tool","id":"missing.command","input":{}}
        """);

        gate.Close();
        manager.Broadcast("{\"type\":\"probe\"}");
        Assert.Empty(native.Messages);

        gate.Reopen();
        manager.Broadcast("{\"type\":\"probe\"}");

        Assert.Contains("{\"type\":\"probe\"}", native.Messages);
    }

    [Fact]
    public void BroadcastLogsSkippedWindowsWhenToolDiagEnabled()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory);

        // The posted start action never runs, so the pending open has no native
        // window and the broadcast must skip it (and, with ToolDiag on, log it).
        manager.Open(CreateWindow());
        Assert.Single(posted);

        var previous = Environment.GetEnvironmentVariable("TESSERACT2D_TOOL_DIAG");
        var entries = new ConcurrentQueue<LogEntry>();
        void Handler(LogEntry entry) => entries.Enqueue(entry);
        Log.OnLogEntry += Handler;
        try
        {
            Environment.SetEnvironmentVariable("TESSERACT2D_TOOL_DIAG", "1");
            manager.Broadcast("{\"type\":\"probe\"}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESSERACT2D_TOOL_DIAG", previous);
            Log.OnLogEntry -= Handler;
        }

        var entry = Assert.Single(entries, logged => logged.Message.StartsWith("[Diag] broadcast skipped", StringComparison.Ordinal));
        Assert.Equal("frontend", entry.Source);
        Assert.Equal("diag", entry.Category);
        Assert.Contains("hierarchy", entry.Message);
    }

    [Fact]
    public async Task CompleteOnCloseCallbackRunsWhenNativeCloseDoesNotSignalClosingHandler()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory { InvokeClosingHandlerOnClose = false };
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (id, _, _) => closed.TrySetResult(id),
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        var start = Task.Run(Assert.Single(posted));
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var native = Assert.Single(factory.Created);
        Assert.True(native.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        native.Close();

        await start.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("hierarchy", await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(manager.IsOpen("hierarchy"));
    }

    [Fact]
    public void ToolStaysOpenAndDispatchesWhenNativeWaitReturnsImmediately()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory { WaitForCloseReturnsImmediately = true };
        var messages = new List<string>();
        using var bridge = CreateBridge(messages.Add);
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        var start = Assert.Single(posted);
        start();

        var native = Assert.Single(factory.Created);
        native.DeliverMessage("""
        {"type":"command","requestId":"req-tool","id":"missing.command","input":{}}
        """);

        Assert.True(manager.IsOpen("hierarchy"));
        Assert.True(SpinWait.SpinUntil(
            () => messages.Any(message => message.Contains("command-result", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void CloseDoesNotWaitForNativeWindowWhenCloseWinsDuringLoad()
    {
        using var loadEntered = new ManualResetEventSlim(false);
        using var releaseLoad = new ManualResetEventSlim(false);
        var factory = new FakeToolWindowFactory
        {
            BeforeLoad = () =>
            {
                loadEntered.Set();
                releaseLoad.Wait(TimeSpan.FromSeconds(5));
            },
        };
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted => Task.Run(posted),
            factory);

        manager.Open(CreateWindow());
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var native = Assert.Single(factory.Created);
        Assert.True(loadEntered.Wait(TimeSpan.FromSeconds(5)));
        manager.Close("hierarchy");
        releaseLoad.Set();

        Assert.True(SpinWait.SpinUntil(() => !manager.IsOpen("hierarchy"), TimeSpan.FromSeconds(5)));
        Assert.False(native.WaitStartedSignal.WaitOne(0));
        Assert.NotEqual(0, native.CloseCount);
    }

    [Fact]
    public void SameIdReplacementSurvivesThrowingNativeClose()
    {
        var closedGenerations = new ConcurrentQueue<long>();
        var factory = new FakeToolWindowFactory { CloseThrows = true };
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, generation, _) => closedGenerations.Enqueue(generation),
            posted => Task.Run(posted),
            factory);

        manager.Open(CreateWindow(1));
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var first = Assert.Single(factory.Created);

        manager.Open(CreateWindow(2));

        Assert.True(SpinWait.SpinUntil(() => factory.Created.Count == 2, TimeSpan.FromSeconds(5)));
        Assert.NotEqual(0, first.CloseCount);
        Assert.True(manager.IsOpen("hierarchy"));
        Assert.Empty(closedGenerations);

        manager.CloseAll();
        Assert.True(SpinWait.SpinUntil(() => closedGenerations.Contains(2), TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(1L, closedGenerations);
    }

    [Fact]
    public async Task OlderGenerationOpenDoesNotReplaceNewerNativeWindow()
    {
        var posted = new List<Action>();
        var closedGenerations = new ConcurrentQueue<long>();
        var factory = new FakeToolWindowFactory();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, generation, _) => closedGenerations.Enqueue(generation),
            posted.Add,
            factory);

        manager.Open(CreateWindow(2));
        manager.Open(CreateWindow(1));

        var start = Assert.Single(posted);
        var starting = Task.Run(start);
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var native = Assert.Single(factory.Created);
        Assert.True(native.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        manager.CloseAll();
        await starting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(SpinWait.SpinUntil(() => closedGenerations.Contains(2), TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(1L, closedGenerations);
    }

    [Fact]
    public void OpenWithSameIdReplacesTheExistingNativeWindow()
    {
        var closedGenerations = new ConcurrentQueue<long>();
        var factory = new FakeToolWindowFactory();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, generation, _) => closedGenerations.Enqueue(generation),
            posted => Task.Run(posted),
            factory);

        manager.Open(CreateWindow(1));
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var first = Assert.Single(factory.Created);
        Assert.True(first.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        manager.Open(CreateWindow(2));

        Assert.True(SpinWait.SpinUntil(() => factory.Created.Count == 2, TimeSpan.FromSeconds(5)));
        var second = factory.Created[1];
        Assert.NotEqual(0, first.CloseCount);
        Assert.True(manager.IsOpen("hierarchy"));
        Assert.Empty(closedGenerations);

        manager.CloseAll();
        Assert.True(second.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        Assert.True(SpinWait.SpinUntil(() => closedGenerations.Contains(2), TimeSpan.FromSeconds(5)));
        Assert.Contains(2L, closedGenerations);
        Assert.DoesNotContain(1L, closedGenerations);
    }

    [Fact]
    public void CloseAllForShutdownDoesNotInvokeWindowClosedCallback()
    {
        using var callbackInvoked = new ManualResetEventSlim(false);
        var factory = new FakeToolWindowFactory();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => callbackInvoked.Set(),
            posted => Task.Run(posted),
            factory);

        manager.Open(CreateWindow());
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var native = Assert.Single(factory.Created);
        Assert.True(native.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        manager.CloseAllForShutdown();

        Assert.True(SpinWait.SpinUntil(() => !manager.IsOpen("hierarchy"), TimeSpan.FromSeconds(5)));
        Assert.False(callbackInvoked.Wait(TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void FailedOpenNotifiesWindowClosedCallbackWithNullGeometry()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory { CreateThrows = true };
        var callbacks = new List<(string Id, long Generation, WindowGeometryDto? Geometry)>();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (id, generation, geometry) => callbacks.Add((id, generation, geometry)),
            posted.Add,
            factory);

        manager.Open(CreateWindow(3));
        var start = Assert.Single(posted);
        start();

        var callback = Assert.Single(callbacks);
        Assert.Equal(("hierarchy", 3L, (WindowGeometryDto?)null), callback);
        Assert.False(manager.IsOpen("hierarchy"));
    }

    [Fact]
    public void FailedOpenAfterCloseAllForShutdownDoesNotInvokeWindowClosedCallback()
    {
        var factory = new FakeToolWindowFactory { CreateThrows = true };
        var callbacks = new List<(string Id, long Generation, WindowGeometryDto? Geometry)>();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (id, generation, geometry) => callbacks.Add((id, generation, geometry)),
            action => action(),
            factory);

        manager.Open(CreateWindow(0));
        manager.CloseAllForShutdown();
        manager.Open(CreateWindow(1));

        var callback = Assert.Single(callbacks);
        Assert.Equal(("hierarchy", 0L, (WindowGeometryDto?)null), callback);
        Assert.False(manager.IsOpen("hierarchy"));
    }

    [Fact]
    public void FailedOpenThatWasAlreadyReplacedDoesNotInvokeWindowClosedCallback()
    {
        var posted = new List<Action>();
        var callbacks = new List<(string Id, long Generation, WindowGeometryDto? Geometry)>();
        using var bridge = CreateBridge();
        ToolWindowManager? manager = null;
        var factory = new FakeToolWindowFactory
        {
            BeforeLoad = () =>
            {
                manager!.Open(CreateWindow(1));
                throw new InvalidOperationException("load failed");
            },
        };
        manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (id, generation, geometry) => callbacks.Add((id, generation, geometry)),
            posted.Add,
            factory);

        manager.Open(CreateWindow(0));
        Assert.Single(posted);
        posted[0]();
        Assert.Equal(2, posted.Count);

        // The failing generation 0 attempt was replaced while it was starting;
        // only the replacement (generation 1, still pending) owns the record.
        Assert.Empty(callbacks);
        Assert.True(manager.IsOpen("hierarchy"));

        manager.Close("hierarchy");
    }

    [Fact]
    public async Task NativeCloseCallbackReportsCapturedGeometryWithoutReadingNativePropertiesOffThread()
    {
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory();
        var reported = new TaskCompletionSource<WindowGeometryDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, geometry) => reported.TrySetResult(geometry),
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        var start = Task.Run(Assert.Single(posted));
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));
        var native = Assert.Single(factory.Created);
        Assert.True(native.WaitStartedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        var expected = new WindowGeometryDto(7, 9, 321, 654, IsMaximized: true);
        native.CapturedGeometry = expected;
        native.ThrowOnGeometryRead = true;
        native.Close();

        await start.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expected, await reported.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void RaiseUnknownOrBlankToolIdReportsFalse()
    {
        var posted = new List<Action>();
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add);

        Assert.False(manager.Raise("hierarchy"));
        Assert.False(manager.Raise("  "));
    }

    [Fact]
    public void RaiseOnOpenToolWithFakeSurfaceIsANoThrowNoOp()
    {
        // Fake surfaces own no real HWND, so the raise reports no native effect;
        // the contract is that a raise of a live open never throws or retires it.
        var posted = new List<Action>();
        var factory = new FakeToolWindowFactory { WaitForCloseReturnsImmediately = true };
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        Assert.Single(posted);
        posted[0].Invoke();
        Assert.True(factory.CreatedSignal.WaitOne(TimeSpan.FromSeconds(5)));

        Assert.False(manager.Raise("hierarchy"));
        Assert.True(manager.IsOpen("hierarchy"));
    }

    private static BackendBridge CreateBridge(Action<string>? sendToWeb = null)
    {
        var eventBus = new EventBus();
        var catalog = new CommandCatalog();
        var dispatcher = new CommandDispatcher(
            catalog,
            eventBus,
            new DirtyState(eventBus),
            new UndoStack());
        return new BackendBridge(dispatcher, eventBus, sendToWeb ?? (_ => { }));
    }

    private static ToolWindowDto CreateWindow()
        => CreateWindow(0);

    private static ToolWindowDto CreateWindow(long generation)
        => new(
            "hierarchy",
            "Hierarchy",
            "declarative",
            "left",
            null,
            true,
            null,
            Array.Empty<ToolViewDto>())
        {
            Generation = generation,
        };
}
