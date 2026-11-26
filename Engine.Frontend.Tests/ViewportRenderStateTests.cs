using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

public class ViewportRenderStateTests
{
    [Fact]
    public void PublishesBothWindowHandlesOnlyAfterEachIsAvailable()
    {
        var state = new ViewportRenderState();

        Assert.False(state.TryGetWindowHandles(out _, out _));

        state.SetShellHandle(new IntPtr(1234));
        Assert.False(state.TryGetWindowHandles(out _, out _));

        state.SetViewportHandle(new IntPtr(5678));
        Assert.True(state.TryGetWindowHandles(out var shell, out var viewport));
        Assert.Equal(new IntPtr(1234), shell);
        Assert.Equal(new IntPtr(5678), viewport);
    }

    [Fact]
    public void RemembersShutdownRequest()
    {
        var state = new ViewportRenderState();
        Assert.False(state.ShutdownRequested);

        state.RequestShutdown();

        Assert.True(state.ShutdownRequested);
    }
}
