using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Networking.Discovery;
using Engine.Networking.Replication;
using Engine.Networking.Session;
using Engine.Networking.Transport;
using Engine.Networking.Upnp;
using Engine.Tests.Networking;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Manifest-driven launcher tests (Networking-Plan Phase 2 item 13): a
/// headless <see cref="GameHost"/> whose engine context carries a scratch
/// project manifest (or a manifest on disk at the project root) drives
/// <see cref="MultiplayerLauncher"/>, which must apply the persisted
/// Multiplayer settings (port, tick rate, max players) and reuse the
/// NetworkSession/transport machinery unchanged.
/// </summary>
/// <remarks>
/// Same socket rules as <see cref="NetworkLoopbackTests"/>: real UDP on
/// ephemeral loopback ports, runner-configured non-parallel collections.
/// Punch-server end-to-end was proven at the transport level (the punch task's
/// smoke run against a real introducer); a launcher-level punch test would add
/// a third socket plus a 15 s watchdog surface for behavior the launcher only
/// wires, so the punch path is covered here only by argument validation, and
/// the join decision flow is exercised on the direct-connect branch.
/// </remarks>
public sealed class MultiplayerLauncherTests
{
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task HostAppliesManifestSettingsAndJoinDirectConnects()
    {
        var port = GetFreeUdpPort();
        var serverHost = NewHost(new ProjectManifest
        {
            ProjectName = "LauncherScratch",
            Multiplayer = new MultiplayerSettingsDto
            {
                TickRate = 17,
                MaxPlayers = 4,
                Port = port,
            },
        });

        var serverSession = MultiplayerLauncher.Host(serverHost);
        try
        {
            Assert.True(serverSession.IsHosting);
            Assert.Equal(17f, serverSession.Replication.TickRateHz);
            Assert.Equal(4, serverSession.MaxPlayers);

            // Join with a typed address direct-connects to the manifest port.
            var clientHost = NewHost(new ProjectManifest
            {
                Multiplayer = new MultiplayerSettingsDto { Port = port },
            });
            var clientSession = MultiplayerLauncher.Join(clientHost, "127.0.0.1");
            try
            {
                await TickUntilAsync(
                    "the direct-connect join to reach the server",
                    () => clientSession.IsClientConnected,
                    serverHost, clientHost);
            }
            finally
            {
                SafeTeardown(clientSession, clientHost);
            }
        }
        finally
        {
            SafeTeardown(serverSession, serverHost);
        }
    }

    [Fact]
    public void HostReadsManifestFromDiskWhenContextCarriesNone()
    {
        var scratchRoot = Path.Combine(
            Path.GetTempPath(), "t2d-launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchRoot);
        try
        {
            var port = GetFreeUdpPort();
            var manifest = new ProjectManifest
            {
                ProjectName = "LauncherDisk",
                Multiplayer = new MultiplayerSettingsDto
                {
                    TickRate = 24,
                    MaxPlayers = 2,
                    Port = port,
                },
            };
            manifest.Normalize();
            ProjectManifestSerializer.Save(ProjectLayout.GetManifestPath(scratchRoot), manifest);

            var context = new EngineContext { CurrentProjectRoot = scratchRoot };
            var host = new GameHost(context, new SessionGlobals(context, new NullInputSource()), new NullFrameRenderer());
            var session = MultiplayerLauncher.Host(host);
            try
            {
                Assert.True(session.IsHosting);
                Assert.Equal(24f, session.Replication.TickRateHz);
                Assert.Equal(2, session.MaxPlayers);
            }
            finally
            {
                SafeTeardown(session, host);
            }
        }
        finally
        {
            try { Directory.Delete(scratchRoot, true); } catch { /* scratch best effort */ }
        }
    }

    [Fact]
    public void HostAndJoinWithoutManifestThrowWithGuidance()
    {
        var context = new EngineContext();
        var host = new GameHost(context, new SessionGlobals(context, new NullInputSource()), new NullFrameRenderer());

        var hostError = Assert.Throws<InvalidOperationException>(() => MultiplayerLauncher.Host(host));
        Assert.Contains("manifest", hostError.Message, StringComparison.OrdinalIgnoreCase);

        var joinError = Assert.Throws<InvalidOperationException>(() => MultiplayerLauncher.Join(host, "127.0.0.1"));
        Assert.Contains("manifest", joinError.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task JoinActivatesJoinSceneOnConnect()
    {
        var port = GetFreeUdpPort();
        var serverHost = NewHost(new ProjectManifest
        {
            Multiplayer = new MultiplayerSettingsDto { Port = port },
        });
        var serverSession = MultiplayerLauncher.Host(serverHost);
        try
        {
            // The joining client carries a JoinScene: it must switch into that
            // scene once the connection is established (the launcher's
            // ClientConnected hook), using GameHost's existing scene switch.
            // TrySwitchScene reloads the target from disk, so the scene is
            // loaded from a real file (a registry-only scene has no source
            // path to reload).
            var scratchDir = Path.Combine(
                Path.GetTempPath(), "t2d-join-scene-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratchDir);
            var lobbyPath = Path.Combine(scratchDir, "Lobby.scene");
            SceneSerializer.SaveEmptyScene("Lobby", lobbyPath);
            try
            {
                var clientHost = NewHost(new ProjectManifest
                {
                    Multiplayer = new MultiplayerSettingsDto { Port = port, JoinScene = "Lobby" },
                });
                clientHost.LoadScene(lobbyPath);

                var clientSession = MultiplayerLauncher.Join(clientHost, "127.0.0.1");
                try
                {
                    await TickUntilAsync(
                        "the joiner to connect and switch into the JoinScene",
                        () => clientSession.IsClientConnected && PrimaryActiveSceneName(clientHost) == "Lobby",
                        serverHost, clientHost);
                }
                finally
                {
                    SafeTeardown(clientSession, clientHost);
                }
            }
            finally
            {
                try { Directory.Delete(scratchDir, true); } catch { /* scratch best effort */ }
            }
        }
        finally
        {
            SafeTeardown(serverSession, serverHost);
        }
    }

    [Fact]
    public async Task ServerRejectsConnectionsBeyondMaxPlayers()
    {
        var port = GetFreeUdpPort();
        // MaxPlayers = 1: the host's own loopback client already occupies the
        // single slot, so a real join must be disconnected on arrival.
        var serverHost = NewHost(new ProjectManifest
        {
            Multiplayer = new MultiplayerSettingsDto { Port = port, MaxPlayers = 1 },
        });
        var serverSession = MultiplayerLauncher.Host(serverHost);
        try
        {
            var clientHost = NewHost(new ProjectManifest
            {
                Multiplayer = new MultiplayerSettingsDto { Port = port },
            });
            var clientSession = MultiplayerLauncher.Join(clientHost, "127.0.0.1");
            try
            {
                // Pump long enough for the connect/reject round-trip; the
                // joiner must never stay connected.
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while(DateTime.UtcNow < deadline)
                {
                    serverHost.RunFrames(3, 1f / 60f);
                    clientHost.RunFrames(3, 1f / 60f);
                    await Task.Delay(15);
                }

                Assert.False(clientSession.IsClientConnected);
                Assert.True(serverSession.IsHosting);
                Assert.True(serverSession.IsClientConnected); // the loopback client keeps its slot
            }
            finally
            {
                SafeTeardown(clientSession, clientHost);
            }
        }
        finally
        {
            SafeTeardown(serverSession, serverHost);
        }
    }

    // ====================================================
    // Native P2P host pre-step: UPnP mapping + LAN beacon
    // ====================================================

    [Fact]
    public async Task HostMapsPortPublishesExternalEndpointAndDeletesMappingOnShutdown()
    {
        var port = GetFreeUdpPort();
        using var fake = new FakeIgGateway { ExternalIpAddress = "203.0.113.42" };
        using var upnp = CreateFakeUpnpClient(fake);
        var host = NewHost(new ProjectManifest
        {
            ProjectName = "LauncherUpnp",
            Multiplayer = new MultiplayerSettingsDto { Port = port },
        });

        var session = MultiplayerLauncher.Host(host, options: new MultiplayerHostOptions
        {
            UpnpClient = upnp,
            EnableDiscovery = false,
        });
        try
        {
            // Hosting is immediate and LAN-listenable while the router step runs.
            Assert.True(session.IsHosting);
            Assert.NotNull(session.Hosting);

            await WaitUntilAsync(
                "the router mapping to succeed",
                () => session.Hosting?.Reachability == HostingReachability.Routable);

            Assert.Equal("Hosting — share the room code", session.Hosting!.StatusMessage);
            Assert.Equal("203.0.113.42", session.Hosting.ExternalAddress);
            Assert.Equal("203.0.113.42", session.Hosting.JoinAddress);
            Assert.True(session.Hosting.IsRoutable);

            Assert.True(fake.HasMapping(port));
            var mapping = fake.GetMapping(port);
            Assert.NotNull(mapping);
            Assert.Equal(MultiplayerLauncher.DefaultUpnpLeaseSeconds, mapping!.LeaseSeconds);
            Assert.Equal("203.0.113.42", fake.ExternalIpAddress);

            // Shutdown deletes the mapping (deferred worker, so poll for it).
            SafeTeardown(session, host);
            await WaitUntilAsync(
                "the UPnP mapping to be deleted on shutdown",
                () => !fake.HasMapping(port));
            Assert.True(fake.DeleteRequestCount > 0);
        }
        finally
        {
            SafeTeardown(session, host);
        }
    }

    [Fact]
    public async Task HostMappingRefusedReportsPlainRouterBlockedStatus()
    {
        var port = GetFreeUdpPort();
        using var fake = new FakeIgGateway { FailAddMapping = true };
        using var upnp = CreateFakeUpnpClient(fake);
        var host = NewHost(new ProjectManifest
        {
            ProjectName = "LauncherBlocked",
            Multiplayer = new MultiplayerSettingsDto { Port = port },
        });

        var session = MultiplayerLauncher.Host(host, options: new MultiplayerHostOptions
        {
            UpnpClient = upnp,
            EnableDiscovery = false,
        });
        try
        {
            await WaitUntilAsync(
                "the refused mapping to surface",
                () => session.Hosting?.Reachability == HostingReachability.RouterBlocked);

            Assert.Equal(
                $"Your router blocked automatic hosting — forward UDP {port} once, or play on LAN",
                session.Hosting!.StatusMessage);
            Assert.False(session.Hosting.IsRoutable);
            Assert.Null(session.Hosting.ExternalAddress);
            Assert.False(fake.HasMapping(port));
            Assert.True(session.IsHosting);
        }
        finally
        {
            SafeTeardown(session, host);
        }
    }

    [Fact]
    public async Task HostWithoutGatewayReportsRouterBlocked()
    {
        var port = GetFreeUdpPort();
        // Point SSDP at a closed loopback port (no responder) with a short timeout.
        var deadTarget = new IPEndPoint(IPAddress.Loopback, GetFreeUdpPort());
        using var upnp = new UpnpGatewayClient(
            new SsdpDiscovery(TimeSpan.FromMilliseconds(250), deadTarget),
            requestTimeout: TimeSpan.FromSeconds(1));
        var host = NewHost(new ProjectManifest
        {
            ProjectName = "LauncherNoGateway",
            Multiplayer = new MultiplayerSettingsDto { Port = port },
        });

        var session = MultiplayerLauncher.Host(host, options: new MultiplayerHostOptions
        {
            UpnpClient = upnp,
            EnableDiscovery = false,
        });
        try
        {
            await WaitUntilAsync(
                "the absent gateway to surface as blocked",
                () => session.Hosting?.Reachability == HostingReachability.RouterBlocked);

            Assert.Equal(
                $"Your router blocked automatic hosting — forward UDP {port} once, or play on LAN",
                session.Hosting!.StatusMessage);
            Assert.True(session.IsHosting);
        }
        finally
        {
            SafeTeardown(session, host);
        }
    }

    [Fact]
    public async Task HostCgnatExternalAddressReportsIspPreventsDirectHosting()
    {
        var port = GetFreeUdpPort();
        using var fake = new FakeIgGateway { ExternalIpAddress = "100.64.5.7" };
        using var upnp = CreateFakeUpnpClient(fake);
        var host = NewHost(new ProjectManifest
        {
            ProjectName = "LauncherCgnat",
            Multiplayer = new MultiplayerSettingsDto { Port = port },
        });

        var session = MultiplayerLauncher.Host(host, options: new MultiplayerHostOptions
        {
            UpnpClient = upnp,
            EnableDiscovery = false,
        });
        try
        {
            await WaitUntilAsync(
                "the CGNAT external address to surface",
                () => session.Hosting?.Reachability == HostingReachability.IspBlocksHosting);

            Assert.Equal("Your ISP prevents direct hosting", session.Hosting!.StatusMessage);
            Assert.False(session.Hosting.IsRoutable);
            Assert.Null(session.Hosting.ExternalAddress);
            // No point mapping a port the ISP will not route.
            Assert.Equal(0, fake.AddRequestCount);
            Assert.Equal(
                session.Hosting.LocalAddress,
                session.Hosting.JoinAddress);
        }
        finally
        {
            SafeTeardown(session, host);
        }
    }

    [Theory]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.64.0.0", true)]
    [InlineData("100.100.1.2", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.128.0.0", false)]
    [InlineData("203.0.113.42", false)]
    [InlineData("not-an-ip", false)]
    public void CarrierGradeNatRangeIs100_64_0_0Slash10(string address, bool expected)
        => Assert.Equal(expected, HostingInfo.IsCarrierGradeNat(address));

    [Fact]
    public async Task HostBeaconStartsUpdatesAndStopsWithSession()
    {
        var port = GetFreeUdpPort();
        using var browser = new DiscoveryBrowser(
            listenPort: 0,
            entryLifetime: TimeSpan.FromMilliseconds(300));
        var host = NewHost(new ProjectManifest
        {
            ProjectName = "BeaconGame",
            Multiplayer = new MultiplayerSettingsDto { Port = port },
        });

        var session = MultiplayerLauncher.Host(host, options: new MultiplayerHostOptions
        {
            EnableUpnp = false,
            DiscoveryPort = browser.ListenPort,
            DiscoveryTargetAddress = IPAddress.Loopback,
            DiscoveryInterval = TimeSpan.FromMilliseconds(50),
            HostPlayerName = "HostAlpha",
        });
        try
        {
            await WaitUntilAsync(
                "the discovery browser to see the hosted game",
                () => browser.GetEntries().Any(entry =>
                    entry.GamePort == port
                    && entry.HostPlayerName == "HostAlpha"
                    && entry.PlayerCount == 1
                    && entry.GameName == "BeaconGame"));

            session.Hosting!.UpdateBeacon("HostBeta", 3);
            await WaitUntilAsync(
                "the beacon to announce the updated host name/count",
                () => browser.GetEntries().Any(entry =>
                    entry.GamePort == port
                    && entry.HostPlayerName == "HostBeta"
                    && entry.PlayerCount == 3));

            session.DisconnectAll();
            await WaitUntilAsync(
                "the beacon to stop and its entry to expire after shutdown",
                () => browser.GetEntries().All(entry => entry.GamePort != port));
        }
        finally
        {
            SafeTeardown(session, host);
        }
    }

    // ====================================================
    // Helpers (mirroring NetworkLoopbackTests)
    // ====================================================

    private static UpnpGatewayClient CreateFakeUpnpClient(FakeIgGateway fake)
    {
        var discovery = new SsdpDiscovery(TimeSpan.FromMilliseconds(750), fake.SsdpEndPoint);
        return new UpnpGatewayClient(discovery, requestTimeout: TimeSpan.FromSeconds(2));
    }

    private static async Task WaitUntilAsync(string because, Func<bool> condition, double timeoutSeconds = 5)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while(!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(15);
        Assert.True(condition(), $"Timed out waiting for {because}.");
    }

    private static int GetFreeUdpPort()
    {
        using var probe = new UdpClient(0, AddressFamily.InterNetwork);
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    private static GameHost NewHost(ProjectManifest? manifest)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts"),
            CurrentProjectManifest = manifest,
        };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameHost(context, session, new NullFrameRenderer());
    }

    private static string? PrimaryActiveSceneName(GameHost host)
    {
        var active = host.Scenes.GetActiveScenes();
        return active.Count > 0 ? active[0].SceneName : null;
    }

    private static async Task TickUntilAsync(string because, Func<bool> condition, params GameHost[] hosts)
    {
        var deadline = DateTime.UtcNow + TickTimeout;
        while(!condition() && DateTime.UtcNow < deadline)
        {
            foreach(var host in hosts)
                host.RunFrames(3, 1f / 60f);
            await Task.Delay(15);
        }

        Assert.True(condition(), $"Timed out after {TickTimeout.TotalSeconds:0.#}s waiting for {because}.");
    }

    private static void SafeTeardown(NetworkSession session, GameHost host)
    {
        try { session.DisconnectAll(); } catch { /* teardown best effort */ }
        try { host.Shutdown(); } catch { /* teardown best effort */ }
    }
}
