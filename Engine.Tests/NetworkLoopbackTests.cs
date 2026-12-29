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
/// Loopback integration tests for <see cref="NetworkSession"/> (Networking-Plan
/// Phase 1 item 7): a real listen-server <see cref="GameHost"/> on a free UDP
/// port with real client sessions connecting over 127.0.0.1, both sides
/// pumped through <see cref="GameHost.RunFrames"/> so the session's
/// <see cref="GlobalManager.Update"/> poll drives replication end to end.
/// Values are Q16.16-quantized on the wire, so comparisons use a ~1e-3
/// tolerance instead of exact equality.
/// </summary>
/// <remarks>
/// The runner config (<c>xunit.runner.json</c>) disables test-collection
/// parallelism, so these socket-bound tests never run concurrently.
/// </remarks>
public sealed class NetworkLoopbackTests
{
    private const float Tolerance = 1e-3f;
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task SpawnAndPropertyUpdatesReplicateToClient()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(100.5f, -42.25f), 1.23f, new Vector2(2f, 3f));
            var guid = serverEntity.Id;

            // (a) Spawn + initial values replicate to the client.
            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var clientEntity = link.ClientScene.Entities.Find(guid);
            Assert.NotNull(clientEntity);
            Assert.True(clientEntity!.Components.ContainsKey(typeof(NetworkComponent)),
                "a replicated spawn must carry a NetworkComponent on the client");
            var clientTransform = TryGetTransform(clientEntity);
            Assert.NotNull(clientTransform);
            AssertWithinTolerance(new Vector2(100.5f, -42.25f), clientTransform!.WorldPosition);
            AssertWithinTolerance(1.23f, clientTransform.Rotation);
            AssertWithinTolerance(new Vector2(2f, 3f), clientTransform.Scale);

            // (b) Host moves the object; the client converges on the new values.
            var serverTransform = serverEntity.GetComponent<TransformComponent>()!;
            serverTransform.WorldPosition = new Vector2(300.25f, 88.75f);
            serverTransform.Rotation = -2.5f;
            serverTransform.Scale = new Vector2(4f, 5f);

            await TickUntilAsync(
                "the client to converge on the moved transform",
                () =>
                {
                    var t = TryGetTransform(clientEntity);
                    return t != null
                        && WithinTolerance(t.WorldPosition, new Vector2(300.25f, 88.75f))
                        && WithinTolerance(t.Rotation, -2.5f)
                        && WithinTolerance(t.Scale, new Vector2(4f, 5f));
                },
                link.ServerHost, link.ClientHost);

            AssertWithinTolerance(new Vector2(300.25f, 88.75f), TryGetTransform(clientEntity)!.WorldPosition);
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task SpriteAppearanceReplicatesToClientReplica()
    {
        // The client-side spawn apply recreates [Sync]-listed components with
        // the packet's values, so the sprite's identity fields (sheet key +
        // slice) must ride the spawn packet — otherwise server-spawned
        // entities are invisible or wrong on clients.
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = new GameObject { Name = "SpriteProbe", ContextScene = link.ServerScene };
            serverEntity.AddComponent(new NetworkComponent
            {
                SyncedComponentTypeNames = new List<string> { nameof(SpriteComponent) },
            });
            serverEntity.AddComponent(new SpriteComponent
            {
                SpriteSheetPath = "Assets/Spritesheets/probe-sheet",
                SliceIndex = 4,
                Colour = new Vector3(10f, 20f, 30f),
            });
            link.ServerScene.Entities.AddEntity(serverEntity);
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var clientEntity = link.ClientScene.Entities.Find(guid);
            Assert.NotNull(clientEntity);
            var clientSprite = clientEntity!.GetComponent<SpriteComponent>();
            Assert.NotNull(clientSprite);
            Assert.Equal("Assets/Spritesheets/probe-sheet", clientSprite!.SpriteSheetPath);
            Assert.Equal(4, clientSprite.SliceIndex);
            // Colour was already synced before the appearance fields; pinned
            // here so the test covers the full synced set of SpriteComponent.
            Assert.Equal(new Vector3(10f, 20f, 30f), clientSprite.Colour);
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task LateJoinerReceivesSpawnWithCurrentValues()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(10.125f, 20.5f), 0.25f, new Vector2(1f, 1f));
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the first client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            // Move the object so the late joiner must receive current values,
            // not the spawn-time ones.
            var serverTransform = serverEntity.GetComponent<TransformComponent>()!;
            serverTransform.WorldPosition = new Vector2(250.75f, -13.125f);
            serverTransform.Rotation = 0.75f;
            serverTransform.Scale = new Vector2(5f, 6f);

            await TickUntilAsync(
                "the first client to converge on the moved transform",
                () =>
                {
                    var t = TryGetTransform(link.ClientScene.Entities.Find(guid));
                    return t != null && WithinTolerance(t.WorldPosition, new Vector2(250.75f, -13.125f));
                },
                link.ServerHost, link.ClientHost);

            // The late joiner connects only after the object exists and moved.
            var lateHost = NewHost();
            var lateScene = NewActiveScene(lateHost, "LateJoiner");
            var lateSession = NetworkSession.Connect(lateHost, "127.0.0.1", link.Port);
            try
            {
                await TickUntilAsync(
                    "the late joiner to receive the spawn packet and connect",
                    () => lateSession.IsClientConnected && lateScene.Entities.Find(guid) != null,
                    link.ServerHost, link.ClientHost, lateHost);

                var lateEntity = lateScene.Entities.Find(guid);
                Assert.NotNull(lateEntity);
                Assert.True(lateEntity!.Components.ContainsKey(typeof(NetworkComponent)),
                    "a replicated spawn must carry a NetworkComponent on the client");
                var lateTransform = TryGetTransform(lateEntity);
                Assert.NotNull(lateTransform);
                AssertWithinTolerance(new Vector2(250.75f, -13.125f), lateTransform!.WorldPosition);
                AssertWithinTolerance(0.75f, lateTransform.Rotation);
                AssertWithinTolerance(new Vector2(5f, 6f), lateTransform.Scale);
            }
            finally
            {
                lateSession.DisconnectAll();
                lateHost.Shutdown();
            }
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task DespawnReplicatesAndReleasesIds()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(64.5f, 128.25f), 2.5f, new Vector2(3f, 2f));
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            serverEntity.Destroy();

            await TickUntilAsync(
                "the client to remove the despawned entity",
                () => link.ClientScene.Entities.Find(guid) == null,
                link.ServerHost, link.ClientHost);

            // Spot-check the id tables: both sides released the wire id.
            Assert.Equal(0, link.ServerSession.Ids.Count);
            Assert.Equal(0, link.ClientSession.Ids.Count);
        }
        finally
        {
            TearDown(link);
        }
    }

    // ====================================================
    // Helpers
    // ====================================================

    private sealed record LoopbackLink(
        int Port,
        GameHost ServerHost,
        GameHost ClientHost,
        GameScene ServerScene,
        GameScene ClientScene,
        NetworkSession ServerSession,
        NetworkSession ClientSession);

    /// <summary>
    /// Picks a free UDP port by binding an ephemeral socket, reading its port
    /// and closing it (the usual small race window is acceptable for tests).
    /// </summary>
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

    /// <summary>
    /// Hosts a session on <paramref name="port"/> over one headless GameHost
    /// and connects a real client session over loopback on a second one; both
    /// sides bind their active scene as the replication source.
    /// </summary>
    private static LoopbackLink ConnectHostAndClient(int port)
    {
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);

        var clientHost = NewHost();
        var clientScene = NewActiveScene(clientHost, "Client");
        var clientSession = NetworkSession.Connect(clientHost, "127.0.0.1", port);

        return new LoopbackLink(port, serverHost, clientHost, serverScene, clientScene, serverSession, clientSession);
    }

    private static void TearDown(LoopbackLink link)
    {
        try { link.ServerSession.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.ClientSession.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.ServerHost.Shutdown(); } catch { /* teardown best effort */ }
        try { link.ClientHost.Shutdown(); } catch { /* teardown best effort */ }
    }

    private static GameObject CreateProbe(GameScene scene, Vector2 position, float rotation, Vector2 scale)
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
            Scale = scale,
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

    /// <summary>
    /// Pumps every host's frame loop (each frame advances the simulation by
    /// 1/60 s, so three frames cover one 20 Hz replication tick) with small
    /// real-time delays until <paramref name="condition"/> holds. The timeout
    /// is the failure condition — it never substitutes for the assertion.
    /// </summary>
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

    private static bool WithinTolerance(Vector2 expected, Vector2 actual) =>
        MathF.Abs(expected.X - actual.X) <= Tolerance && MathF.Abs(expected.Y - actual.Y) <= Tolerance;

    private static bool WithinTolerance(float expected, float actual) =>
        MathF.Abs(expected - actual) <= Tolerance;

    private static void AssertWithinTolerance(Vector2 expected, Vector2 actual) =>
        Assert.True(WithinTolerance(expected, actual),
            $"Expected vector {expected} within {Tolerance}, got {actual}.");

    private static void AssertWithinTolerance(float expected, float actual) =>
        Assert.True(WithinTolerance(expected, actual),
            $"Expected {expected} within {Tolerance}, got {actual}.");

    // ====================================================
    // RPC dispatch tests (Networking-Plan Phase 2 item 9)
    // ====================================================

    [Fact]
    public async Task ClientServerRpcExecutesOnServerOnly()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateRpcProbe(link.ServerScene);
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var serverProbe = serverEntity.GetComponent<RpcProbeComponent>()!;
            var clientEntity = link.ClientScene.Entities.Find(guid);
            Assert.NotNull(clientEntity);
            var clientProbe = clientEntity!.GetComponent<RpcProbeComponent>();
            Assert.NotNull(clientProbe);

            Assert.True(link.ClientSession.Rpc.InvokeServerRpc(clientEntity!, "ServerPing", "hello", 7));

            await TickUntilAsync(
                "the server to execute the [ServerRpc]",
                () => serverProbe.ServerPingCalls > 0,
                link.ServerHost, link.ClientHost);

            Assert.Equal(1, serverProbe.ServerPingCalls);
            Assert.Equal("hello", serverProbe.LastMessage);
            Assert.Equal(7, serverProbe.LastNumber);
            Assert.Equal(0, clientProbe!.ServerPingCalls);
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task SceneAuthoredNetworkEntityBecomesRpcTarget()
    {
        // Scene-authored entities carrying a NetworkComponent used to need a
        // throwaway runtime spawn to become RPC targets; hosting now registers
        // their session ids up front (Networking-Plan gap 6a).
        var port = GetFreeUdpPort();
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var authored = new GameObject { Name = "AuthoredHub", ContextScene = serverScene };
        authored.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(RpcProbeComponent) },
        });
        authored.AddComponent(new RpcProbeComponent());
        serverScene.Entities.AddEntity(authored);
        var guid = authored.Id;

        var serverSession = NetworkSession.Host(serverHost, port);
        try
        {
            // Hosting front-loads the id table: no replication frame has run,
            // yet the scene-authored entity already resolves as a target.
            Assert.True(serverSession.Ids.TryGetId(guid, out ushort authoredId),
                "hosting must register session ids for scene-authored NetworkComponents immediately");

            var clientHost = NewHost();
            var clientScene = NewActiveScene(clientHost, "Client");
            var clientSession = NetworkSession.Connect(clientHost, "127.0.0.1", port);
            try
            {
                await TickUntilAsync(
                    "the client to receive the spawn packet for the scene-authored entity",
                    () => clientSession.IsClientConnected && clientScene.Entities.Find(guid) != null,
                    serverHost, clientHost);

                // The client adopted the server-assigned id through the spawn
                // packet, so the authored entity is a valid RPC target there too.
                Assert.True(clientSession.Ids.TryGetId(guid, out ushort clientSideId));
                Assert.Equal(authoredId, clientSideId);

                var clientEntity = clientScene.Entities.Find(guid)!;
                Assert.True(clientSession.Rpc.InvokeServerRpc(clientEntity, "ServerPing", "authored", 11));

                await TickUntilAsync(
                    "the server to dispatch the ServerRpc at the scene-authored entity",
                    () => authored.GetComponent<RpcProbeComponent>()!.ServerPingCalls > 0,
                    serverHost, clientHost);

                var serverProbe = authored.GetComponent<RpcProbeComponent>()!;
                Assert.Equal(1, serverProbe.ServerPingCalls);
                Assert.Equal("authored", serverProbe.LastMessage);
                Assert.Equal(11, serverProbe.LastNumber);
            }
            finally
            {
                clientSession.DisconnectAll();
                clientHost.Shutdown();
            }
        }
        finally
        {
            serverSession.DisconnectAll();
            serverHost.Shutdown();
        }
    }

    [Fact]
    public async Task SwitchAllPeersAnnouncesSceneSwitchToClients()
    {
        var port = GetFreeUdpPort();
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);
        try
        {
            var clientHost = NewHost();
            var clientScene = NewActiveScene(clientHost, "Client");
            var clientSession = NetworkSession.Connect(clientHost, "127.0.0.1", port);
            try
            {
                await TickUntilAsync(
                    "the client to connect",
                    () => clientSession.IsClientConnected,
                    serverHost, clientHost);

                string? received = null;
                clientSession.SceneSwitchRequested += sceneName => received = sceneName;

                Assert.True(serverSession.SwitchAllPeers("SwitchTarget"));
                Assert.False(serverSession.SwitchAllPeers(""), "an empty scene name must be refused");

                await TickUntilAsync(
                    "the client to receive the scene-switch announcement",
                    () => received != null,
                    serverHost, clientHost);
                Assert.Equal("SwitchTarget", received);

                // A client-only session cannot steer scenes.
                Assert.False(clientSession.SwitchAllPeers("Anywhere"));
            }
            finally
            {
                clientSession.DisconnectAll();
                clientHost.Shutdown();
            }
        }
        finally
        {
            serverSession.DisconnectAll();
            serverHost.Shutdown();
        }
    }

    [Fact]
    public async Task ServerRpcValidationHookCanDeny()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateRpcProbe(link.ServerScene);
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var serverProbe = serverEntity.GetComponent<RpcProbeComponent>()!;
            var clientEntity = link.ClientScene.Entities.Find(guid)!;
            TransportConnectionId? seenSender = null;
            bool allow = false;
            link.ServerSession.Rpc.ServerRpcValidator = context =>
            {
                seenSender = context.Sender;
                return allow;
            };

            // Denied: the hook runs, but the body must not execute.
            Assert.True(link.ClientSession.Rpc.InvokeServerRpc(clientEntity, "ServerPing", "denied", 1));
            await PumpFramesAsync(link.ServerHost, link.ClientHost);
            Assert.Equal(0, serverProbe.ServerPingCalls);
            Assert.NotNull(seenSender);
            Assert.NotEqual(0, seenSender!.Value.Value);

            // Allowed: the very same request now executes exactly once.
            allow = true;
            Assert.True(link.ClientSession.Rpc.InvokeServerRpc(clientEntity, "ServerPing", "allowed", 2));
            await TickUntilAsync(
                "the server to execute the allowed [ServerRpc]",
                () => serverProbe.ServerPingCalls > 0,
                link.ServerHost, link.ClientHost);
            Assert.Equal(1, serverProbe.ServerPingCalls);
            Assert.Equal("allowed", serverProbe.LastMessage);
            Assert.Equal(2, serverProbe.LastNumber);
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task ServerClientRpcBroadcastsAndClientInvokeIsRejected()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateRpcProbe(link.ServerScene);
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var serverProbe = serverEntity.GetComponent<RpcProbeComponent>()!;
            var clientEntity = link.ClientScene.Entities.Find(guid)!;
            var clientProbe = clientEntity.GetComponent<RpcProbeComponent>()!;

            // Server broadcasts; the remote client (and the host's loopback
            // client, which shares the server scene instance) execute it.
            Assert.True(link.ServerSession.Rpc.InvokeClientRpc(serverEntity, "ClientPing", "broadcast", 3));

            // Wait for BOTH executions before asserting exact counts: the
            // broadcast reaches the remote client and the host's loopback
            // client through the same reliable flush, but the loopback copy is
            // only processed during the server host's next pump, so waiting on
            // the remote client alone can observe it one pump iteration early.
            await TickUntilAsync(
                "the client and the loopback client to execute the broadcast [ClientRpc]",
                () => clientProbe.ClientPingCalls > 0 && serverProbe.ClientPingCalls > 0,
                link.ServerHost, link.ClientHost);

            Assert.Equal(1, clientProbe.ClientPingCalls);
            Assert.Equal("broadcast", clientProbe.LastMessage);
            Assert.Equal(3, clientProbe.LastNumber);
            // The host's own player is the loopback client connection, so the
            // shared server-scene instance executed it exactly once as well.
            Assert.Equal(1, serverProbe.ClientPingCalls);
            Assert.Equal(0, clientProbe.ServerPingCalls);

            // A client invoking a [ClientRpc] is rejected with a diagnostic and
            // nothing is sent.
            int broadcasts = clientProbe.ClientPingCalls;
            Assert.False(link.ClientSession.Rpc.InvokeClientRpc(clientEntity, "ClientPing", "spoofed", 9));
            await PumpFramesAsync(link.ServerHost, link.ClientHost);
            Assert.Equal(broadcasts, clientProbe.ClientPingCalls);
            Assert.Equal(1, serverProbe.ClientPingCalls);
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task ServerTargetRpcReachesOnlyTargetedClient()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateRpcProbe(link.ServerScene);
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var serverProbe = serverEntity.GetComponent<RpcProbeComponent>()!;
            var clientEntity = link.ClientScene.Entities.Find(guid)!;
            var clientProbe = clientEntity.GetComponent<RpcProbeComponent>()!;

            // Resolve the remote client's server-side connection id
            // deterministically: the validation hook sees the sender of the
            // client's [ServerRpc].
            TransportConnectionId remotePeer = default;
            link.ServerSession.Rpc.ServerRpcValidator = context =>
            {
                remotePeer = context.Sender;
                return true;
            };
            Assert.True(link.ClientSession.Rpc.InvokeServerRpc(clientEntity, "ServerPing", "identify", 1));
            await TickUntilAsync(
                "the server to execute the identifying [ServerRpc]",
                () => serverProbe.ServerPingCalls > 0,
                link.ServerHost, link.ClientHost);
            Assert.NotEqual(0, remotePeer.Value);
            link.ServerSession.Rpc.ServerRpcValidator = null;

            // Targeted send: only that connection executes the body. The
            // server never executes [TargetRpc] bodies itself, and the
            // loopback client (the shared server-scene instance) was not
            // targeted, so its counter stays at zero.
            Assert.True(link.ServerSession.Rpc.InvokeTargetRpc(serverEntity, remotePeer, "TargetPing", "secret"));

            await TickUntilAsync(
                "the targeted client to execute the [TargetRpc]",
                () => clientProbe.TargetPingCalls > 0,
                link.ServerHost, link.ClientHost);

            Assert.Equal(1, clientProbe.TargetPingCalls);
            Assert.Equal("secret", clientProbe.LastMessage);
            Assert.Equal(0, serverProbe.TargetPingCalls);
        }
        finally
        {
            TearDown(link);
        }
    }

    /// <summary>
    /// Pumps a bounded number of frames on every host (no timeout wait) for
    /// negative assertions. Small real-time delays are interleaved so the
    /// transports get wall-clock time to flush their reliable channels, like
    /// <see cref="TickUntilAsync"/> does.
    /// </summary>
    private static async Task PumpFramesAsync(params GameHost[] hosts)
    {
        for(int i = 0; i < 12; i++)
        {
            foreach(var host in hosts)
                host.RunFrames(3, 1f / 60f);
            await Task.Delay(15);
        }
    }

    /// <summary>
    /// Creates an object carrying the RPC probe component; it is listed in the
    /// <see cref="NetworkComponent.SyncedComponentTypeNames"/> so the spawn
    /// packet creates a replica (with the same compiled RPC methods) on clients.
    /// </summary>
    private static GameObject CreateRpcProbe(GameScene scene)
    {
        var entity = new GameObject { Name = "RpcProbe", ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(RpcProbeComponent) },
        });
        entity.AddComponent(new RpcProbeComponent());
        scene.Entities.AddEntity(entity);
        return entity;
    }
}

/// <summary>
/// Public top-level test component (the replication type index scans exported
/// types only) with one RPC method per kind and call counters the tests assert
/// on. It carries one <c>[Sync]</c> property so the spawn packet has a
/// maskable field (the inherited <c>isEnabled</c> field is Ignore-marked).
/// </summary>
public sealed class RpcProbeComponent : Engine.Core.ECS.GameComponent
{
    public int ServerPingCalls;
    public int ClientPingCalls;
    public int TargetPingCalls;
    public int LastNumber;

    [Sync]
    public string LastMessage { get; set; } = "";

    [ServerRpc]
    public void ServerPing(string message, int number)
    {
        ServerPingCalls++;
        LastMessage = message;
        LastNumber = number;
    }

    [ClientRpc]
    public void ClientPing(string message, int number)
    {
        ClientPingCalls++;
        LastMessage = message;
        LastNumber = number;
    }

    [TargetRpc]
    public void TargetPing(string message)
    {
        TargetPingCalls++;
        LastMessage = message;
    }
}
