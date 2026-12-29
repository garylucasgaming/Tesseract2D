using System.Drawing;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

public class ShellOptionsTests
{
    private static ShellOptions CreateOptions()
        => new(
            "Tesseract2D",
            new Point(0, 0),
            new Size(1, 1),
            @"D:\T2D\wwwroot\index.html");

    [Fact]
    public void LauncherHtmlUriIsAFileUriWithLauncherQuery()
    {
        var options = CreateOptions();

        Assert.Equal(
            "file:///D:/T2D/wwwroot/index.html?mode=launcher",
            options.LauncherHtmlUri.AbsoluteUri);
    }

    [Fact]
    public void EditorHtmlUriIsAFileUriWithEditorQuery()
    {
        var options = CreateOptions();

        Assert.Equal(
            "file:///D:/T2D/wwwroot/index.html?mode=editor",
            options.EditorHtmlUri.AbsoluteUri);
    }

    [Fact]
    public void EditorHtmlUriCarriesFrameServerPortAsQuery()
    {
        var options = CreateOptions() with { FrameServerPort = 49152 };

        Assert.Equal(
            "file:///D:/T2D/wwwroot/index.html?mode=editor&framePort=49152",
            options.EditorHtmlUri.AbsoluteUri);
    }

    [Fact]
    public void EditorHtmlUriOmitsFramePortWhenUnknown()
    {
        var options = CreateOptions() with { FrameServerPort = 0 };

        Assert.DoesNotContain("framePort", options.EditorHtmlUri.AbsoluteUri);
    }

    [Fact]
    public void ToolHtmlUriEscapesToolIdInQuery()
    {
        var options = CreateOptions();

        Assert.Equal(
            "file:///D:/T2D/wwwroot/index.html?mode=tool&id=a%2Fb",
            options.ToolHtmlUri("a/b").AbsoluteUri);
    }

    [Fact]
    public void EditorMinSizeAllowsParkedWindow()
    {
        Assert.Equal(new Size(300, 220), ShellOptions.EditorMinSize);
    }
}
