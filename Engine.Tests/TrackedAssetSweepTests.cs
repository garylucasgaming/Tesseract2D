using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// BF35: the <see cref="TrackedContentManager"/> tracker (per-type counts,
/// estimated bytes, last access) and the host's scene-boundary mark/sweep.
/// Tests track stub instances through the <see cref="TrackedContentManager.Track"/>
/// seam — no GraphicsDevice or content files involved — and never touch the
/// user's saved projects.
/// </summary>
public class TrackedAssetSweepTests
{
    private sealed class TestServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class FakeAsset : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>A scene component that reports keys and records the sweep's release call.</summary>
    private sealed class StubAssetUser : GameComponent, IAssetUser
    {
        public List<string> Keys { get; } = new();
        public bool Released { get; private set; }

        public IEnumerable<string> EnumerateAssetKeys() => Keys;

        public void ReleaseLoadedAssets() => Released = true;
    }

    private static (TrackedContentManager Tracker, FakeAsset Goblin, FakeAsset Jump, FakeAsset Font) NewTracker()
    {
        var tracker = new TrackedContentManager(new TestServiceProvider(), "Content");
        var goblin = new FakeAsset();
        var jump = new FakeAsset();
        var font = new FakeAsset();
        tracker.Track("Textures/Enemies/goblin", typeof(Texture2D), goblin);
        tracker.Track("Audio/sfx/jump", typeof(SoundEffect), jump);
        tracker.Track("Fonts/Debug", typeof(SpriteFont), font);
        return (tracker, goblin, jump, font);
    }

    private static FakeAsset InstanceOf(TrackedContentManager tracker, string key) =>
        Assert.IsType<FakeAsset>(tracker.TrackedAssets.Single(asset => asset.Key == key).Instance);

    [Fact]
    public void TrackRecordsKeyTypeAndEstimatedBytes()
    {
        var (tracker, _, _, _) = NewTracker();

        Assert.Equal(3, tracker.TrackedAssets.Count);
        Assert.True(tracker.HasTrackedAssets);
        Assert.True(tracker.TotalApproxBytes > 0);

        var goblin = tracker.TrackedAssets.Single(asset => asset.Key == "textures/enemies/goblin");
        Assert.Equal(typeof(Texture2D), goblin.AssetType);
        Assert.True(goblin.ApproxBytes > 0);
        Assert.True(goblin.LastAccessUtc <= DateTime.UtcNow);
    }

    [Fact]
    public void RepeatTrackRefreshesInsteadOfDuplicating()
    {
        var (tracker, _, _, _) = NewTracker();

        var refreshed = new FakeAsset();
        tracker.Track("fonts/debug", typeof(SpriteFont), refreshed);

        Assert.Equal(3, tracker.TrackedAssets.Count);
        Assert.Same(refreshed, tracker.TrackedAssets.Single(asset => asset.Key == "fonts/debug").Instance);
    }

    [Fact]
    public void EvictDisposesInstanceAndRemovesTheEntry()
    {
        var (tracker, _, _, _) = NewTracker();
        var goblin = InstanceOf(tracker, "textures/enemies/goblin");

        Assert.True(tracker.Evict("textures/enemies/goblin"));
        Assert.True(goblin.Disposed);
        Assert.Equal(2, tracker.TrackedAssets.Count);
        Assert.False(tracker.Evict("textures/enemies/goblin"));
    }

    [Fact]
    public void SweepUnreferencedKeepsMarkedKeysAndSweepsTheRest()
    {
        var (tracker, _, _, _) = NewTracker();
        var goblin = InstanceOf(tracker, "textures/enemies/goblin");
        var jump = InstanceOf(tracker, "audio/sfx/jump");
        var font = InstanceOf(tracker, "fonts/debug");

        // The keep set comes from scene enumeration with authored casing;
        // matching is case-insensitive, so this keeps the goblin texture.
        var swept = tracker.SweepUnreferenced(new HashSet<string> { "Textures/Enemies/Goblin" }, "test");

        Assert.Equal(2, swept);
        Assert.False(goblin.Disposed);
        Assert.True(jump.Disposed);
        Assert.True(font.Disposed);
        Assert.Single(tracker.TrackedAssets);
        Assert.Equal(0, tracker.SweepUnreferenced(new HashSet<string> { "textures/enemies/goblin" }, "test"));
    }

    // ---- Host-level sweep at scene boundaries (headless) ----

    private static (GameHost Host, IEngineContext Context, SessionGlobals Session) NewHost()
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        var host = new GameHost(context, session, new NullFrameRenderer());
        return (host, context, session);
    }

    private static (GameScene Scene, StubAssetUser Holder) NewSceneWithKeyHolder(
        IEngineContext context,
        SessionGlobals session,
        string name,
        params string[] keys)
    {
        var scene = new GameScene(context, session: session);
        var holder = new StubAssetUser();
        holder.Keys.AddRange(keys);
        scene.Spawn(name).AddComponent(holder);
        return (scene, holder);
    }

    [Fact]
    public void HostUnloadSceneSweepsUnreferencedAssetsOnly()
    {
        var (host, context, session) = NewHost();
        var tracker = new TrackedContentManager(new TestServiceProvider(), "Content");
        var goblin = new FakeAsset();
        var dragon = new FakeAsset();
        tracker.Track("textures/enemies/goblin", typeof(Texture2D), goblin);
        tracker.Track("textures/enemies/dragon", typeof(Texture2D), dragon);
        host.TrackedContent = tracker;

        var (sceneA, holderA) = NewSceneWithKeyHolder(context, session, "hero", "textures/enemies/goblin");
        host.RegisterScene("A", sceneA, 0);
        host.ActivateScene("A");

        var (sceneB, holderB) = NewSceneWithKeyHolder(context, session, "boss", "textures/enemies/dragon");
        host.RegisterScene("B", sceneB, 1);

        host.UnloadScene("B");

        // Active scene A's key is kept; the unloaded scene B's key is swept.
        Assert.False(goblin.Disposed);
        Assert.True(dragon.Disposed);
        Assert.False(holderA.Released);
        Assert.False(holderB.Released); // scene B is deregistered, not swept-inactive
        Assert.Single(tracker.TrackedAssets);
    }

    [Fact]
    public void HostBoundarySweepReleasesInactiveSceneCaches()
    {
        var (host, context, session) = NewHost();
        var tracker = new TrackedContentManager(new TestServiceProvider(), "Content");
        var barrel = new FakeAsset();
        tracker.Track("textures/props/barrel", typeof(Texture2D), barrel);
        host.TrackedContent = tracker;

        var (sceneA, _) = NewSceneWithKeyHolder(context, session, "hero");
        host.RegisterScene("A", sceneA, 0);
        host.ActivateScene("A");

        // Registered but never activated: its key is unreferenced by any
        // active scene, so the sweep disposes it AND drops the scene's cached
        // instance (a later re-activation reloads instead of serving disposed
        // GPU resources).
        var (sceneC, holderC) = NewSceneWithKeyHolder(context, session, "props", "textures/props/barrel");
        host.RegisterScene("C", sceneC, 1);

        host.DeactivateScene("A");

        Assert.True(barrel.Disposed);
        Assert.True(holderC.Released);
    }
}
