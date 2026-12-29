using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Networking.Id;
using Engine.Networking.Replication;
using Engine.Networking.Session;
using Engine.Networking.Transport;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Loopback integration tests for the disconnect / rejoin handling
/// (Networking-Plan Phase 3 item 18): the server-side disconnect policy
/// (<see cref="NetworkSession.DespawnOwnedObjectsOnDisconnect"/>, both
/// settings), the client-side server-loss handling
/// (<see cref="NetworkSession.ServerDisconnected"/>,
/// <see cref="NetworkSession.ClearReplicasOnServerLost"/>) and rejoining on
/// the same <see cref="NetworkSession"/> instance. Reuses the ownership
/// tests' two-client link; the rest of the helpers mirror the loopback
/// tests' pattern (headless <see cref="GameHost"/>s over 127.0.0.1).
/// </summary>
public sealed class NetworkDisconnectTests
{
    private const float Tolerance = 1e-3f;
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ClientDisconnectDestroysItsOwnedObjectsEverywhere()
    {
        var link = await NetworkOwnershipTests.ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = NetworkOwnershipTests.CreateOwnerProbe(link.ServerScene, new Vector2(64.5f, 128.25f), 1.25f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));
            var guid = serverEntity.Id;

            await TickUntilAsync("both clients to receive the owned spawn",
                () => link.ClientAScene.Entities.Find(guid) != null
                      && link.ClientBScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            // Default policy (DespawnOwnedObjectsOnDisconnect = true): the
            // leaving peer's objects die with it. Client A's session teardown
            // closes its transport, so the server sees a real disconnect.
            link.ClientASession.DisconnectAll();

            await TickUntilAsync("the server and client B to drop the leaving owner's objects",
                () => link.ServerScene.Entities.Find(guid) == null
                      && link.ClientBScene.Entities.Find(guid) == null,
                link.ServerHost, link.ClientBHost);

            // Server and remaining client agree, and the ids were released.
            Assert.Equal(0, link.ServerSession.Ids.Count);
            Assert.Equal(0, link.ClientBSession.Ids.Count);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task DisconnectPolicyOffKeepsOwnedObjectsAndReannouncesThemAsServerOwned()
    {
        var link = await NetworkOwnershipTests.ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = NetworkOwnershipTests.CreateOwnerProbe(link.ServerScene, new Vector2(64.5f, 128.25f), 1.25f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));
            var guid = serverEntity.Id;

            await TickUntilAsync("both clients to receive the owned spawn",
                () => link.ClientAScene.Entities.Find(guid) != null
                      && link.ClientBScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            // Policy off: the objects survive and the server reclaims them.
            link.ServerSession.DespawnOwnedObjectsOnDisconnect = false;
            link.ClientASession.DisconnectAll();

            await TickUntilAsync("client B to see the reclaimed (server-owned) object",
                () =>
                {
                    var networkComponent = link.ClientBScene.Entities.Find(guid)?.GetComponent<NetworkComponent>();
                    return networkComponent != null
                           && networkComponent.Ownership == NetworkComponent.NetworkOwnership.Server
                           && networkComponent.OwnerPeerId == null;
                },
                link.ServerHost, link.ClientBHost);

            // The server world kept the object, now server-owned.
            var serverReplica = link.ServerScene.Entities.Find(guid);
            Assert.NotNull(serverReplica);
            var serverComponent = serverReplica!.GetComponent<NetworkComponent>()!;
            Assert.Equal(NetworkComponent.NetworkOwnership.Server, serverComponent.Ownership);
            Assert.Null(serverComponent.OwnerPeerId);

            // The ids stay live with the surviving objects on both sides.
            Assert.Equal(1, link.ServerSession.Ids.Count);
            Assert.Equal(1, link.ClientBSession.Ids.Count);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task ClientSideDropThenRejoinOnSameSessionInstance()
    {
        var port = GetFreeUdpPort();
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);
        var clientHost = NewHost();
        var clientScene = NewActiveScene(clientHost, "Client");
        var clientSession = new NetworkSession(clientHost);
        clientHost.Runtime.Register(clientSession);
        LiteNetLibTransport clientTransport;

        try
        {
            // Built through ConnectWithTransport so the test can capture the
            // transport-level peer id and drop the connection the way a real
            // client disconnect does (transport.Disconnect → PeerDisconnected
            // raised from the session's Poll → deferred server-loss reset).
            clientTransport = new LiteNetLibTransport();
            TransportConnectionId clientPeer = default;
            clientTransport.PeerConnected += id => clientPeer = id;
            // ConnectWithTransport wires an already-connecting transport (the
            // NAT punch flow), so the connect itself happens here.
            clientTransport.Connect("127.0.0.1", port);
            Assert.True(clientSession.ConnectWithTransport(clientTransport));

            var serverEntity = CreateProbe(serverScene, new Vector2(10.5f, 20.25f), 0.5f);
            var guid = serverEntity.Id;

            await TickUntilAsync("the client to receive PeerAssignment and the spawn",
                () => clientSession.IsClientConnected
                      && clientSession.AssignedPeerId != null
                      && clientScene.Entities.Find(guid) != null,
                serverHost, clientHost);

            // Move the object so the rejoin's spawn replay must carry the
            // current values, not the original spawn-time ones.
            serverEntity.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(-77.5f, 91.25f);

            string? lossReason = null;
            clientSession.ServerDisconnected += reason => lossReason = reason;
            clientTransport.Disconnect(clientPeer);

            await TickUntilAsync("the client to lose the server and reset its networking state",
                () => lossReason != null
                      && clientScene.Entities.Find(guid) == null
                      && clientSession.ClientTransport == null,
                serverHost, clientHost);

            // Rejoin on the SAME session instance: PeerAssignment arrives and
            // the spawn replay recreates the replica with current values.
            Assert.True(clientSession.Connect("127.0.0.1", port),
                "the same session instance must be able to reconnect after a server loss");
            await TickUntilAsync("the rejoin to receive PeerAssignment and the spawn replay with current values",
                () =>
                {
                    var replica = clientScene.Entities.Find(guid);
                    var transform = TryGetTransform(replica);
                    return clientSession.AssignedPeerId != null
                           && replica != null
                           && transform != null
                           && WithinTolerance(transform.WorldPosition, new Vector2(-77.5f, 91.25f));
                },
                serverHost, clientHost);
        }
        finally
        {
            try { clientSession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { serverSession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { clientHost.Shutdown(); } catch { /* teardown best effort */ }
            try { serverHost.Shutdown(); } catch { /* teardown best effort */ }
        }
    }

    [Fact]
    public async Task ServerLossClearsReplicasAndTheSessionCanRejoin()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(300.25f, -12.5f), 2.25f);
            var guid = serverEntity.Id;

            await TickUntilAsync("the client to receive the spawn",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            string? lossReason = null;
            link.ClientSession.ServerDisconnected += reason => lossReason = reason;

            // The server goes away: its transports shut down and the client
            // sees the connection end (ClearReplicasOnServerLost defaults to
            // true, so every replica is cleared client-side).
            link.ServerSession.DisconnectAll();

            await TickUntilAsync("the client to raise ServerDisconnected and clear the replicas",
                () => lossReason != null && link.ClientScene.Entities.Find(guid) == null,
                link.ServerHost, link.ClientHost);

            Assert.False(string.IsNullOrWhiteSpace(lossReason));
            Assert.Equal(0, link.ClientSession.Ids.Count);

            // Reconnect on the same instances: the server hosts again and the
            // client joins again on its (reset) session.
            var rejoinPort = GetFreeUdpPort();
            Assert.True(link.ServerSession.Host(rejoinPort),
                "the same server session instance must be able to host again after a teardown");
            var newEntity = CreateProbe(link.ServerScene, new Vector2(140.5f, 60.75f), 0.75f);
            var newGuid = newEntity.Id;

            Assert.True(link.ClientSession.Connect("127.0.0.1", rejoinPort),
                "the same client session instance must be able to reconnect after a server loss");
            await TickUntilAsync("the rejoin to receive PeerAssignment and the new spawn",
                () => link.ClientSession.AssignedPeerId != null
                      && link.ClientScene.Entities.Find(newGuid) != null,
                link.ServerHost, link.ClientHost);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task UnregisteringSessionFromServerDisconnectedDuringUpdateDoesNotCrash()
    {
        // Exact failed-connect chain from the friend's crash: the closed-port
        // connect fails inside NetworkSession.Update (called from
        // GameRuntime.Update's manager loop); a ServerDisconnected subscriber
        // unregisters the session synchronously. Must not throw "Collection was
        // modified" and the session must be gone afterwards.
        var port = GetFreeUdpPort();
        var clientHost = NewHost();
        NewActiveScene(clientHost, "Client");
        var transport = new LiteNetLibTransport { TimeoutSeconds = 1.0 };
        transport.Connect("127.0.0.1", port);
        var clientSession = new NetworkSession(clientHost);
        clientHost.Runtime.Register(clientSession);
        Assert.True(clientSession.ConnectWithTransport(transport));

        var disconnected = false;
        clientSession.ServerDisconnected += reason =>
        {
            disconnected = true;
            Assert.False(string.IsNullOrWhiteSpace(reason));
            Assert.True(clientHost.Runtime.Unregister(clientSession));
        };

        try
        {
            await TickUntilAsync("the failed connect to raise ServerDisconnected",
                () => disconnected, clientHost);
            clientHost.RunFrames(2, 1f / 60f);

            Assert.True(disconnected);
            Assert.Null(clientHost.Runtime.GetManager<NetworkSession>());
            Assert.False(clientHost.Runtime.Unregister(clientSession));
        }
        finally
        {
            try { clientHost.Shutdown(); } catch { /* teardown best effort */ }
        }
    }

    // ====================================================
    // Helpers (mirroring the loopback tests' pattern)
    // ====================================================

    private sealed record ClientLink(
        int Port,
        GameHost ServerHost,
        GameHost ClientHost,
        GameScene ServerScene,
        GameScene ClientScene,
        NetworkSession ServerSession,
        NetworkSession ClientSession)
    {
        public void Teardown()
        {
            try { ServerSession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { ClientSession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { ServerHost.Shutdown(); } catch { /* teardown best effort */ }
            try { ClientHost.Shutdown(); } catch { /* teardown best effort */ }
        }
    }

    private static int GetFreeUdpPort()
    {
        using var probe = new UdpClient(0, AddressFamily.InterNetwork);
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    private static GameHost NewHost()
    {
        var fixtureRoot = System.IO.Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameHost(context, session, new NullFrameRenderer());
    }

    private static GameScene NewActiveScene(GameHost host, string name)
    {
        var scene = new GameScene(host.Context, session: host.Session);
        host.RegisterScene(name, scene, 0);
        host.ActivateScene(name);
        return scene;
    }

    private static ClientLink ConnectHostAndClient(int port)
    {
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);

        var clientHost = NewHost();
        var clientScene = NewActiveScene(clientHost, "Client");
        var clientSession = NetworkSession.Connect(clientHost, "127.0.0.1", port);

        return new ClientLink(port, serverHost, clientHost, serverScene, clientScene, serverSession, clientSession);
    }

    private static GameObject CreateProbe(GameScene scene, Vector2 position, float rotation)
    {
        var entity = new GameObject { Name = "NetProbe", ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(TransformComponent) },
        });
        entity.AddComponent(new TransformComponent
        {
            WorldPosition = position,
            Rotation = rotation,
        });
        scene.Entities.AddEntity(entity);
        return entity;
    }

    private static TransformComponent? TryGetTransform(GameObject? entity) =>
        entity != null
        && entity.Components.TryGetValue(typeof(TransformComponent), out var raw)
        && raw is TransformComponent transform
            ? transform
            : null;

    private static bool WithinTolerance(Vector2 expected, Vector2 actual) =>
        MathF.Abs(expected.X - actual.X) <= Tolerance && MathF.Abs(expected.Y - actual.Y) <= Tolerance;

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
}
