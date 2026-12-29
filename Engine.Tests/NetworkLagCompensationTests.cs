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
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Lag-compensation tests (Networking-Plan Phase 3 item 15): the server's
/// 20 Hz replication sweep records timestamped transform snapshots into a
/// rolling per-object history before any dirty-compare runs, and
/// <see cref="NetworkComponentSystem.TryGetHistoricalTransform"/> interpolates
/// between the two bracketing entries for hit checks. History is server-side
/// only — a client lookup always fails — and despawn drops it.
///
/// The motion tests drive the server head with single-frame pumps
/// (<see cref="FrameDelta"/> each) and set positions from the system's own
/// replication clock (<see cref="NetworkComponentSystem.ElapsedSeconds"/>),
/// so the recorded entries lie on an exactly known line regardless of when
/// the accumulator fires each tick.
/// </summary>
public sealed class NetworkLagCompensationTests
{
    private const float Tolerance = 1e-3f;
    private const float FrameDelta = 1f / 60f;
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task HistoryQueryInterpolatesBetweenRecordedTicks()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(0f, 17.5f), 0.25f, new Vector2(1f, 2f));
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var replication = link.ServerSession.Replication;
            var transform = serverEntity.GetComponent<TransformComponent>()!;
            const float velocity = 40f; // world units per replication-clock second

            // Move the probe at a constant velocity on the server's own
            // replication clock: before each frame, set the position to
            // exactly velocity * (elapsed + one frame - motionStart). Every
            // entry the 20 Hz sweep records therefore lies on the line
            // x(t) = velocity * (t - motionStart), whatever instant the tick
            // accumulator fires on, so sampling any later instant must
            // interpolate back onto that same line.
            float motionStart = replication.ElapsedSeconds;
            for(int i = 0; i < 72; i++) // 1.2 s of server time ≈ 24 ticks
            {
                transform.WorldPosition = new Vector2(
                    velocity * (replication.ElapsedSeconds + FrameDelta - motionStart), 17.5f);
                link.ServerHost.RunFrames(1, FrameDelta);
            }

            transform.WorldPosition = new Vector2(
                velocity * (replication.ElapsedSeconds - motionStart), 17.5f);
            float startX = 0f;
            float endX = transform.WorldPosition.X;

            // 0.5 s ago sits strictly between the oldest retained entry and
            // the newest one (both deep inside the linear stretch), so the
            // lookup must interpolate: clamping to either end would miss the
            // expected value by ~20 units, far beyond the tolerance.
            Assert.True(replication.TryGetHistoricalTransform(guid, 0.5f, out var sample),
                "the server must hold history for a live, tracked object");

            float expectedX = endX - velocity * 0.5f;
            Assert.True(MathF.Abs(sample.Position.X - expectedX) <= Tolerance,
                $"Expected interpolated X {expectedX} (±{Tolerance}) 0.5 s ago, got {sample.Position.X} " +
                $"(motion ran {startX} -> {endX}).");
            AssertWithinTolerance(17.5f, sample.Position.Y);
            AssertWithinTolerance(0.25f, sample.Rotation);
            AssertWithinTolerance(1f, sample.Scale.X);
            AssertWithinTolerance(2f, sample.Scale.Y);

            // And the sample sits between the recorded trajectory endpoints.
            Assert.True(sample.Position.X > startX + 1f && sample.Position.X < endX - 1f,
                $"Interpolated X {sample.Position.X} must lie strictly between {startX} and {endX}.");
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task TryGetHistoricalPositionApiReturnsRewoundPositionNotLiveOne()
    {
        // API-level test for the lag-comp query seam (Networking-Plan gap 7):
        // the position-only overload — reachable through the session and
        // through the GameRuntime global-manager seam — samples the same ring
        // buffer and returns the historical position, not the live one.
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(0f, 5f), 0f, new Vector2(1f, 1f));
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var replication = link.ServerSession.Replication;
            var transform = serverEntity.GetComponent<TransformComponent>()!;
            const float velocity = 40f; // world units per replication-clock second
            float motionStart = replication.ElapsedSeconds;
            for(int i = 0; i < 72; i++) // 1.2 s of server time ≈ 24 ticks
            {
                transform.WorldPosition = new Vector2(
                    velocity * (replication.ElapsedSeconds + FrameDelta - motionStart), 5f);
                link.ServerHost.RunFrames(1, FrameDelta);
            }

            transform.WorldPosition = new Vector2(velocity * (replication.ElapsedSeconds - motionStart), 5f);
            float endX = transform.WorldPosition.X;
            Assert.True(link.ServerSession.Ids.TryGetId(guid, out ushort networkId));

            // Through the session pass-through.
            Assert.True(link.ServerSession.TryGetHistoricalPosition(networkId, 0.5f, out var rewound),
                "the server must hold history for a live, tracked object");
            float expectedX = endX - velocity * 0.5f;
            AssertWithinTolerance(expectedX, rewound.X);
            AssertWithinTolerance(5f, rewound.Y);
            Assert.True(MathF.Abs(rewound.X - endX) > 1f,
                $"The rewind query returned the live position ({rewound.X} ≈ {endX}) instead of the historical one ({expectedX}).");

            // Through the GameRuntime global-manager seam (Guid key).
            var viaRuntime = link.ServerHost.Runtime.GetManager<NetworkComponentSystem>()!;
            Assert.True(viaRuntime.TryGetHistoricalPosition(guid, 0.5f, out var rewoundByGuid));
            AssertWithinTolerance(expectedX, rewoundByGuid.X);
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task QueryOlderThanRetentionClampsToOldestRetainedEntry()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(3f, -8f), 0f, new Vector2(1f, 1f));
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            var replication = link.ServerSession.Replication;
            var transform = serverEntity.GetComponent<TransformComponent>()!;

            // Phase 1: a short move (0.4 s of server time). These entries must
            // be gone once the 1.0 s retention window has flushed them.
            for(int i = 0; i < 24; i++)
            {
                transform.WorldPosition = new Vector2(transform.WorldPosition.X + 1f, -8f);
                link.ServerHost.RunFrames(1, FrameDelta);
            }
            float endOfMoveX = transform.WorldPosition.X;

            // Phase 2: stay still for 2.25 s — every entry older than the
            // retention window (the whole move included) is pruned on record.
            for(int i = 0; i < 45; i++)
                link.ServerHost.RunFrames(3, FrameDelta);

            // A query far beyond retention clamps to the oldest retained entry
            // (a static-phase sample at endOfMoveX) instead of failing.
            Assert.True(replication.TryGetHistoricalTransform(guid, 5f, out var sample),
                "an older-than-retention query must clamp to the oldest entry, not fail");
            AssertWithinTolerance(new Vector2(endOfMoveX, -8f), sample.Position);

            // Proves the move's entries really were dropped: an unbounded
            // history would have clamped into (or interpolated) the move.
            Assert.True(MathF.Abs(sample.Position.X - 3f) > 1f,
                $"Clamped sample {sample.Position.X} must come from the static phase, not the move (3 -> {endOfMoveX}).");
        }
        finally
        {
            TearDown(link);
        }
    }

    [Fact]
    public async Task DespawnClearsHistory()
    {
        var link = ConnectHostAndClient(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateProbe(link.ServerScene, new Vector2(11f, 5f), 0f, new Vector2(1f, 1f));
            var guid = serverEntity.Id;

            await TickUntilAsync(
                "the client to receive the spawn packet and connect",
                () => link.ClientSession.IsClientConnected && link.ClientScene.Entities.Find(guid) != null,
                link.ServerHost, link.ClientHost);

            // ~1 s of server time so the sweep has filled the history.
            for(int i = 0; i < 20; i++)
                link.ServerHost.RunFrames(3, FrameDelta);

            var serverReplication = link.ServerSession.Replication;
            Assert.True(serverReplication.TryGetHistoricalTransform(guid, 0.2f, out _),
                "history must exist while the object lives on the server");

            // Documented behavior: history is server-side only — the client's
            // lookup never succeeds even while its replica exists.
            Assert.False(link.ClientSession.Replication.TryGetHistoricalTransform(guid, 0.2f, out _),
                "a client must never resolve historical transforms (server-side only)");

            // Despawn on the server; its prune path broadcasts the despawn and
            // drops the history in the same step. Waiting for the client's
            // replica to disappear proves the server prune ran.
            link.ServerScene.Entities.RemoveEntity(serverEntity);

            await TickUntilAsync(
                "the client to process the despawn (proving the server pruned)",
                () => link.ClientScene.Entities.Find(guid) == null,
                link.ServerHost, link.ClientHost);

            Assert.False(serverReplication.TryGetHistoricalTransform(guid, 0.2f, out _),
                "history must be cleared when the object despawns");

            // And it stays gone across further ticks.
            link.ServerHost.RunFrames(6, FrameDelta);
            Assert.False(serverReplication.TryGetHistoricalTransform(guid, 0.2f, out _));
        }
        finally
        {
            TearDown(link);
        }
    }

    // ====================================================
    // Loopback helpers (mirroring NetworkLoopbackTests' private setup)
    // ====================================================

    private sealed record LoopbackLink(
        int Port,
        GameHost ServerHost,
        GameHost ClientHost,
        GameScene ServerScene,
        GameScene ClientScene,
        NetworkSession ServerSession,
        NetworkSession ClientSession);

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
        var entity = new GameObject { Name = "LagCompProbe", ContextScene = scene };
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

    /// <summary>
    /// Pumps the server head (each frame advances the replication clock by
    /// <see cref="FrameDelta"/>) with small real-time delays until
    /// <paramref name="condition"/> holds. The timeout is the failure
    /// condition — it never substitutes for the assertion.
    /// </summary>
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

    private static void AssertWithinTolerance(Vector2 expected, Vector2 actual) =>
        Assert.True(MathF.Abs(expected.X - actual.X) <= Tolerance && MathF.Abs(expected.Y - actual.Y) <= Tolerance,
            $"Expected vector {expected} within {Tolerance}, got {actual}.");

    private static void AssertWithinTolerance(float expected, float actual) =>
        Assert.True(MathF.Abs(expected - actual) <= Tolerance,
            $"Expected {expected} within {Tolerance}, got {actual}.");
}
