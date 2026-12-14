using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

public class WindowBroadcasterTests
{
    [Fact]
    public void BroadcastSendsTheSameMessageToAllRegisteredTargets()
    {
        var calls = new List<string>();
        var broadcaster = new WindowBroadcaster();
        broadcaster.SetLauncher(message => calls.Add($"launcher:{message}"));
        broadcaster.SetTools(message => calls.Add($"tools:{message}"));

        broadcaster.Broadcast("ProjectOpened");

        Assert.Equal(
            new[] { "launcher:ProjectOpened", "tools:ProjectOpened" },
            calls);
    }

    [Fact]
    public void ClearedLauncherIsNotSentFutureBroadcasts()
    {
        var calls = new List<string>();
        var broadcaster = new WindowBroadcaster();
        broadcaster.SetLauncher(_ => calls.Add("launcher"));
        broadcaster.SetTools(_ => calls.Add("tools"));

        broadcaster.SetLauncher(null);
        broadcaster.Broadcast("ProjectOpened");

        Assert.Equal(new[] { "tools" }, calls);
    }

    [Fact]
    public void BroadcastDropsMessagesWhileTheShellWebviewGateIsClosed()
    {
        var gate = new ShellWebviewGate();
        var calls = new List<string>();
        var broadcaster = new WindowBroadcaster(gate);
        broadcaster.SetLauncher(message => calls.Add($"launcher:{message}"));
        broadcaster.SetTools(message => calls.Add($"tools:{message}"));

        gate.Close();
        broadcaster.Broadcast("ProjectOpened");
        Assert.Empty(calls);

        gate.Reopen();
        broadcaster.Broadcast("ProjectOpened");

        Assert.Equal(
            new[] { "launcher:ProjectOpened", "tools:ProjectOpened" },
            calls);
    }

    [Fact]
    public async Task RegistrationDoesNotBlockWhileATargetSendIsInProgress()
    {
        using var sendEntered = new ManualResetEventSlim(false);
        using var releaseSend = new ManualResetEventSlim(false);
        var broadcaster = new WindowBroadcaster();
        broadcaster.SetLauncher(_ =>
        {
            sendEntered.Set();
            releaseSend.Wait(TimeSpan.FromSeconds(5));
        });

        var broadcast = Task.Run(() => broadcaster.Broadcast("ProjectOpened"));
        Assert.True(sendEntered.Wait(TimeSpan.FromSeconds(5)), "The launcher send never started.");

        var registerTools = Task.Run(() => broadcaster.SetTools(_ => { }));
        Assert.True(
            await Task.WhenAny(registerTools, Task.Delay(TimeSpan.FromSeconds(5))) == registerTools,
            "SetTools blocked while a broadcast was sending to the launcher.");
        await registerTools;

        releaseSend.Set();
        Assert.True(
            await Task.WhenAny(broadcast, Task.Delay(TimeSpan.FromSeconds(5))) == broadcast,
            "Broadcast did not finish after the send was released.");
        await broadcast;
    }
}
