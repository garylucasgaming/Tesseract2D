using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Networking.Id;
using Engine.Networking.Replication;
using Engine.Networking.Transport;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Direct <see cref="NetworkComponentSystem"/> tests for two multiplayer jitter
/// fixes: tick-count-based send cadence (no skipped send tiers from frame-clock
/// drift) and receive-timestamped interpolation of remote (non-locally-owned)
/// replicated transforms.
/// </summary>
public sealed class NetworkInterpolationAndCadenceTests
{
    private const float Tolerance = 1e-3f;

    [Fact]
    public void ServerSnapshotCadenceSendsEveryTickAt20Hz()
    {
        var transport = new RecordingTransport();
        var (_, scene, _, replication) = CreateServer(transport, 20f);
        var entity = CreateProbe(scene, Vector2.Zero);
        var transform = entity.GetComponent<TransformComponent>()!;
        replication.AddConnection(new TransportConnectionId(1));

        for(int frame = 0; frame < 300; frame++)
        {
            transform.WorldPosition = new Vector2(frame, frame * 0.5f);
            replication.Update(1f / 60f);
        }

        int snapshots = transport.Sent.Count(IsSnapshot);
        Assert.InRange(snapshots, 95, 105); // 5 s x 20 Hz = 100 ticks
    }

    [Fact]
    public void ServerSnapshotCadenceSendsEveryTickAt30Hz()
    {
        var transport = new RecordingTransport();
        var (_, scene, _, replication) = CreateServer(transport, 30f);
        var entity = CreateProbe(scene, Vector2.Zero);
        var transform = entity.GetComponent<TransformComponent>()!;
        replication.AddConnection(new TransportConnectionId(1));

        for(int frame = 0; frame < 300; frame++)
        {
            transform.WorldPosition = new Vector2(frame, frame * 0.5f);
            replication.Update(1f / 60f);
        }

        int snapshots = transport.Sent.Count(IsSnapshot);
        Assert.InRange(snapshots, 143, 157); // 5 s x 30 Hz = 150 ticks
    }

    [Fact]
    public void SyncIntervalOverrideThrottlesInWholeTicks()
    {
        var transport = new RecordingTransport();
        var (_, scene, _, replication) = CreateServer(transport, 20f);
        var entity = CreateProbe(scene, Vector2.Zero);
        entity.GetComponent<NetworkComponent>()!.SyncIntervalOverride = 0.1f; // 2 ticks at 20 Hz
        var transform = entity.GetComponent<TransformComponent>()!;
        replication.AddConnection(new TransportConnectionId(1));

        for(int frame = 0; frame < 300; frame++)
        {
            transform.WorldPosition = new Vector2(frame, frame * 0.5f);
            replication.Update(1f / 60f);
        }

        int snapshots = transport.Sent.Count(IsSnapshot);
        Assert.InRange(snapshots, 45, 55); // 5 s x 10 Hz = 50 sends
    }

    [Fact]
    public void RemoteTransformSnapshotsInterpolateOnDelayedTimelineAndSnapOnTeleport()
    {
        var transport = new RecordingTransport();
        var host = NewHost();
        var scene = NewActiveScene(host, "Client");
        var ids = new NetworkIdManager();
        host.Runtime.Register(ids);
        var replication = new NetworkComponentSystem
        {
            TickRateHz = 20f,
        };
        host.Runtime.Register(replication);
        replication.Initialize();
        replication.BindScene(scene);
        replication.Configure(transport, NetworkRole.Client);

        var entity = CreateProbe(scene, Vector2.Zero);
        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.True(ids.Register(entity.Id, 1));

        // 20 Hz snapshots while the frame loop runs at 60 fps: positions
        // advance by 10 world units per replication tick.
        var sent = new List<(float Time, Vector2 Position)>();
        for(int frame = 0; frame <= 30; frame++)
        {
            if(frame % 3 == 0)
            {
                float sendTime = replication.ElapsedSeconds;
                var position = new Vector2((frame / 3) * 10f, 0f);
                sent.Add((sendTime, position));
                replication.HandleSnapshotBytes(default, BuildWorldPositionSnapshot(replication, 1, position));
            }
            replication.Update(1f / 60f);
        }

        // Render timeline sits two sync intervals (0.1 s) behind receive time:
        // the live transform must be the interpolated value at that delayed
        // instant, not the newest packet value (100).
        float sampleTime = replication.ElapsedSeconds - 0.1f;
        Vector2 expected = InterpolateSent(sent, sampleTime);
        Assert.True(NetworkOwnershipTests.WithinTolerance(expected, transform.WorldPosition),
            $"Expected delayed interpolated position {expected} at t={sampleTime:0.###}, got {transform.WorldPosition}.");
        Assert.True(Vector2.Distance(transform.WorldPosition, new Vector2(100f, 0f)) > 1f,
            "The remote transform must render behind the newest packet, not snap to it.");

        // A large jump is a teleport: snap immediately and restart the buffer.
        var teleport = new Vector2(5000f, -1000f);
        replication.HandleSnapshotBytes(default, BuildWorldPositionSnapshot(replication, 1, teleport));
        Assert.True(NetworkOwnershipTests.WithinTolerance(teleport, transform.WorldPosition),
            $"Teleport must snap to {teleport}, got {transform.WorldPosition}.");
    }

    // ====================================================
    // Helpers
    // ====================================================

    private static GameHost NewHost()
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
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

    private static (GameHost Host, GameScene Scene, NetworkIdManager Ids, NetworkComponentSystem Replication)
        CreateServer(RecordingTransport transport, float tickRateHz)
    {
        var host = NewHost();
        var scene = NewActiveScene(host, "Server");
        var ids = new NetworkIdManager();
        host.Runtime.Register(ids);
        var replication = new NetworkComponentSystem { TickRateHz = tickRateHz };
        host.Runtime.Register(replication);
        replication.Initialize();
        replication.BindScene(scene);
        replication.Configure(transport, NetworkRole.Server);
        return (host, scene, ids, replication);
    }

    private static GameObject CreateProbe(GameScene scene, Vector2 position)
    {
        var entity = new GameObject { Name = "NetProbe", ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(TransformComponent) },
        });
        entity.AddComponent(new TransformComponent
        {
            WorldPosition = position,
            Rotation = 0f,
            Scale = new Vector2(1f, 1f),
        });
        scene.Entities.AddEntity(entity);
        return entity;
    }

    private static bool IsSnapshot(byte[] packet) =>
        packet.Length > 0 && packet[0] == (byte)ReplicationPacketType.Snapshot;

    private static Vector2 InterpolateSent(List<(float Time, Vector2 Position)> sent, float sampleTime)
    {
        if(sampleTime <= sent[0].Time)
            return sent[0].Position;
        for(int i = 0; i < sent.Count - 1; i++)
        {
            var a = sent[i];
            var b = sent[i + 1];
            if(sampleTime < a.Time || sampleTime > b.Time)
                continue;
            float span = b.Time - a.Time;
            float t = span > 1e-6f ? (sampleTime - a.Time) / span : 1f;
            return Vector2.Lerp(a.Position, b.Position, t);
        }
        return sent[^1].Position;
    }

    private static byte[] BuildWorldPositionSnapshot(NetworkComponentSystem replication, ushort networkId, Vector2 position)
    {
        var schema = replication.Schemas.GetOrBuild(typeof(TransformComponent))!;
        int worldPositionIndex = -1;
        for(int i = 0; i < schema.Properties.Count; i++)
        {
            if(schema.Properties[i].Name == nameof(TransformComponent.WorldPosition))
            {
                worldPositionIndex = i;
                break;
            }
        }
        Assert.True(worldPositionIndex >= 0);

        int maskLength = (schema.Properties.Count + 7) >> 3;
        var mask = new byte[maskLength];
        mask[worldPositionIndex >> 3] |= (byte)(1 << (worldPositionIndex & 7));

        var writer = new SnapshotWriter();
        writer.WriteByte((byte)ReplicationPacketType.Snapshot);
        writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        writer.WriteVarintFixed(1, 2); // object count (2-byte padded varint)
        writer.WriteVarint(networkId);
        writer.WriteVarintFixed(1, 2); // component count (2-byte padded varint)
        writer.WriteVarint(schema.WireTypeId);
        writer.WriteVarint((uint)mask.Length);
        for(int i = 0; i < mask.Length; i++)
            writer.WriteByte(mask[i]);
        writer.WriteVector2(position);
        return writer.ToArray();
    }

    private sealed class RecordingTransport : ITransport
    {
#pragma warning disable CS0067
        public event Action<TransportConnectionId>? PeerConnected;
        public event Action<TransportConnectionId, TransportDisconnectReason>? PeerDisconnected;
        public event Action<TransportConnectionId, DeliveryMode, byte[]>? DataReceived;
#pragma warning restore CS0067

        public readonly List<byte[]> Sent = new();

        public void StartHost(int port, string? connectionKey = null) { }
        public void Connect(string host, int port, string? connectionKey = null) { }
        public void Disconnect(TransportConnectionId connection) { }

        public void Send(TransportConnectionId connection, ReadOnlySpan<byte> data, DeliveryMode mode = DeliveryMode.ReliableOrdered) =>
            Sent.Add(data.ToArray());

        public void Poll() { }
        public void Shutdown() { }
    }
}
