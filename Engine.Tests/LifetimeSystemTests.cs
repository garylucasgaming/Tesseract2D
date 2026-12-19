using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Doc 35 §4.5: <see cref="LifetimeComponent"/> / <see cref="LifetimeSystem"/>
/// — countdown, deferred expiry (events fire and destroys run after the scan,
/// never mid-iteration), expiry actions and restart semantics. No pooling.
/// </summary>
public sealed class LifetimeSystemTests
{
    private const float DeltaTime = 0.1f;

    private static (GameScene Scene, GameObject Entity, LifetimeComponent Lifetime) CreateScene(
        float seconds, LifetimeExpiryAction action = LifetimeExpiryAction.DestroyEntity)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var entity = scene.Spawn("Fx", 0f, 0f);
        var lifetime = entity.AddComponent<LifetimeComponent>();
        lifetime.Seconds = seconds;
        lifetime.ExpiryAction = action;
        return (scene, entity, lifetime);
    }

    [Fact]
    public void CountdownTicksThenDestroysTheEntityExactlyAtExpiry()
    {
        var (scene, entity, lifetime) = CreateScene(seconds: 0.35f);
        var expiredCount = 0;
        lifetime.Expired += () => expiredCount++;

        scene.Update(DeltaTime, playModeActive: true); // 0.1
        scene.Update(DeltaTime, playModeActive: true); // 0.2
        scene.Update(DeltaTime, playModeActive: true); // 0.3
        Assert.False(lifetime.IsExpired);
        Assert.False(entity._isDestroyed);
        Assert.Equal(0.3f, lifetime.Elapsed, 3);
        Assert.Equal(0.05f, lifetime.Remaining, 3);
        Assert.Equal(0, expiredCount);

        scene.Update(DeltaTime, playModeActive: true); // 0.4 ≥ 0.35 → expiry

        Assert.Equal(1, expiredCount);
        Assert.True(lifetime.IsExpired);
        Assert.True(entity._isDestroyed); // deferred destroy ran after the event
    }

    [Fact]
    public void ExpiryIsDeferredHandlersObserveConsistentStateAndLaterEntitiesStillExpire()
    {
        // Both expiring entities live in ONE scene so they queue in the same
        // deferred expiry pass.
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var first = scene.Spawn("Fx1", 0f, 0f);
        var firstLifetime = first.AddComponent<LifetimeComponent>();
        firstLifetime.Seconds = 0.1f;
        var second = scene.Spawn("Fx2", 0f, 0f);
        var secondLifetime = second.AddComponent<LifetimeComponent>();
        secondLifetime.Seconds = 0.1f;

        var secondExpiredCount = 0;
        secondLifetime.Expired += () => secondExpiredCount++;

        bool sawExpiredFlagInsideHandler = false;
        firstLifetime.Expired += () =>
        {
            // Deferred: the handler runs after the scan, so the component is
            // already marked expired and the sibling teardown is still queued.
            sawExpiredFlagInsideHandler = firstLifetime.IsExpired;
            second.Destroy(); // reentrancy stress: destroy a queued sibling
        };

        scene.Update(DeltaTime, playModeActive: true);

        Assert.True(sawExpiredFlagInsideHandler);

        // The sibling's event STILL fired (its destroy was skipped because the
        // handler had already destroyed it).
        Assert.Equal(1, secondExpiredCount);
        Assert.True(first._isDestroyed);
        Assert.True(second._isDestroyed);
    }

    [Fact]
    public void FireEventActionStopsCountingUntilRestart()
    {
        var (scene, entity, lifetime) = CreateScene(seconds: 0.1f, action: LifetimeExpiryAction.FireEvent);
        var expiredCount = 0;
        lifetime.Expired += () => expiredCount++;

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, expiredCount);
        Assert.False(entity._isDestroyed); // FireEvent keeps the entity alive
        Assert.True(lifetime.IsExpired);
        Assert.Equal(0f, lifetime.Remaining);

        // Expired components stop counting: no repeat expiry events.
        scene.Update(DeltaTime, playModeActive: true);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, expiredCount);

        // Restart re-arms the countdown without a disable/enable round-trip.
        lifetime.Restart();
        Assert.False(lifetime.IsExpired);
        Assert.Equal(0f, lifetime.Elapsed);
        Assert.Equal(0.1f, lifetime.Remaining, 3);

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(2, expiredCount);
        Assert.False(entity._isDestroyed);
    }

    [Fact]
    public void ReEnablingStartsAFreshCountdown()
    {
        var (scene, entity, lifetime) = CreateScene(seconds: 0.5f);
        var expiredCount = 0;
        lifetime.Expired += () => expiredCount++;

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(0.1f, lifetime.Elapsed, 3);

        lifetime.isEnabled = false;
        scene.Update(DeltaTime, playModeActive: true);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(0.1f, lifetime.Elapsed, 3); // disabled → frozen

        lifetime.isEnabled = true; // re-enable restarts the countdown from zero
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(0.1f, lifetime.Elapsed, 3);
        Assert.Equal(0, expiredCount);
        Assert.False(entity._isDestroyed);
    }

    [Fact]
    public void PausedSceneDoesNotTickLifetime()
    {
        var (scene, _, lifetime) = CreateScene(seconds: 0.1f);
        lifetime.Expired += () => Assert.Fail("paused scene must not tick lifetimes");

        scene.Update(DeltaTime, playModeActive: false);
        Assert.Equal(0f, lifetime.Elapsed);
        Assert.False(lifetime.IsExpired);
    }
}
