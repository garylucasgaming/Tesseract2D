using System.Drawing;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Bridge;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Exit-time teardown contracts for ToolWindowManager.Shutdown: open tool
/// windows are drained through the normal close path while their surfaces still
/// answer, and windows whose lifetime was never signalled are retired through
/// the destroy fallback so the manager never holds a webview past exit.
/// </summary>
public sealed class ToolWindowManagerShutdownTests
{
    [Fact]
    public void ShutdownDrainsOpenToolWindowsThroughTheNormalClosePath()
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
        start();

        var handle = Assert.Single(factory.Created);

        manager.Shutdown(TimeSpan.FromSeconds(2));

        Assert.Equal(1, handle.CloseCount);
        Assert.False(manager.IsOpen("hierarchy"));
    }

    [Fact]
    public void ShutdownRetiresWindowsTheDrainCannotClose()
    {
        var posted = new List<Action>();
        // A close that never signals the tool lifetime (the post-pump case: the
        // Photino loop is gone, so the closing handler never runs) must still be
        // retired by the destroy fallback instead of surviving shutdown.
        var factory = new FakeToolWindowFactory { InvokeClosingHandlerOnClose = false };
        using var bridge = CreateBridge();
        var manager = new ToolWindowManager(
            new ShellOptions("Tesseract2D", new Point(0, 0), new Size(1, 1), @"D:\T2D\wwwroot\index.html"),
            bridge,
            (_, _, _) => { },
            posted.Add,
            factory);

        manager.Open(CreateWindow());
        var start = Assert.Single(posted);
        start();

        var handle = Assert.Single(factory.Created);

        manager.Shutdown(TimeSpan.FromMilliseconds(250));

        Assert.Equal(1, handle.CloseCount);
        Assert.False(manager.IsOpen("hierarchy"));
    }

    private static BackendBridge CreateBridge()
    {
        var eventBus = new EventBus();
        var catalog = new CommandCatalog();
        var dispatcher = new CommandDispatcher(
            catalog,
            eventBus,
            new DirtyState(eventBus),
            new UndoStack());
        return new BackendBridge(dispatcher, eventBus, _ => { });
    }

    private static ToolWindowDto CreateWindow()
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
            Generation = 0,
        };
}
