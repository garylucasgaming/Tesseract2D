using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Networking.Replication;
using Engine.Networking.Session;
using Engine.Networking.Transport;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Interest-management tests (Networking-Plan Phase 3 item 16): the server's
/// 20 Hz replication sweep judges each swept object's relevance per
/// connection against that connection's anchor — the position of its most
/// recently spawned owned object — and keeps per-connection spawn/despawn
/// bookkeeping in step. Culling is opt-in (<see
/// cref="NetworkComponentSystem.InterestCullingEnabled"/>, default false) and
/// server-side only; a connection that owns nothing spatial has no anchor and
/// receives everything.
///
/// Layout used by these tests (radius 250, margin 0.2 → enter threshold 225,
/// leave threshold 300): the anchor sits at the origin, a "near" object at
/// x=150 (visible) and a "far" object at x=500 (culled). The anchor is moved
/// through the ownership flow — the owner client writes its own replica and
/// the server adopts it via ClientSync — so every phase exercises the real
/// tick loop.
/// </summary>
public sealed class NetworkInterestTests
{
    private const float Tolerance = 1e-3f;
    private const float AdoptTolerance = 0.05f; // above the Q16.16 quantization error at these distances
    private const float FrameDelta = 1f / 60f;
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task AnchoredClientSeesOnlyNearbyObjects_NoAnchorClientSeesEverything()
    {
        var link = await ConnectTwoAsync(GetFreeUdpPort());
        try
        {
            var replication = link.ServerSession.Replication;
            replication.InterestCullingEnabled = true;
            replication.RelevanceRadius = 250f;
            replication.CullHysteresisMargin = 0.2f;

            // The anchor: client A's owned object at the origin.
            var anchor = CreateProbe(link.ServerScene, "Anchor", Vector2.Zero,
                ownership: NetworkComponent.NetworkOwnership.PlayerOwner);
            Assert.True(link.ServerSession.SetObjectOwner(anchor, link.PeerA));
            var near = CreateProbe(link.ServerScene, "Near", new Vector2(150f, 0f));
            var far = CreateProbe(link.ServerScene, "Far", new Vector2(500f, 0f));

            await TickUntilAsync(
                "client A to see anchor+near (never far) and anchorless client B to see all three",
                () =>
                    link.SceneA.Entities.Find(anchor.Id) != null
                    && link.SceneA.Entities.Find(near.Id) != null
                    && link.SceneB.Entities.Find(anchor.Id) != null
                    && link.SceneB.Entities.Find(near.Id) != null
                    && link.SceneB.Entities.Find(far.Id) != null,
                link.ServerHost, link.HostA, link.HostB);

            // Stable across several more replication ticks: the far object
            // never leaks to the anchored client, while the anchorless one
            // keeps receiving everything (culling is meaningless without an
            // anchor, so it must not lose objects either).
            await PumpAsync(6, link.ServerHost, link.HostA, link.HostB);
            Assert.Null(link.SceneA.Entities.Find(far.Id));
            Assert.NotNull(link.SceneA.Entities.Find(anchor.Id));
            Assert.NotNull(link.SceneA.Entities.Find(near.Id));
            Assert.NotNull(link.SceneB.Entities.Find(far.Id));
        }
        finally
        {
            Teardown(link);
        }
    }

    [Fact]
    public async Task CullingDisabledScattersEverythingToEveryConnection()
    {
        var link = await ConnectAsync(GetFreeUdpPort());
        try
        {
            // Control case: the default configuration must be culling-free.
            Assert.False(link.ServerSession.Replication.InterestCullingEnabled);

            var near = CreateProbe(link.ServerScene, "Near", new Vector2(150f, 0f));
            var far = CreateProbe(link.ServerScene, "Far", new Vector2(5000f, 0f));

            await TickUntilAsync(
                "the client to receive both probes despite the huge distance",
                () => link.ClientScene.Entities.Find(near.Id) != null
                      && link.ClientScene.Entities.Find(far.Id) != null,
                link.ServerHost, link.ClientHost);
        }
        finally
        {
            Teardown(link);
        }
    }

    [Fact]
    public async Task AnchorMovementSpawnsFarObjectAndDespawnsLeftBehindObject()
    {
        var link = await ConnectAsync(GetFreeUdpPort());
        try
        {
            ConfigureCulling(link.ServerSession.Replication);

            var anchor = CreateProbe(link.ServerScene, "Anchor", Vector2.Zero,
                ownership: NetworkComponent.NetworkOwnership.PlayerOwner);
            Assert.True(link.ServerSession.SetObjectOwner(anchor, link.Peer));
            var near = CreateProbe(link.ServerScene, "Near", new Vector2(150f, 0f));
            var far = CreateProbe(link.ServerScene, "Far", new Vector2(500f, 0f));

            await TickUntilAsync(
                "the client to see anchor+near but not the far object",
                () =>
                    link.ClientScene.Entities.Find(anchor.Id) != null
                    && link.ClientScene.Entities.Find(near.Id) != null
                    && link.ClientScene.Entities.Find(far.Id) == null,
                link.ServerHost, link.ClientHost);

            // The owner client moves its own replica — the prediction half of
            // the ownership flow. The server adopts it through ClientSync,
            // the server-side anchor jumps to (500, 0), and the next
            // replication ticks re-judge relevance from that anchor.
            MoveClientAnchor(link, anchor.Id, new Vector2(500f, 0f));

            await TickUntilAsync(
                "the far object to spawn on the client and the left-behind near object to despawn",
                () =>
                    IsServerAnchorAt(link, anchor.Id, new Vector2(500f, 0f))
                    && link.ClientScene.Entities.Find(far.Id) != null
                    && link.ClientScene.Entities.Find(near.Id) == null,
                link.ServerHost, link.ClientHost);

            // The fresh spawn carried the object's current full state.
            var farReplica = link.ClientScene.Entities.Find(far.Id)!.GetComponent<TransformComponent>()!;
            AssertWithinTolerance(new Vector2(500f, 0f), farReplica.WorldPosition);
        }
        finally
        {
            Teardown(link);
        }
    }

    [Fact]
    public async Task ReEnterCycleRespawnsReplicaWithCurrentValues()
    {
        var link = await ConnectAsync(GetFreeUdpPort());
        try
        {
            ConfigureCulling(link.ServerSession.Replication);

            var anchor = CreateProbe(link.ServerScene, "Anchor", Vector2.Zero,
                ownership: NetworkComponent.NetworkOwnership.PlayerOwner);
            Assert.True(link.ServerSession.SetObjectOwner(anchor, link.Peer));
            var near = CreateProbe(link.ServerScene, "Near", new Vector2(150f, 0f), rotation: 0.5f);

            await TickUntilAsync(
                "the client to see anchor+near",
                () =>
                    link.ClientScene.Entities.Find(anchor.Id) != null
                    && link.ClientScene.Entities.Find(near.Id) != null,
                link.ServerHost, link.ClientHost);

            // Leave relevance: the replica disappears without the server
            // object dying.
            MoveClientAnchor(link, anchor.Id, new Vector2(500f, 0f));
            await TickUntilAsync(
                "the near replica to despawn on the client",
                () =>
                    IsServerAnchorAt(link, anchor.Id, new Vector2(500f, 0f))
                    && link.ClientScene.Entities.Find(near.Id) == null,
                link.ServerHost, link.ClientHost);

            // While culled, the server mutates the object freely — the
            // connection must not observe any of it.
            var serverNear = link.ServerScene.Entities.Find(near.Id)!.GetComponent<TransformComponent>()!;
            serverNear.WorldPosition = new Vector2(150f, 40f);
            serverNear.Rotation = 2.5f;

            // Re-enter relevance: a fresh spawn re-creates the replica with
            // the CURRENT values, not the ones it left with.
            MoveClientAnchor(link, anchor.Id, Vector2.Zero);
            await TickUntilAsync(
                "the near replica to reappear with the values it picked up while culled",
                () =>
                    IsServerAnchorAt(link, anchor.Id, Vector2.Zero)
                    && TryGetTransform(link.ClientScene.Entities.Find(near.Id)) is { } replica
                    && WithinTolerance(replica.WorldPosition, new Vector2(150f, 40f))
                    && WithinTolerance(replica.Rotation, 2.5f),
                link.ServerHost, link.ClientHost);
        }
        finally
        {
            Teardown(link);
        }
    }

    [Fact]
    public async Task HysteresisDeadBandStopsBoundaryPopping()
    {
        var link = await ConnectAsync(GetFreeUdpPort());
        try
        {
            ConfigureCulling(link.ServerSession.Replication); // enter 225, leave 300
            var replication = link.ServerSession.Replication;

            var anchor = CreateProbe(link.ServerScene, "Anchor", Vector2.Zero,
                ownership: NetworkComponent.NetworkOwnership.PlayerOwner);
            Assert.True(link.ServerSession.SetObjectOwner(anchor, link.Peer));
            var target = CreateProbe(link.ServerScene, "Target", new Vector2(250f, 0f));

            await TickUntilAsync(
                "the client to see the anchor",
                () => link.ClientScene.Entities.Find(anchor.Id) != null,
                link.ServerHost, link.ClientHost);

            // Initial distance 250 is inside the nominal radius but outside
            // the 225 enter threshold: culled, and it must STAY culled.
            await PumpAsync(6, link.ServerHost, link.ClientHost);
            Assert.Null(link.ClientScene.Entities.Find(target.Id));
            Assert.True(replication.RelevanceRadius == 250f && replication.CullHysteresisMargin == 0.2f,
                "the hysteresis expectations below assume radius 250 / margin 0.2");

            // Anchor to (20, 0) → distance 230: still inside the dead band
            // (margin 0 would have popped it in at 230 < 250).
            MoveClientAnchor(link, anchor.Id, new Vector2(20f, 0f));
            await TickUntilAdoptedAsync(link, anchor.Id, new Vector2(20f, 0f));
            await PumpAsync(6, link.ServerHost, link.ClientHost);
            Assert.Null(link.ClientScene.Entities.Find(target.Id));

            // Anchor to (40, 0) → distance 210 < 225: enters.
            MoveClientAnchor(link, anchor.Id, new Vector2(40f, 0f));
            await TickUntilAsync(
                "the target to enter relevance",
                () =>
                    IsServerAnchorAt(link, anchor.Id, new Vector2(40f, 0f))
                    && link.ClientScene.Entities.Find(target.Id) != null,
                link.ServerHost, link.ClientHost);

            // Anchor to (520, 0) → distance 270: a VISIBLE object stays
            // (margin 0 would have culled it at 270 > 250).
            MoveClientAnchor(link, anchor.Id, new Vector2(520f, 0f));
            await TickUntilAdoptedAsync(link, anchor.Id, new Vector2(520f, 0f));
            await PumpAsync(6, link.ServerHost, link.ClientHost);
            Assert.NotNull(link.ClientScene.Entities.Find(target.Id));

            // Anchor to (560, 0) → distance 310 > 300: leaves.
            MoveClientAnchor(link, anchor.Id, new Vector2(560f, 0f));
            await TickUntilAsync(
                "the target to leave relevance",
                () =>
                    IsServerAnchorAt(link, anchor.Id, new Vector2(560f, 0f))
                    && link.ClientScene.Entities.Find(target.Id) == null,
                link.ServerHost, link.ClientHost);
        }
        finally
        {
            Teardown(link);
        }
    }

    // ====================================================
    // Helpers (mirroring the loopback setups of the other network suites)
    // ====================================================

    private sealed record ClientLink(
        int Port,
        GameHost ServerHost,
        GameScene ServerScene,
        NetworkSession ServerSession,
        GameHost ClientHost,
        GameScene ClientScene,
        NetworkSession ClientSession,
        TransportConnectionId Peer);

    private sealed record TwoClientLink(
        int Port,
        GameHost ServerHost,
        GameScene ServerScene,
        NetworkSession ServerSession,
        GameHost HostA,
        GameScene SceneA,
        NetworkSession SessionA,
        TransportConnectionId PeerA,
        GameHost HostB,
        GameScene SceneB,
        NetworkSession SessionB,
        TransportConnectionId PeerB);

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

    private static void ConfigureCulling(NetworkComponentSystem replication)
    {
        replication.InterestCullingEnabled = true;
        replication.RelevanceRadius = 250f;
        replication.CullHysteresisMargin = 0.2f;
    }

    private static async Task<ClientLink> ConnectAsync(int port)
    {
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);

        var clientHost = NewHost();
        var clientScene = NewActiveScene(clientHost, "Client");
        var clientSession = NetworkSession.Connect(clientHost, "127.0.0.1", port);

        await TickUntilAsync(
            "the client to connect and receive its peer assignment",
            () => clientSession.IsClientConnected && clientSession.AssignedPeerId != null,
            serverHost, clientHost);
        var peer = new TransportConnectionId(clientSession.AssignedPeerId!.Value);

        return new ClientLink(port, serverHost, serverScene, serverSession, clientHost, clientScene, clientSession, peer);
    }

    private static async Task<TwoClientLink> ConnectTwoAsync(int port)
    {
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);

        var clientAHost = NewHost();
        var clientAScene = NewActiveScene(clientAHost, "ClientA");
        var clientASession = NetworkSession.Connect(clientAHost, "127.0.0.1", port);

        await TickUntilAsync(
            "client A to connect and receive its peer assignment",
            () => clientASession.IsClientConnected && clientASession.AssignedPeerId != null,
            serverHost, clientAHost);
        var peerA = new TransportConnectionId(clientASession.AssignedPeerId!.Value);

        var clientBHost = NewHost();
        var clientBScene = NewActiveScene(clientBHost, "ClientB");
        var clientBSession = NetworkSession.Connect(clientBHost, "127.0.0.1", port);

        await TickUntilAsync(
            "client B to connect and receive its peer assignment",
            () => clientBSession.IsClientConnected && clientBSession.AssignedPeerId != null,
            serverHost, clientAHost, clientBHost);
        var peerB = new TransportConnectionId(clientBSession.AssignedPeerId!.Value);

        Assert.NotEqual(peerA, peerB);

        return new TwoClientLink(port, serverHost, serverScene, serverSession,
            clientAHost, clientAScene, clientASession, peerA,
            clientBHost, clientBScene, clientBSession, peerB);
    }

    private static void Teardown(ClientLink link)
    {
        try { link.ServerSession.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.ClientSession.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.ServerHost.Shutdown(); } catch { /* teardown best effort */ }
        try { link.ClientHost.Shutdown(); } catch { /* teardown best effort */ }
    }

    private static void Teardown(TwoClientLink link)
    {
        try { link.ServerSession.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.SessionA.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.SessionB.DisconnectAll(); } catch { /* teardown best effort */ }
        try { link.ServerHost.Shutdown(); } catch { /* teardown best effort */ }
        try { link.HostA.Shutdown(); } catch { /* teardown best effort */ }
        try { link.HostB.Shutdown(); } catch { /* teardown best effort */ }
    }

    private static GameObject CreateProbe(GameScene scene, string name, Vector2 position,
        float rotation = 0f,
        NetworkComponent.NetworkOwnership ownership = NetworkComponent.NetworkOwnership.Server)
    {
        var entity = new GameObject { Name = name, ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(TransformComponent) },
            Ownership = ownership,
        });
        entity.AddComponent(new TransformComponent
        {
            WorldPosition = position,
            Rotation = rotation,
            Scale = new Vector2(1f, 1f),
        });
        scene.Entities.AddEntity(entity);
        return entity;
    }

    private static void MoveClientAnchor(ClientLink link, Guid anchorId, Vector2 position)
    {
        link.ClientScene.Entities.Find(anchorId)!.GetComponent<TransformComponent>()!.WorldPosition = position;
    }

    private static TransformComponent? GetTransform(GameScene scene, Guid id) =>
        scene.Entities.Find(id)?.GetComponent<TransformComponent>();

    private static TransformComponent? TryGetTransform(GameObject? entity) =>
        entity?.GetComponent<TransformComponent>();

    private static bool IsServerAnchorAt(ClientLink link, Guid anchorId, Vector2 expected)
    {
        var transform = GetTransform(link.ServerScene, anchorId);
        return transform != null && WithinTolerance(transform.WorldPosition, expected);
    }

    /// <summary>Waits until the server world has adopted an owner client's anchor write.</summary>
    private static Task TickUntilAdoptedAsync(ClientLink link, Guid anchorId, Vector2 expected) =>
        TickUntilAsync(
            $"the server to adopt the anchor at ({expected.X}, {expected.Y})",
            () => IsServerAnchorAt(link, anchorId, expected),
            link.ServerHost, link.ClientHost);

    /// <summary>
    /// Pumps a bounded number of frame rounds without a condition — used
    /// before asserting that something did NOT happen (an absence can never
    /// be waited for).
    /// </summary>
    private static async Task PumpAsync(int rounds, params GameHost[] hosts)
    {
        for(int i = 0; i < rounds; i++)
        {
            foreach(var host in hosts)
                host.RunFrames(3, FrameDelta);
            await Task.Delay(10);
        }
    }

    private static async Task TickUntilAsync(string because, Func<bool> condition, params GameHost[] hosts)
    {
        var deadline = DateTime.UtcNow + TickTimeout;
        while(!condition() && DateTime.UtcNow < deadline)
        {
            foreach(var host in hosts)
                host.RunFrames(3, FrameDelta);
            await Task.Delay(15);
        }

        Assert.True(condition(), $"Timed out after {TickTimeout.TotalSeconds:0.#}s waiting for {because}.");
    }

    private static bool WithinTolerance(Vector2 expected, Vector2 actual) =>
        MathF.Abs(expected.X - actual.X) <= Tolerance && MathF.Abs(expected.Y - actual.Y) <= Tolerance;

    private static bool WithinTolerance(float expected, float actual) =>
        MathF.Abs(expected - actual) <= Tolerance;

    private static void AssertWithinTolerance(Vector2 expected, Vector2 actual) =>
        Assert.True(WithinTolerance(expected, actual), $"Expected vector {expected} within {Tolerance}, got {actual}.");
}
