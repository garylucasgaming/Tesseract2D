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
/// Loopback integration tests for the PlayerOwner ownership rules
/// (Networking-Plan Phase 2 item 10): a listen server, an owning client and a
/// second (non-owner) client, all real <see cref="GameHost"/>s on 127.0.0.1.
/// Covers the ownership grant (<see cref="NetworkSession.SetObjectOwner"/>),
/// the owner client's ClientSync channel (locally-written <c>[Sync]</c>
/// values adopted by the server and rebroadcast to the other client) and the
/// server's no-client-trust validation of ClientSync.
/// </summary>
public sealed class NetworkOwnershipTests
{
    private const float Tolerance = 1e-3f;
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task OwnerClientWritesPropagateThroughServerToOtherClients()
    {
        var link = await ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            // The server creates a PlayerOwner object and grants it to client A.
            var serverEntity = CreateOwnerProbe(link.ServerScene, new Vector2(100.5f, -42.25f), 1.25f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA),
                "SetObjectOwner must succeed while hosting");

            await TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            // The spawn packet carried the owner peer id to both clients.
            var ownerReplica = link.ClientAScene.Entities.Find(serverEntity.Id)!;
            var ownerComponent = ownerReplica.GetComponent<NetworkComponent>()!;
            Assert.Equal(NetworkComponent.NetworkOwnership.PlayerOwner, ownerComponent.Ownership);
            Assert.Equal(link.PeerA.Value, ownerComponent.OwnerPeerId);
            var otherComponent = link.ClientBScene.Entities.Find(serverEntity.Id)!.GetComponent<NetworkComponent>()!;
            Assert.Equal(link.PeerA.Value, otherComponent.OwnerPeerId);

            // The owner client writes its replica — the "prediction" half of
            // the ownership rule. Nothing needs to unblock it.
            var ownerTransform = ownerReplica.GetComponent<TransformComponent>()!;
            ownerTransform.WorldPosition = new Vector2(11.5f, -7.25f);
            ownerTransform.Rotation = 0.5f;

            // The server world adopts the owner's values, and the server's
            // snapshot rebroadcast carries them to client B.
            await TickUntilAsync(
                "the server world and client B to adopt the owner's write",
                () =>
                {
                    var serverTransform = TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id));
                    var otherTransform = TryGetTransform(link.ClientBScene.Entities.Find(serverEntity.Id));
                    return serverTransform != null
                        && WithinTolerance(serverTransform.WorldPosition, new Vector2(11.5f, -7.25f))
                        && WithinTolerance(serverTransform.Rotation, 0.5f)
                        && otherTransform != null
                        && WithinTolerance(otherTransform.WorldPosition, new Vector2(11.5f, -7.25f))
                        && WithinTolerance(otherTransform.Rotation, 0.5f);
                },
                link.ServerHost, link.ClientAHost, link.ClientBHost);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task NonOwnerClientSyncIsDroppedAndServerValueUnchanged()
    {
        var link = await ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateOwnerProbe(link.ServerScene, new Vector2(100.5f, -42.25f), 1.25f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));

            await TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            // Client B (not the owner) forges a ClientSync packet for the
            // object, exactly as the replication system would encode it, and
            // feeds it to the server's receive path with its own connection
            // id as the sender.
            byte[] forged = ForgeClientSyncForWorldPosition(
                link, serverEntity.Id, new Vector2(999f, 999f));
            var diagnostics = new List<string>();
            link.ServerSession.Replication.DiagnosticRaised += diagnostics.Add;

            link.ServerSession.Replication.HandleClientSyncBytes(link.PeerB, forged);

            // The server validates sender connection id == OwnerPeerId and
            // drops the whole packet with a bounded diagnostic.
            Assert.Contains(diagnostics, message =>
                message.Contains("Dropped ClientSync") && message.Contains(link.PeerB.Value.ToString()));

            // The authoritative value is untouched, also after further
            // frames (nothing to rebroadcast, nothing adopted).
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
            var serverTransform = TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id))!;
            AssertWithinTolerance(new Vector2(100.5f, -42.25f), serverTransform.WorldPosition);
            AssertWithinTolerance(1.25f, serverTransform.Rotation);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task OwnerWritableFieldFlowsThroughClientSyncAndServerAuthFieldSurvives()
    {
        // End-to-end enforcement: the owner client's write to its writable
        // field (and its owner-writable transform) is adopted by the server;
        // a local write to a bare-[Sync] (server-authoritative) field on the
        // same PlayerOwner object never leaves the client — the ClientSync
        // send path only encodes OwnerWritable fields.
        var link = await ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateMixedAuthorityProbe(link.ServerScene);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));

            await TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            var ownerReplica = link.ClientAScene.Entities.Find(serverEntity.Id)!;
            var ownerProbe = ownerReplica.GetComponent<OwnerWritableProbeComponent>();
            Assert.NotNull(ownerProbe);

            // Writable field: the legitimate prediction-style write.
            ownerProbe!.Stamina = 77;
            // Server-authoritative field: a client must not be able to push
            // this through, even by writing its own replica.
            ownerProbe.Ammo = 0;
            ownerReplica.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(70.5f, 80.25f);

            await TickUntilAsync(
                "the server world to adopt the owner-writable field",
                () => link.ServerScene.Entities.Find(serverEntity.Id)?
                          .GetComponent<OwnerWritableProbeComponent>()?.Stamina == 77,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            var serverProbe = link.ServerScene.Entities.Find(serverEntity.Id)!
                .GetComponent<OwnerWritableProbeComponent>()!;
            Assert.Equal(77, serverProbe.Stamina);
            Assert.Equal(30, serverProbe.Ammo);

            // The owner-writable transform is adopted as before (movement /
            // prediction reconciliation keep working).
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
            var serverTransform = TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id))!;
            AssertWithinTolerance(new Vector2(70.5f, 80.25f), serverTransform.WorldPosition);
            Assert.Equal(30, serverProbe.Ammo);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task ForgedClientSyncCannotWriteServerAuthoritativeFields()
    {
        // Receive-side enforcement: a hand-encoded ClientSync (what a hostile
        // client would send) carrying both a writable and a server-
        // authoritative field applies the writable one, ignores the other, and
        // reports it through the throttled diagnostic channel.
        var link = await ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateMixedAuthorityProbe(link.ServerScene);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);

            var schema = link.ServerSession.Replication.Schemas.ResolveByName(nameof(OwnerWritableProbeComponent));
            Assert.NotNull(schema);
            int staminaIndex = IndexOfProperty(schema!, "Stamina");
            int ammoIndex = IndexOfProperty(schema!, "Ammo");
            Assert.True(staminaIndex >= 0 && ammoIndex >= 0);

            var diagnostics = new List<string>();
            link.ServerSession.Replication.DiagnosticRaised += diagnostics.Add;

            byte[] forged = ForgeClientSync(link, serverEntity.Id, nameof(OwnerWritableProbeComponent),
                (ammoIndex, writer => writer.WriteInt32(0)),
                (staminaIndex, writer => writer.WriteInt32(55)));
            link.ServerSession.Replication.HandleClientSyncBytes(link.PeerA, forged);

            var serverProbe = serverEntity.GetComponent<OwnerWritableProbeComponent>()!;
            Assert.Equal(55, serverProbe.Stamina);
            Assert.Equal(30, serverProbe.Ammo);
            Assert.Contains(diagnostics, message =>
                message.Contains("without OwnerWritable") && message.Contains("Ammo"));
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task ClientSyncToObjectWithoutWritableFieldsIsRejected()
    {
        // A PlayerOwner object with no OwnerWritable field anywhere is fully
        // server-authoritative despite its position: the whole ClientSync
        // packet is dropped with the standard ownership-rejection diagnostic.
        var link = await ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = new GameObject { Name = "AuthOnlyProbe", ContextScene = link.ServerScene };
            serverEntity.AddComponent(new NetworkComponent
            {
                SyncedComponentTypeNames = new List<string> { nameof(RpcProbeComponent) },
                Ownership = NetworkComponent.NetworkOwnership.PlayerOwner,
            });
            serverEntity.AddComponent(new RpcProbeComponent());
            link.ServerScene.Entities.AddEntity(serverEntity);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);

            var schema = link.ServerSession.Replication.Schemas.ResolveByName(nameof(RpcProbeComponent));
            Assert.NotNull(schema);
            int messageIndex = IndexOfProperty(schema!, "LastMessage");
            Assert.True(messageIndex >= 0);

            var diagnostics = new List<string>();
            link.ServerSession.Replication.DiagnosticRaised += diagnostics.Add;

            byte[] forged = ForgeClientSync(link, serverEntity.Id, nameof(RpcProbeComponent),
                (messageIndex, writer => writer.WriteString("forged")));
            link.ServerSession.Replication.HandleClientSyncBytes(link.PeerA, forged);

            Assert.Equal("", serverEntity.GetComponent<RpcProbeComponent>()!.LastMessage);
            Assert.Contains(diagnostics, message =>
                message.Contains("Dropped ClientSync") && message.Contains("no OwnerWritable fields"));
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public void SetObjectOwnerRequiresHosting()
    {
        var host = NewHost();
        try
        {
            var scene = NewActiveScene(host, "Solo");
            var session = new NetworkSession(host);
            var entity = new GameObject { Name = "Unowned", ContextScene = scene };
            entity.AddComponent(new NetworkComponent());
            scene.Entities.AddEntity(entity);

            Assert.False(session.SetObjectOwner(entity, new TransportConnectionId(3)));
            Assert.Null(entity.GetComponent<NetworkComponent>()!.OwnerPeerId);
        }
        finally
        {
            host.Shutdown();
        }
    }

    // ====================================================
    // Helpers
    // ====================================================

    internal sealed record TwoClientLink(
        int Port,
        GameHost ServerHost,
        GameHost ClientAHost,
        GameHost ClientBHost,
        GameScene ServerScene,
        GameScene ClientAScene,
        GameScene ClientBScene,
        NetworkSession ServerSession,
        NetworkSession ClientASession,
        NetworkSession ClientBSession,
        TransportConnectionId PeerA,
        TransportConnectionId PeerB)
    {
        public void Teardown()
        {
            try { ServerSession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { ClientASession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { ClientBSession.DisconnectAll(); } catch { /* teardown best effort */ }
            try { ServerHost.Shutdown(); } catch { /* teardown best effort */ }
            try { ClientAHost.Shutdown(); } catch { /* teardown best effort */ }
            try { ClientBHost.Shutdown(); } catch { /* teardown best effort */ }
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

    /// <summary>
    /// Hosts a session and connects two real clients sequentially, waiting
    /// for each to be fully connected (server-side PeerAssignment received)
    /// before the next connects. The peers' server-side connection ids — the
    /// ownership identities — are read from each client's PeerAssignment
    /// packet, so the test never depends on connection arrival order.
    /// </summary>
    internal static async Task<TwoClientLink> ConnectTwoClientsAsync(int port)
    {
        var serverHost = NewHost();
        var serverScene = NewActiveScene(serverHost, "Server");
        var serverSession = NetworkSession.Host(serverHost, port);

        var clientAHost = NewHost();
        var clientAScene = NewActiveScene(clientAHost, "ClientA");
        var clientASession = NetworkSession.Connect(clientAHost, "127.0.0.1", port);

        await TickUntilStaticAsync(
            "client A to connect and receive its peer assignment",
            () => clientASession.IsClientConnected && clientASession.AssignedPeerId != null,
            serverHost, clientAHost);
        var peerA = new TransportConnectionId(clientASession.AssignedPeerId!.Value);

        var clientBHost = NewHost();
        var clientBScene = NewActiveScene(clientBHost, "ClientB");
        var clientBSession = NetworkSession.Connect(clientBHost, "127.0.0.1", port);

        await TickUntilStaticAsync(
            "client B to connect and receive its peer assignment",
            () => clientBSession.IsClientConnected && clientBSession.AssignedPeerId != null,
            serverHost, clientAHost, clientBHost);
        var peerB = new TransportConnectionId(clientBSession.AssignedPeerId!.Value);

        Assert.NotEqual(peerA, peerB);

        return new TwoClientLink(port, serverHost, clientAHost, clientBHost,
            serverScene, clientAScene, clientBScene, serverSession, clientASession, clientBSession,
            peerA, peerB);
    }

    internal static GameObject CreateOwnerProbe(GameScene scene, Vector2 position, float rotation)
    {
        var entity = new GameObject { Name = "OwnerProbe", ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(TransformComponent) },
            Ownership = NetworkComponent.NetworkOwnership.PlayerOwner,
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

    /// <summary>
    /// Hand-encodes a ClientSync packet (the exact wire layout the client's
    /// own tick produces) that sets one object's WorldPosition, for use as a
    /// spoofed input to the server's receive path.
    /// </summary>
    private static byte[] ForgeClientSyncForWorldPosition(
        TwoClientLink link, Guid entityGuid, Vector2 forgedPosition)
    {
        var schema = link.ServerSession.Replication.Schemas.ResolveByName(nameof(TransformComponent));
        Assert.NotNull(schema);
        int positionIndex = -1;
        for(int i = 0; i < schema!.Properties.Count; i++)
        {
            if(schema.Properties[i].Name == "WorldPosition")
            {
                positionIndex = i;
                break;
            }
        }
        Assert.True(positionIndex >= 0, "TransformComponent must sync a WorldPosition property.");

        Assert.True(link.ServerSession.Ids.TryGetId(entityGuid, out ushort networkId),
            "the server must have assigned a wire id to the probed object");

        var writer = new SnapshotWriter();
        writer.WriteByte((byte)ReplicationPacketType.ClientSync);
        writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        writer.WriteVarintFixed(1, 2); // objectCount
        writer.WriteVarint(networkId);
        writer.WriteVarintFixed(1, 2); // componentCount
        writer.WriteVarint(schema.WireTypeId);

        int maskByteCount = (schema.Properties.Count + 7) >> 3;
        writer.WriteVarint((uint)maskByteCount);
        for(int i = 0; i < maskByteCount; i++)
            writer.WriteByte(0);
        writer.OverwriteByte(writer.Length - maskByteCount + (positionIndex >> 3),
            (byte)(1 << (positionIndex & 7)));
        writer.WriteVector2(forgedPosition);
        return writer.ToArray();
    }

    internal static TransformComponent? TryGetTransform(GameObject? entity) =>
        entity != null
        && entity.Components.TryGetValue(typeof(TransformComponent), out var raw)
        && raw is TransformComponent transform
            ? transform
            : null;

    /// <summary>
    /// A PlayerOwner probe that syncs both a writable field set (the
    /// owner-writable TransformComponent) and a bare-[Sync] server-
    /// authoritative field (OwnerWritableProbeComponent.Ammo), so the
    /// enforcement tests can cover both sides on one object.
    /// </summary>
    internal static GameObject CreateMixedAuthorityProbe(GameScene scene)
    {
        var entity = new GameObject { Name = "MixedAuthorityProbe", ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string>
            {
                nameof(TransformComponent),
                nameof(OwnerWritableProbeComponent),
            },
            Ownership = NetworkComponent.NetworkOwnership.PlayerOwner,
        });
        entity.AddComponent(new TransformComponent
        {
            WorldPosition = new Vector2(50f, 60f),
            Rotation = 0f,
            Scale = new Vector2(1f, 1f),
        });
        entity.AddComponent(new OwnerWritableProbeComponent());
        scene.Entities.AddEntity(entity);
        return entity;
    }

    private static int IndexOfProperty(ComponentSchema schema, string propertyName)
    {
        for(int i = 0; i < schema.Properties.Count; i++)
        {
            if(schema.Properties[i].Name == propertyName)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Hand-encodes a ClientSync packet (the exact wire layout the client's
    /// own tick produces) that sets arbitrary properties of one schema on one
    /// object, for use as a spoofed input to the server's receive path. Values
    /// are written in ascending property-index order, matching the apply loop.
    /// </summary>
    private static byte[] ForgeClientSync(
        TwoClientLink link, Guid entityGuid, string schemaName,
        params (int PropertyIndex, Action<SnapshotWriter> WriteValue)[] fields)
    {
        var schema = link.ServerSession.Replication.Schemas.ResolveByName(schemaName);
        Assert.NotNull(schema);
        Assert.True(link.ServerSession.Ids.TryGetId(entityGuid, out ushort networkId),
            "the server must have assigned a wire id to the probed object");

        var ordered = fields.OrderBy(field => field.PropertyIndex).ToArray();

        var writer = new SnapshotWriter();
        writer.WriteByte((byte)ReplicationPacketType.ClientSync);
        writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        writer.WriteVarintFixed(1, 2); // objectCount
        writer.WriteVarint(networkId);
        writer.WriteVarintFixed(1, 2); // componentCount
        writer.WriteVarint(schema!.WireTypeId);

        int maskByteCount = (schema.Properties.Count + 7) >> 3;
        var maskBytes = new byte[maskByteCount];
        foreach(var field in ordered)
            maskBytes[field.PropertyIndex >> 3] |= (byte)(1 << (field.PropertyIndex & 7));
        writer.WriteVarint((uint)maskByteCount);
        for(int i = 0; i < maskByteCount; i++)
            writer.WriteByte(maskBytes[i]);

        foreach(var field in ordered)
            field.WriteValue(writer);
        return writer.ToArray();
    }

    private static async Task TickUntilStaticAsync(string because, Func<bool> condition, params GameHost[] hosts)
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

    internal static async Task TickUntilAsync(string because, Func<bool> condition, params GameHost[] hosts) =>
        await TickUntilStaticAsync(because, condition, hosts);

    /// <summary>Pumps a bounded number of frames on every host (no wait condition).</summary>
    private static async Task PumpFramesAsync(params GameHost[] hosts)
    {
        for(int i = 0; i < 12; i++)
        {
            foreach(var host in hosts)
                host.RunFrames(3, 1f / 60f);
            await Task.Delay(15);
        }
    }

    internal static bool WithinTolerance(Vector2 expected, Vector2 actual) =>
        MathF.Abs(expected.X - actual.X) <= Tolerance && MathF.Abs(expected.Y - actual.Y) <= Tolerance;

    private static bool WithinTolerance(float expected, float actual) =>
        MathF.Abs(expected - actual) <= Tolerance;

    private static void AssertWithinTolerance(Vector2 expected, Vector2 actual) =>
        Assert.True(WithinTolerance(expected, actual),
            $"Expected vector {expected} within {Tolerance}, got {actual}.");

    private static void AssertWithinTolerance(float expected, float actual) =>
        Assert.True(WithinTolerance(expected, actual),
            $"Expected {expected} within {Tolerance}, got {actual}.");
}

/// <summary>
/// Public top-level test component (the replication type index scans exported
/// types only) used for OwnerWritable enforcement: <see cref="Ammo"/> carries a
/// bare <c>[Sync]</c> (server-authoritative even on a PlayerOwner object),
/// while <see cref="Stamina"/> is <c>[Sync(OwnerWritable = true)]</c>.
/// </summary>
public sealed class OwnerWritableProbeComponent : Engine.Core.ECS.GameComponent
{
    [Sync]
    public int Ammo { get; set; } = 30;

    [Sync(OwnerWritable = true)]
    public int Stamina { get; set; } = 100;
}
