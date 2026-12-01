using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

public class ToolWindowLifetimeTests
{
    [Fact]
    public async Task WaitForCloseBlocksUntilClosingIsReported()
    {
        var lifetime = new ToolWindowLifetime();
        var waiter = Task.Run(lifetime.WaitForClose);

        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(lifetime.IsClosed);
        Assert.False(waiter.IsCompleted);

        lifetime.OnClosing();

        Assert.True(lifetime.IsClosed);
        Assert.True(
            await Task.WhenAny(waiter, Task.Delay(TimeSpan.FromSeconds(5))) == waiter,
            "WaitForClose did not return after closing.");
        await waiter;
    }

    [Fact]
    public void ClosingIsIdempotent()
    {
        var lifetime = new ToolWindowLifetime();

        lifetime.OnClosing();
        lifetime.OnClosing();

        Assert.True(lifetime.IsClosed);
    }
}
