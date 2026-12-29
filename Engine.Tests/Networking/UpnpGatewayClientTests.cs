using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Engine.Networking.Upnp;
using Xunit;

namespace Engine.Tests.Networking;

/// <summary>
/// Phase 1 UPnP/IGD client tests against <see cref="FakeIgGateway"/>: loopback
/// SSDP responder + raw loopback HTTP/SOAP server. No external network access
/// and every call is bounded by short timeouts/cancellation tokens.
/// </summary>
public sealed class UpnpGatewayClientTests
{
    [Theory]
    [InlineData(IgSoap.WanPppConnectionService)]
    [InlineData(IgSoap.WanIpConnectionService)]
    public async Task DiscoverResolvesWanServiceControlUrl(string serviceType)
    {
        using var fake = new FakeIgGateway(serviceType);
        using var client = CreateClient(fake);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var gateways = await client.Discover(cts.Token);

        var gateway = Assert.Single(gateways);
        Assert.Equal(serviceType, gateway.ServiceType);
        Assert.Equal(fake.ControlUri, gateway.ControlUri);
        Assert.Equal(fake.DescriptionUri, gateway.DescriptionUri);
        Assert.Equal("Fake IGD", gateway.FriendlyName);
        Assert.Equal("uuid:fake-igd-0001", gateway.Udn);
        Assert.Equal(gateway, client.ActiveGateway);
        Assert.True(fake.SsdpRequestCount >= 1);
        Assert.True(fake.DescriptionRequestCount >= 1);
    }

    [Fact]
    public async Task ExternalIpAddGetInfoDeleteRoundTrip()
    {
        using var fake = new FakeIgGateway { ExternalIpAddress = "198.51.100.7" };
        using var client = CreateClient(fake);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        const int Port = 27015;

        Assert.Equal("198.51.100.7", await client.GetExternalIPAddress(cts.Token));
        Assert.True(fake.GetExternalIpRequestCount >= 1);

        Assert.True(await client.AddUdpMapping(Port, 120, cts.Token));
        Assert.True(fake.HasMapping(Port));
        var mapping = fake.GetMapping(Port);
        Assert.NotNull(mapping);
        Assert.Equal(Port, mapping!.ExternalPort);
        Assert.Equal("UDP", mapping.Protocol);
        Assert.Equal(Port, mapping.InternalPort);
        Assert.Equal("127.0.0.1", mapping.InternalClient);
        Assert.Equal(120, mapping.LeaseSeconds);
        Assert.Equal(UpnpGatewayClient.DefaultMappingDescription, mapping.Description);

        var info = await client.TryGetMappingInfo(Port, cts.Token);
        Assert.NotNull(info);
        Assert.Equal(Port, info!.ExternalPort);
        Assert.Equal("UDP", info.Protocol);
        Assert.Equal(Port, info.InternalPort);
        Assert.Equal("127.0.0.1", info.InternalClient);
        Assert.True(info.Enabled);
        Assert.Equal(120, info.LeaseDurationSeconds);

        Assert.True(await client.DeleteUdpMapping(Port, cts.Token));
        Assert.False(fake.HasMapping(Port));
        Assert.Null(await client.TryGetMappingInfo(Port, cts.Token));
        // Deleting an already-absent mapping is an idempotent success (714).
        Assert.True(await client.DeleteUdpMapping(Port, cts.Token));
    }

    [Fact]
    public async Task MappingsForOtherPortsAreNeverTouched()
    {
        using var fake = new FakeIgGateway();
        fake.SeedMapping(27016, "UDP", 27016, "192.168.1.50", "other-app", 900);
        using var client = CreateClient(fake);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Assert.True(await client.AddUdpMapping(27015, 60, cts.Token));
        Assert.True(fake.HasMapping(27015));
        var other = fake.GetMapping(27016);
        Assert.NotNull(other);
        Assert.Equal(27016, other!.InternalPort);
        Assert.Equal("192.168.1.50", other.InternalClient);
        Assert.Equal("other-app", other.Description);
        Assert.Equal(900, other.LeaseSeconds);

        var queriedOther = await client.TryGetMappingInfo(27016, cts.Token);
        Assert.NotNull(queriedOther);
        Assert.Equal(27016, queriedOther!.InternalPort);
        Assert.Equal("192.168.1.50", queriedOther.InternalClient);
        Assert.Null(await client.TryGetMappingInfo(27017, cts.Token));

        Assert.True(await client.DeleteUdpMapping(27015, cts.Token));
        Assert.False(fake.HasMapping(27015));
        Assert.True(fake.HasMapping(27016));
        Assert.Equal("other-app", fake.GetMapping(27016)!.Description);
        Assert.Single(fake.SnapshotMappings());
    }

    [Fact]
    public async Task AddMappingRefusedReturnsFalseWithSoapError()
    {
        using var fake = new FakeIgGateway { FailAddMapping = true };
        using var client = CreateClient(fake);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Assert.True(await client.Discover(cts.Token) is { Count: > 0 });
        Assert.False(await client.AddUdpMapping(27015, 60, cts.Token));
        Assert.False(fake.HasMapping(27015));
        var soapError = Assert.IsType<UpnpSoapException>(client.LastError);
        Assert.Equal(718, soapError.ErrorCode);
    }

    [Fact]
    public async Task DiscoverTimesOutQuicklyWithoutResponder()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var silentPort = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
        var discovery = new SsdpDiscovery(
            TimeSpan.FromMilliseconds(250),
            new IPEndPoint(IPAddress.Loopback, silentPort));
        using var client = new UpnpGatewayClient(discovery);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var sw = Stopwatch.StartNew();
        var gateways = await client.Discover(cts.Token);
        sw.Stop();

        Assert.Empty(gateways);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Discovery took {sw.Elapsed}.");
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(150), $"Discovery returned too fast: {sw.Elapsed}.");
    }

    [Fact]
    public async Task OperationsWithoutGatewayReturnFalseOrNullWithoutThrowing()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var silentPort = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
        var discovery = new SsdpDiscovery(
            TimeSpan.FromMilliseconds(150),
            new IPEndPoint(IPAddress.Loopback, silentPort));
        using var client = new UpnpGatewayClient(discovery, requestTimeout: TimeSpan.FromSeconds(1));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Empty(await client.Discover(cts.Token));
        Assert.Null(await client.GetExternalIPAddress(cts.Token));
        Assert.False(await client.AddUdpMapping(27015, 60, cts.Token));
        Assert.False(await client.DeleteUdpMapping(27015, cts.Token));
        Assert.Null(await client.TryGetMappingInfo(27015, cts.Token));
    }

    [Fact]
    public async Task DiscoverHonorsCancellationBeforeTimeout()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var silentPort = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
        var discovery = new SsdpDiscovery(
            TimeSpan.FromSeconds(5),
            new IPEndPoint(IPAddress.Loopback, silentPort));
        using var client = new UpnpGatewayClient(discovery);
        using var cts = new CancellationTokenSource();

        var sw = Stopwatch.StartNew();
        var task = client.Discover(cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Cancellation took {sw.Elapsed}.");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Discover(cts.Token));
    }

    [Fact]
    public async Task MapLeaseRenewsAndDeletesOnStop()
    {
        using var fake = new FakeIgGateway();
        using var client = CreateClient(fake);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        const int Port = 27015;

        Assert.True(await client.Discover(cts.Token) is { Count: > 0 });
        var lease = new UpnpMapLease(client, Port, leaseSeconds: 1);
        Assert.True(await lease.StartAsync(cts.Token));
        Assert.True(lease.IsRunning);
        Assert.True(fake.HasMapping(Port));
        Assert.Equal(1, fake.AddRequestCount);

        // Refresh at ~1/2 the lease (0.5 s): wait for the renewal AddPortMapping.
        await WaitUntilAsync(() => fake.AddRequestCount >= 2, TimeSpan.FromSeconds(4));
        Assert.True(lease.RenewalCount >= 1);
        Assert.Equal(1, fake.GetMapping(Port)!.LeaseSeconds);
        Assert.True(lease.IsRenewalHealthy);

        await lease.StopAsync();
        Assert.False(lease.IsRunning);
        Assert.False(fake.HasMapping(Port));
        Assert.Equal(1, fake.DeleteRequestCount);

        var addsAfterStop = fake.AddRequestCount;
        await Task.Delay(700);
        Assert.Equal(addsAfterStop, fake.AddRequestCount);
    }

    [Fact]
    public async Task MapLeaseDisposeDeletesMappingAndFailedStartDoesNot()
    {
        using var fake = new FakeIgGateway();
        using var client = CreateClient(fake);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var lease = new UpnpMapLease(client, 27015, leaseSeconds: 30);
        Assert.True(await lease.StartAsync(cts.Token));
        Assert.True(fake.HasMapping(27015));
        await lease.DisposeAsync();
        Assert.False(fake.HasMapping(27015));
        Assert.Equal(1, fake.DeleteRequestCount);
        Assert.Null(client.LastError);

        fake.FailAddMapping = true;
        var failedLease = new UpnpMapLease(client, 27016, leaseSeconds: 30);
        Assert.False(await failedLease.StartAsync(cts.Token));
        Assert.False(failedLease.IsRunning);
        await failedLease.StopAsync();
        Assert.Equal(1, fake.DeleteRequestCount);
        Assert.False(fake.HasMapping(27016));
    }

    [Fact]
    public void SoapEnvelopeAndFaultParsing()
    {
        var envelope = IgSoap.BuildAddPortMapping(
            IgSoap.WanPppConnectionService,
            externalPort: 27015,
            protocol: "UDP",
            internalPort: 27015,
            internalClient: "192.168.1.10",
            description: "A & B <test>",
            leaseSeconds: 120);

        Assert.Contains("<u:AddPortMapping xmlns:u=\"urn:schemas-upnp-org:service:WANPPPConnection:1\">", envelope);
        Assert.Contains("<NewExternalPort>27015</NewExternalPort>", envelope);
        Assert.Contains("<NewProtocol>UDP</NewProtocol>", envelope);
        Assert.Contains("<NewPortMappingDescription>A &amp; B &lt;test&gt;</NewPortMappingDescription>", envelope);
        Assert.Contains("<NewLeaseDuration>120</NewLeaseDuration>", envelope);

        var success = IgSoap.ParseResponse("""
            <?xml version="1.0"?>
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
              <s:Body>
                <u:GetExternalIPAddressResponse xmlns:u="urn:schemas-upnp-org:service:WANIPConnection:1">
                  <NewExternalIPAddress>203.0.113.9</NewExternalIPAddress>
                </u:GetExternalIPAddressResponse>
              </s:Body>
            </s:Envelope>
            """);
        Assert.Equal("203.0.113.9", success["NewExternalIPAddress"]);

        var fault = Assert.Throws<UpnpSoapException>(() => IgSoap.ParseResponse("""
            <?xml version="1.0"?>
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
              <s:Body>
                <s:Fault>
                  <faultcode>s:Client</faultcode>
                  <faultstring>UPnPError</faultstring>
                  <detail>
                    <UPnPError xmlns="urn:schemas-upnp-org:control-1-0">
                      <errorCode>714</errorCode>
                      <errorDescription>NoSuchEntryInArray</errorDescription>
                    </UPnPError>
                  </detail>
                </s:Fault>
              </s:Body>
            </s:Envelope>
            """));
        Assert.Equal(714, fault.ErrorCode);
        Assert.Equal("NoSuchEntryInArray", fault.ErrorDescription);
    }

    private static UpnpGatewayClient CreateClient(FakeIgGateway fake)
    {
        var discovery = new SsdpDiscovery(
            TimeSpan.FromSeconds(1),
            fake.SsdpEndPoint);
        return new UpnpGatewayClient(discovery, requestTimeout: TimeSpan.FromSeconds(2));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "Timed out waiting for condition.");
    }
}
