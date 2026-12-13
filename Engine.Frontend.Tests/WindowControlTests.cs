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
