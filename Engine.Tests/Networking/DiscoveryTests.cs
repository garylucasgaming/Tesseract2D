using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Engine.Networking.Discovery;
using Xunit;

namespace Engine.Tests.Networking;

/// <summary>
/// Loopback tests for LAN discovery (Networking-Plan Phase 3): real
/// <see cref="DiscoveryBeacon"/> instances send to a real
/// <see cref="DiscoveryBrowser"/> over 127.0.0.1. Short intervals/lifetimes
/// keep the tests fast; the runner disables collection parallelism.
/// </summary>
public sealed class DiscoveryTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Browser_SeesTwoLoopbackBeacons_Dedupes_AndExpiresAfterShutdown()
    {
        var lifetime = TimeSpan.FromMilliseconds(400);
        using var browser = new DiscoveryBrowser(listenPort: 0, entryLifetime: lifetime);

        using var beaconA = new DiscoveryBeacon(
            "TestGame", "HostA", 1, 7777,
            discoveryPort: browser.ListenPort,
            interval: TimeSpan.FromMilliseconds(50),
            targetAddress: IPAddress.Loopback);
        using var beaconB = new DiscoveryBeacon(
            "TestGame", "HostB", 3, 7778,
            discoveryPort: browser.ListenPort,
            interval: TimeSpan.FromMilliseconds(50),
            targetAddress: IPAddress.Loopback);

        Assert.True(
            await WaitUntilAsync(() => browser.GetEntries().Count == 2, WaitTimeout),
            "Browser did not discover both loopback beacons.");

        var entries = browser.GetEntries();
        Assert.Equal(new[] { 7777, 7778 }, entries.Select(e => e.GamePort).OrderBy(p => p).ToArray());
        var hostA = Assert.Single(entries, e => e.GamePort == 7777);
        Assert.Equal("HostA", hostA.HostPlayerName);
        Assert.Equal(1, hostA.PlayerCount);
        Assert.Equal("TestGame", hostA.GameName);
        var hostB = Assert.Single(entries, e => e.GamePort == 7778);
        Assert.Equal("HostB", hostB.HostPlayerName);
        Assert.Equal(3, hostB.PlayerCount);
        Assert.NotEqual(hostA.Endpoint, hostB.Endpoint);
        Assert.Equal(2, entries.Select(e => e.Endpoint).Distinct().Count());

        // Repeated announces from the same beacon must refresh, not duplicate.
        await Task.Delay(TimeSpan.FromMilliseconds(250));
        Assert.Equal(2, browser.GetEntries().Count);

        beaconA.Dispose();
        beaconB.Dispose();

        Assert.True(
            await WaitUntilAsync(() => browser.GetEntries().Count == 0, WaitTimeout),
            "Entries did not expire after beacons shut down.");
    }

    [Fact]
    public async Task Browser_IgnoresForeignTraffic_AndAppliesGameFilter()
    {
        using var browser = new DiscoveryBrowser(
            listenPort: 0,
            gameFilter: "TestGame",
            entryLifetime: TimeSpan.FromMilliseconds(400));

        // Unrelated raw UDP datagram (wrong magic).
        using (var raw = new UdpClient())
        {
            byte[] garbage = { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 };
            await raw.SendAsync(garbage, garbage.Length, new IPEndPoint(IPAddress.Loopback, browser.ListenPort));
        }

        // Valid discovery packet from a different game name.
        using var otherGame = new DiscoveryBeacon(
            "OtherGame", "Stranger", 1, 9000,
            discoveryPort: browser.ListenPort,
            interval: TimeSpan.FromMilliseconds(50),
            targetAddress: IPAddress.Loopback);

        await Task.Delay(TimeSpan.FromMilliseconds(250));
        Assert.Empty(browser.GetEntries());
    }

    [Fact]
    public async Task Beacon_ExposesMutablePlayerCountAndName()
    {
        using var browser = new DiscoveryBrowser(listenPort: 0, entryLifetime: TimeSpan.FromMilliseconds(800));
        using var beacon = new DiscoveryBeacon(
            "TestGame", "Host", 1, 5555,
            discoveryPort: browser.ListenPort,
            interval: TimeSpan.FromMilliseconds(50),
            targetAddress: IPAddress.Loopback);

        Assert.True(
            await WaitUntilAsync(() => browser.GetEntries().Count == 1, WaitTimeout),
            "Browser did not discover the beacon.");
        Assert.Equal(1, browser.GetEntries()[0].PlayerCount);

        beacon.PlayerCount = 4;
        beacon.HostPlayerName = "RenamedHost";

        Assert.True(
            await WaitUntilAsync(() =>
            {
                var list = browser.GetEntries();
                return list.Count == 1 && list[0].PlayerCount == 4 && list[0].HostPlayerName == "RenamedHost";
            }, WaitTimeout),
            "Refreshed announce did not carry updated player count/name.");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (condition())
                return true;
            await Task.Delay(15);
        }

        return condition();
    }
}
