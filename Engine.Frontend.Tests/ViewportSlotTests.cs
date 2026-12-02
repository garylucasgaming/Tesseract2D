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

    [Fact]
    public void ClampToLeavesAPlacementThatFitsUnchanged()
    {
        var placement = new ViewportPlacement(120, 140, 800, 500);

        Assert.Equal(placement, placement.ClampTo(new Rectangle(0, 0, 1440, 900)));
    }

    [Fact]
    public void ClampToCropsAStaleSlotToTheShrunkShell()
    {
        // The slot was reported at its pre-shrink size: the viewport would keep
        // 1280x720 and paint outside an editor window that is now 800x600.
        var placement = new ViewportPlacement(100, 120, 1280, 720);

        var clamped = placement.ClampTo(new Rectangle(0, 0, 800, 600));

        Assert.Equal(new ViewportPlacement(100, 120, 700, 480), clamped);
    }

    [Fact]
    public void ClampToUsesAbsoluteShellBounds()
    {
        var placement = new ViewportPlacement(80, 60, 1280, 720);

        var clamped = placement.ClampTo(new Rectangle(80, 60, 600, 500));

        Assert.Equal(new ViewportPlacement(80, 60, 600, 500), clamped);
    }

    [Fact]
    public void ClampToIgnoresAnEmptyShell()
    {
        var placement = new ViewportPlacement(100, 120, 1280, 720);

        Assert.Equal(placement, placement.ClampTo(new Rectangle(0, 0, 0, 0)));
    }
}
