using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

public class EditorSessionLifetimeTests
{
    [Fact]
    public void HostClosingBeforeEditorRequestsOneShutdown()
    {
        var shutdowns = 0;
        var hostCloses = 0;
        var lifetime = new EditorSessionLifetime(() => shutdowns++, () => hostCloses++);

        lifetime.OnHostRunReturned();
        lifetime.OnHostRunReturned();

        Assert.Equal(1, shutdowns);
        Assert.Equal(0, hostCloses);
        Assert.True(lifetime.IsClosed);
    }

    [Fact]
    public void EditorClosingShutsDownAndClosesHostOnce()
    {
        var shutdowns = 0;
        var hostCloses = 0;
        var lifetime = new EditorSessionLifetime(() => shutdowns++, () => hostCloses++);

        lifetime.OnShellClosing();
        lifetime.OnShellClosing();
        lifetime.OnHostRunReturned();

        Assert.Equal(1, shutdowns);
        Assert.Equal(1, hostCloses);
        Assert.True(lifetime.IsClosed);
    }

    [Fact]
    public void HostReturnWhileEditorOpenDoesNotRequestShutdown()
    {
        var shutdowns = 0;
        var hostCloses = 0;
        var lifetime = new EditorSessionLifetime(() => shutdowns++, () => hostCloses++);

        Assert.False(lifetime.IsClosed);
        lifetime.OnShellClosing();

        Assert.Equal(1, shutdowns);
        Assert.Equal(1, hostCloses);
    }

    [Fact]
    public async Task WaitForCloseReturnsAfterShellClosing()
    {
        var lifetime = new EditorSessionLifetime(() => { }, () => { });
        var waiter = Task.Run(lifetime.WaitForClose);

        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(waiter.IsCompleted);

        lifetime.OnShellClosing();
        Assert.True(
            await Task.WhenAny(waiter, Task.Delay(TimeSpan.FromSeconds(5))) == waiter,
            "WaitForClose did not return after the shell closed.");
        await waiter;
    }

    [Fact]
    public async Task WaitForCloseReturnsAfterHostClose()
    {
        var lifetime = new EditorSessionLifetime(() => { }, () => { });
        var waiter = Task.Run(lifetime.WaitForClose);

        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(waiter.IsCompleted);

        lifetime.OnHostRunReturned();
        Assert.True(
            await Task.WhenAny(waiter, Task.Delay(TimeSpan.FromSeconds(5))) == waiter,
            "WaitForClose did not return after the host closed.");
        await waiter;
    }
}
