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
/// Loopback integration tests for client-side prediction with reconciliation
/// (Networking-Plan Phase 3 item 14): locally-owned PlayerOwner objects no
/// longer take every incoming server snapshot value — within
/// <see cref="NetworkComponentSystem.CorrectionEpsilon"/> the local prediction
/// stands, the server echoing a recently-sent local value is suppressed, and a
/// genuine divergence corrects (snap, or lerp for
/// <c>[Sync(Interpolate = true)]</c> properties). Server-owned objects keep
/// the unconditional apply. Reuses the two-client loopback helpers from
/// <see cref="NetworkOwnershipTests"/>.
/// </summary>
public sealed class NetworkPredictionTests
{
    private const float Tolerance = 1e-3f;
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Test-only probe with an interpolation-opted-in [Sync] property, so the
    /// lerp variant of the correction rule can be exercised end to end.
    /// </summary>
    public sealed class PredictionProbeComponent : global::Engine.Core.ECS.GameComponent
    {
        [Sync(Interpolate = true)]
        public float Scalar { get; set; }
    }

    [Fact]
    public async Task OwnerRapidLocalWritesSurviveBetweenSnapshotsAndConverge()
    {
        var link = await NetworkOwnershipTests.ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = NetworkOwnershipTests.CreateOwnerProbe(link.ServerScene, new Vector2(100.5f, -42.25f), 1.25f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));

            await NetworkOwnershipTests.TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);

            // Rapid local writes ("prediction"): several values in sequence,
            // far apart, each asserted to still be the local value after a
            // full pump — a 20 Hz snapshot must not stomp them back toward
            // the server's delayed state.
            var writes = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(40f, -9f),
                new Vector2(-17f, 63f),
            };
            var ownerEntity = () => link.ClientAScene.Entities.Find(serverEntity.Id);
            foreach(var write in writes)
            {
                NetworkOwnershipTests.TryGetTransform(ownerEntity())!.WorldPosition = write;
                await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
                var afterPump = NetworkOwnershipTests.TryGetTransform(ownerEntity())!.WorldPosition;
                Assert.True(NetworkOwnershipTests.WithinTolerance(write, afterPump),
                    $"the local prediction was stomped by a snapshot: wrote {write}, read {afterPump}.");
            }

            var final = writes[^1];

            // No-stomp window: after the last write, keep pumping WITHOUT any
            // further local write — the owner's value must survive the
            // snapshots that are still in flight until the server adopts it.
            for(int i = 0; i < 8; i++)
            {
                foreach(var host in new[] { link.ServerHost, link.ClientAHost, link.ClientBHost })
                    host.RunFrames(3, 1f / 60f);
                var prediction = NetworkOwnershipTests.TryGetTransform(ownerEntity())!.WorldPosition;
                Assert.True(NetworkOwnershipTests.WithinTolerance(final, prediction),
                    $"the prediction did not survive the snapshot window: expected {final}, got {prediction}.");
            }

            // Convergence: the server adopts the final local write via
            // ClientSync and rebroadcasts it to the other client.
            await NetworkOwnershipTests.TickUntilAsync(
                "the server world and client B to adopt the final local write",
                () =>
                {
                    var serverTransform = NetworkOwnershipTests.TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id));
                    var otherTransform = NetworkOwnershipTests.TryGetTransform(link.ClientBScene.Entities.Find(serverEntity.Id));
                    return serverTransform != null
                           && NetworkOwnershipTests.WithinTolerance(serverTransform.WorldPosition, final)
                           && otherTransform != null
                           && NetworkOwnershipTests.WithinTolerance(otherTransform.WorldPosition, final);
                },
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            // Anti-ping-pong settle: more pumps with nothing written anywhere —
            // the loop must hold at the adopted value.
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
            AssertWithinTolerance(final, NetworkOwnershipTests.TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id))!.WorldPosition);
            AssertWithinTolerance(final, NetworkOwnershipTests.TryGetTransform(ownerEntity())!.WorldPosition);
            AssertWithinTolerance(final, NetworkOwnershipTests.TryGetTransform(link.ClientBScene.Entities.Find(serverEntity.Id))!.WorldPosition);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task OwnerBigDivergenceSnapsWithoutInterpolate()
    {
        var link = await NetworkOwnershipTests.ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = NetworkOwnershipTests.CreateOwnerProbe(link.ServerScene, new Vector2(100.5f, -42.25f), 1.25f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));

            await NetworkOwnershipTests.TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);

            // TransformComponent.WorldPosition carries a bare [Sync] (no
            // Interpolate): a big server-side divergence must snap the owner's
            // replica straight to the server value. The server re-asserts its
            // value every pump, mirroring an authoritative server that keeps
            // its state, so any stale in-flight ClientSync from the owner
            // cannot permanently override it.
            var target = new Vector2(130.5f, -12.25f);
            var serverTransform = NetworkOwnershipTests.TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id))!;
            var ownerEntity = () => link.ClientAScene.Entities.Find(serverEntity.Id);
            await TickUntilWithActionAsync(
                "the owner client to snap to the diverged server value",
                () => serverTransform.WorldPosition = target,
                () =>
                {
                    var predicted = NetworkOwnershipTests.TryGetTransform(ownerEntity());
                    return predicted != null && NetworkOwnershipTests.WithinTolerance(predicted.WorldPosition, target);
                },
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
            AssertWithinTolerance(target, NetworkOwnershipTests.TryGetTransform(ownerEntity())!.WorldPosition);
            AssertWithinTolerance(target, serverTransform.WorldPosition);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task OwnerBigDivergenceLerpsWithInterpolate()
    {
        var link = await NetworkOwnershipTests.ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            var serverEntity = CreateLerpProbe(link.ServerScene, 1f);
            Assert.True(link.ServerSession.SetObjectOwner(serverEntity, link.PeerA));

            await NetworkOwnershipTests.TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);

            // A 1 s lerp window makes "lerp, don't snap" observable: the owner
            // replica must be strictly between the local start value and the
            // server value while the correction is in flight.
            link.ClientASession.Replication.CorrectionLerpSeconds = 1f;

            const float target = 50f;
            var serverProbe = GetLerpProbe(link.ServerScene.Entities.Find(serverEntity.Id))!;
            var ownerEntity = () => link.ClientAScene.Entities.Find(serverEntity.Id);
            await TickUntilWithActionAsync(
                "the owner client correction to begin lerping toward the server value",
                () => serverProbe.Scalar = target,
                () => GetLerpProbe(ownerEntity())!.Scalar > 5f,
                link.ServerHost, link.ClientAHost, link.ClientBHost);
            var inFlight = GetLerpProbe(ownerEntity())!.Scalar;
            Assert.True(inFlight < 49f,
                $"expected a correction lerp in flight between 1 and {target}, got {inFlight} (snapped instead of lerped).");

            await TickUntilWithActionAsync(
                "the owner client lerp to settle on the server value",
                () => serverProbe.Scalar = target,
                () => MathF.Abs(GetLerpProbe(ownerEntity())!.Scalar - target) <= Tolerance,
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            // Anti-ping-pong settle: the post-correction value flows back
            // through ClientSync, the server adopts it, and nothing oscillates.
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
            Assert.Equal(target, GetLerpProbe(ownerEntity())!.Scalar, Tolerance);
            Assert.Equal(target, serverProbe.Scalar, Tolerance);
        }
        finally
        {
            link.Teardown();
        }
    }

    [Fact]
    public async Task ServerOwnedObjectCorrectionIsInstantAndUnconditional()
    {
        var link = await NetworkOwnershipTests.ConnectTwoClientsAsync(GetFreeUdpPort());
        try
        {
            // Server-owned (default ownership, no grant): the client applies
            // every snapshot value unconditionally — no epsilon, no prediction.
            var serverEntity = CreateServerOwnedProbe(link.ServerScene, new Vector2(5f, 5f));

            await NetworkOwnershipTests.TickUntilAsync(
                "both clients to receive the spawn packet",
                () => link.ClientAScene.Entities.Find(serverEntity.Id) != null
                      && link.ClientBScene.Entities.Find(serverEntity.Id) != null,
                link.ServerHost, link.ClientAHost, link.ClientBHost);
            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);

            var target = new Vector2(-80f, 120f);
            var serverTransform = NetworkOwnershipTests.TryGetTransform(link.ServerScene.Entities.Find(serverEntity.Id))!;
            await TickUntilWithActionAsync(
                "both clients to apply the server-owned correction",
                () => serverTransform.WorldPosition = target,
                () =>
                {
                    var onA = NetworkOwnershipTests.TryGetTransform(link.ClientAScene.Entities.Find(serverEntity.Id));
                    var onB = NetworkOwnershipTests.TryGetTransform(link.ClientBScene.Entities.Find(serverEntity.Id));
                    return onA != null && NetworkOwnershipTests.WithinTolerance(onA.WorldPosition, target)
                           && onB != null && NetworkOwnershipTests.WithinTolerance(onB.WorldPosition, target);
                },
                link.ServerHost, link.ClientAHost, link.ClientBHost);

            await PumpFramesAsync(link.ServerHost, link.ClientAHost, link.ClientBHost);
            AssertWithinTolerance(target, NetworkOwnershipTests.TryGetTransform(link.ClientAScene.Entities.Find(serverEntity.Id))!.WorldPosition);
            AssertWithinTolerance(target, NetworkOwnershipTests.TryGetTransform(link.ClientBScene.Entities.Find(serverEntity.Id))!.WorldPosition);
        }
        finally
        {
            link.Teardown();
        }
    }

    // ====================================================
    // Helpers
    // ====================================================

    private static GameObject CreateLerpProbe(GameScene scene, float scalar)
    {
        var entity = new GameObject { Name = "LerpProbe", ContextScene = scene };
        entity.AddComponent(new NetworkComponent
        {
            SyncedComponentTypeNames = new List<string> { nameof(PredictionProbeComponent) },
            Ownership = NetworkComponent.NetworkOwnership.PlayerOwner,
        });
        entity.AddComponent(new PredictionProbeComponent { Scalar = scalar });
        scene.Entities.AddEntity(entity);
        return entity;
    }

    private static GameObject CreateServerOwnedProbe(GameScene scene, Vector2 position)
    {
        var entity = new GameObject { Name = "ServerOwnedProbe", ContextScene = scene };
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

    private static PredictionProbeComponent? GetLerpProbe(GameObject? entity) =>
        entity != null && entity.Components.TryGetValue(typeof(PredictionProbeComponent), out var raw)
        && raw is PredictionProbeComponent probe
            ? probe
            : null;

    private static int GetFreeUdpPort()
    {
        using var probe = new UdpClient(0, AddressFamily.InterNetwork);
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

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

    /// <summary>
    /// Like <see cref="NetworkOwnershipTests.TickUntilAsync"/>, but runs an
    /// action on every pump before the hosts tick — used to keep a server-side
    /// value asserted (an authoritative server that re-asserts its state), so
    /// a stale in-flight ClientSync from the owner cannot permanently override
    /// the diverged server value under test.
    /// </summary>
    private static async Task TickUntilWithActionAsync(string because, Action eachPump, Func<bool> condition,
        params GameHost[] hosts)
    {
        var deadline = DateTime.UtcNow + TickTimeout;
        while(!condition() && DateTime.UtcNow < deadline)
        {
            eachPump();
            foreach(var host in hosts)
                host.RunFrames(3, 1f / 60f);
            await Task.Delay(15);
        }

        Assert.True(condition(), $"Timed out after {TickTimeout.TotalSeconds:0.#}s waiting for {because}.");
    }

    private static bool WithinTolerance(Vector2 expected, Vector2 actual) =>
        MathF.Abs(expected.X - actual.X) <= Tolerance && MathF.Abs(expected.Y - actual.Y) <= Tolerance;

    private static void AssertWithinTolerance(Vector2 expected, Vector2 actual) =>
        Assert.True(WithinTolerance(expected, actual),
            $"Expected vector {expected} within {Tolerance}, got {actual}.");
}
