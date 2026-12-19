using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Contracts for the in-app title bar that replaces the native OS frame on every
/// Photino window. Parsing is pure, and dispatch against a zero handle must be a
/// no-op that still consumes the gesture.
/// </summary>
public class WindowControlTests
{
    [Theory]
    [InlineData("drag", WindowControlAction.Drag)]
    [InlineData("minimize", WindowControlAction.Minimize)]
    [InlineData("maximize", WindowControlAction.Maximize)]
    [InlineData("close", WindowControlAction.Close)]
    [InlineData("raise", WindowControlAction.Raise)]
    [InlineData("state", WindowControlAction.QueryState)]
    public void ParsesHeaderButtonGestures(string action, WindowControlAction expected)
    {
        var json = $$"""{"type":"window-control","action":"{{action}}"}""";

        Assert.True(WindowControlMessage.TryParse(json, out var message));
        Assert.Equal(expected, message.Action);
    }

    [Fact]
    public void ParsesResizeStartEdgeMaskAndScreenPoint()
    {
        const string json = """
        {"type":"window-control","action":"resize","phase":"start","edge":"se","x":1200,"y":800}
        """;

        Assert.True(WindowControlMessage.TryParse(json, out var message));
        Assert.Equal(WindowControlAction.ResizeStart, message.Action);
        Assert.Equal(
            WindowControlMessage.EdgeRight | WindowControlMessage.EdgeBottom,
            message.Edges);
        Assert.Equal(1200, message.ScreenX);
        Assert.Equal(800, message.ScreenY);
    }

    [Theory]
    [InlineData("nw", WindowControlMessage.EdgeTop | WindowControlMessage.EdgeLeft)]
    [InlineData("ne", WindowControlMessage.EdgeTop | WindowControlMessage.EdgeRight)]
    [InlineData("sw", WindowControlMessage.EdgeBottom | WindowControlMessage.EdgeLeft)]
    [InlineData("n", WindowControlMessage.EdgeTop)]
    [InlineData("e", WindowControlMessage.EdgeRight)]
    public void ParsesEveryResizeEdge(string edge, int expected)
    {
        var json = $$"""{"type":"window-control","action":"resize","phase":"start","edge":"{{edge}}","x":0,"y":0}""";

        Assert.True(WindowControlMessage.TryParse(json, out var message));
        Assert.Equal(expected, message.Edges);
    }

    [Fact]
    public void ParsesResizeMoveAndEnd()
    {
        const string move = """
        {"type":"window-control","action":"resize","phase":"move","x":1400,"y":900}
        """;
        const string end = """
        {"type":"window-control","action":"resize","phase":"end"}
        """;

        Assert.True(WindowControlMessage.TryParse(move, out var moveMessage));
        Assert.Equal(WindowControlAction.ResizeMove, moveMessage.Action);
        Assert.Equal(1400, moveMessage.ScreenX);

        Assert.True(WindowControlMessage.TryParse(end, out var endMessage));
        Assert.Equal(WindowControlAction.ResizeEnd, endMessage.Action);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"type\":\"command\",\"action\":\"drag\"}")]
    [InlineData("{\"type\":\"window-control\"}")]
    [InlineData("{\"type\":\"window-control\",\"action\":\"fly\"}")]
    [InlineData("{\"type\":\"window-control\",\"action\":\"resize\",\"phase\":\"start\",\"x\":1,\"y\":1}")]
    [InlineData("{\"type\":\"window-control\",\"action\":\"resize\",\"phase\":\"start\",\"edge\":\"x\",\"x\":1,\"y\":1}")]
    [InlineData("{\"type\":\"window-control\",\"action\":\"resize\",\"phase\":\"move\",\"y\":1}")]
    [InlineData("{\"type\":\"window-control\",\"action\":\"resize\",\"phase\":\"wobble\",\"x\":1,\"y\":1}")]
    public void RejectsNonWindowControlPayloads(string json)
    {
        Assert.False(WindowControlMessage.TryParse(json, out _));
    }

    [Fact]
    public void DispatchConsumesGesturesButNotCommands()
    {
        Assert.True(WindowControl.TryHandle(
            """{"type":"window-control","action":"maximize"}""",
            IntPtr.Zero,
            minWidth: 100,
            minHeight: 100,
            reply: null));

        Assert.False(WindowControl.TryHandle(
            """{"type":"command","id":"tools.list","input":{}}""",
            IntPtr.Zero,
            minWidth: 100,
            minHeight: 100,
            reply: null));
    }

    [Fact]
    public void ZeroHandleStateIsNotMaximized()
    {
        Assert.Equal(
            """{"type":"window-state","maximized":false}""",
            WindowControl.StateMessage(IntPtr.Zero));
    }

    [Fact]
    public void RaiseOnZeroHandleIsConsumedAndReportsNoEffect()
    {
        // Parsing/dispatch must consume the gesture even before the native
        // handle is cached; a zero handle simply has nothing to raise.
        Assert.True(WindowControl.TryHandle(
            """{"type":"window-control","action":"raise"}""",
            IntPtr.Zero,
            minWidth: 100,
            minHeight: 100,
            reply: null));
    }

    // Shell rect 1000x800: the outer 15% strips are x <= 150 (left), x >= 850
    // (right) and y >= 680 (bottom). Mirrors dockZoneForPoint in dockLayout.js.
    [Theory]
    [InlineData(140, 400, "left")]
    [InlineData(150, 400, "left")]
    [InlineData(860, 400, "right")]
    [InlineData(999, 400, "right")]
    [InlineData(500, 680, "bottom")]
    [InlineData(500, 799, "bottom")]
    [InlineData(140, 790, "bottom")] // bottom-left corner resolves to bottom
    [InlineData(880, 690, "bottom")] // bottom-right corner resolves to bottom
    [InlineData(500, 400, null)] // viewport center floats
    [InlineData(500, 679, null)] // just above the bottom strip floats
    [InlineData(400, 400, null)]
    [InlineData(-1, 400, null)] // outside the shell rect floats
    [InlineData(1000, 400, null)]
    [InlineData(500, -1, null)]
    [InlineData(500, 800, null)]
    [InlineData(-1, -1, null)]
    public void ComputeDockEdgeAcceptsOnlyOuterStrips(int relativeX, int relativeY, string? expected)
    {
        Assert.Equal(expected, WindowControl.ComputeDockEdge(relativeX, relativeY, 1000, 800));
    }

    [Fact]
    public void ComputeDockEdgeRejectsEmptyShellRect()
    {
        Assert.Null(WindowControl.ComputeDockEdge(0, 0, 0, 800));
        Assert.Null(WindowControl.ComputeDockEdge(0, 0, 1000, 0));
    }

    [Fact]
    public void BuildDragPreviewMessageIgnoresNonMoveGestures()
    {
        // Previews only ride the move-drag move/end phases; every other
        // gesture (and a handle with no native window) must stay silent.
        Assert.Null(WindowControl.BuildDragPreviewMessage(
            """{"type":"window-control","action":"move-drag","phase":"start","x":1,"y":1}""",
            new IntPtr(1)));
        Assert.Null(WindowControl.BuildDragPreviewMessage(
            """{"type":"window-control","action":"minimize"}""",
            new IntPtr(1)));
        Assert.Null(WindowControl.BuildDragPreviewMessage(
            """{"type":"command","id":"tools.list","input":{}}""",
            new IntPtr(1)));
        Assert.Null(WindowControl.BuildDragPreviewMessage(
            """{"type":"window-control","action":"move-drag","phase":"move","x":1,"y":1}""",
            IntPtr.Zero));
    }

    [Fact]
    public void ToolSurfacesConsumeWindowGesturesAndForwardCommands()
    {
        var forwarded = new List<string>();
        var handle = new FakeToolWindowHandle("inspector", forwarded.Add, () => { });

        Assert.True(handle.HandleWindowControl(
            """{"type":"window-control","action":"minimize"}"""));
        Assert.Contains(
            """{"type":"window-control","action":"minimize"}""",
            handle.WindowControlMessages);

        Assert.False(handle.HandleWindowControl(
            """{"type":"command","id":"tools.list","input":{}}"""));
        Assert.Empty(forwarded);
        Assert.Single(handle.WindowControlMessages);
    }
}
