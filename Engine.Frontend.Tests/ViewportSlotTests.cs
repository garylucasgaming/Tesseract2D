using System.Drawing;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

public class ViewportSlotTests
{
    [Fact]
    public void ParsesViewportSlotMessageFromWebview()
    {
        const string json = """
        {"type":"viewport-slot","x":268,"y":92,"width":812,"height":520}
        """;

        Assert.True(ViewportSlotMessage.TryParse(json, out var message));
        Assert.NotNull(message);
        Assert.Equal(268, message.X);
        Assert.Equal(92, message.Y);
        Assert.Equal(812, message.Width);
        Assert.Equal(520, message.Height);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":\"other\",\"x\":0,\"y\":0,\"width\":10,\"height\":10}")]
    [InlineData("{\"type\":\"viewport-slot\",\"x\":0,\"y\":0,\"width\":0,\"height\":10}")]
    [InlineData("{\"type\":\"viewport-slot\",\"x\":0,\"y\":0,\"width\":10,\"height\":-1}")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[1,2,3]")]
    [InlineData("\"hi\"")]
    [InlineData("123")]
    [InlineData("true")]
    public void RejectsInvalidViewportSlotMessages(string json)
    {
        Assert.False(ViewportSlotMessage.TryParse(json, out _));
    }

    [Fact]
    public void PlacementAddsShellLocationToViewportSlotOffset()
    {
        var slot = new ViewportSlotMessage(268, 92, 812, 520);
        var placement = ViewportPlacement.From(new Point(80, 40), slot);

        Assert.Equal(348, placement.X);
        Assert.Equal(132, placement.Y);
        Assert.Equal(812, placement.Width);
        Assert.Equal(520, placement.Height);
        Assert.Equal(new Rectangle(348, 132, 812, 520), placement.ToRectangle());
    }

    [Fact]
    public void PlacementUsesWebviewClientOriginNotShellOuterLocation()
    {
        var slot = new ViewportSlotMessage(278, 68, 828, 601);
        var placement = ViewportPlacement.FromShellGeometry(
            new Point(80, 60),
            new Point(88, 91),
            slot);

        Assert.Equal(366, placement.X);
        Assert.Equal(159, placement.Y);
        Assert.Equal(828, placement.Width);
        Assert.Equal(601, placement.Height);
    }
}
