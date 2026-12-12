using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Diagnostic bisect switches (see <see cref="Engine.Core.Utilities.DiagnosticSwitches"/>):
/// each heavy load-path pass can be turned off with its environment variable
/// so a slow-open stall can be bisected pass by pass. Every test sets its
/// variable and restores the previous value in finally. The variables are
/// process-global reads, so Engine.Tests disables test-collection
/// parallelization (xunit.runner.json) to keep these deterministic.
/// </summary>
public class DiagnosticSwitchTests
{
    private const string SweepVar = "TESSERACT2D_ASSET_SWEEP";
    private const string RecoveryVar = "TESSERACT2D_RECOVERY";
    private const string RefRegistryVar = "TESSERACT2D_REF_REGISTRY";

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

    /// <summary>Sets <paramref name="value"/> and returns the previous value for the finally-restore.</summary>
    private static string? SetVar(string name, string value)
    {
        var original = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        return original;
    }

    private static void RestoreVar(string name, string? original) =>
        Environment.SetEnvironmentVariable(name, original);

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

    // ---- TESSERACT2D_ASSET_SWEEP ----

    [Fact]
    public void AssetSweepOffSkipsBoundarySweepAndInactiveRelease()
    {
        var original = SetVar(SweepVar, "0");
        try
        {
            var (host, context, session) = NewHost();
            var tracker = new TrackedContentManager(new TestServiceProvider(), "Content");
            var barrel = new FakeAsset();
            tracker.Track("textures/props/barrel", typeof(Texture2D), barrel);
            host.TrackedContent = tracker;

            var (sceneA, _) = NewSceneWithKeyHolder(context, session, "hero");
            host.RegisterScene("A", sceneA, 0);
            host.ActivateScene("A");

            // Registered but never activated: with the sweep ON the boundary
            // sweep would dispose its asset AND release the scene's caches.
            var (sceneC, holderC) = NewSceneWithKeyHolder(context, session, "props", "textures/props/barrel");
            host.RegisterScene("C", sceneC, 1);

            host.DeactivateScene("A");

            // Sweep off: nothing evicted, and the inactive-scene release pass
            // is skipped too — but the tracker still records.
            Assert.False(barrel.Disposed);
            Assert.False(holderC.Released);
            Assert.Single(tracker.TrackedAssets);
            Assert.True(tracker.HasTrackedAssets);
        }
        finally
        {
            RestoreVar(SweepVar, original);
        }
    }

    [Fact]
    public void AssetSweepExplicitOnStillSweepsAtBoundaries()
    {
        var original = SetVar(SweepVar, "1");
        try
        {
            var (host, context, session) = NewHost();
            var tracker = new TrackedContentManager(new TestServiceProvider(), "Content");
            var goblin = new FakeAsset();
            var dragon = new FakeAsset();
            tracker.Track("textures/enemies/goblin", typeof(Texture2D), goblin);
            tracker.Track("textures/enemies/dragon", typeof(Texture2D), dragon);
            host.TrackedContent = tracker;

            var (sceneA, _) = NewSceneWithKeyHolder(context, session, "hero", "textures/enemies/goblin");
            host.RegisterScene("A", sceneA, 0);
            host.ActivateScene("A");

            var (sceneB, _) = NewSceneWithKeyHolder(context, session, "boss", "textures/enemies/dragon");
            host.RegisterScene("B", sceneB, 1);

            host.UnloadScene("B");

            // Explicit "1" keeps the pass on (same as unset).
            Assert.False(goblin.Disposed);
            Assert.True(dragon.Disposed);
            Assert.Single(tracker.TrackedAssets);
        }
        finally
        {
            RestoreVar(SweepVar, original);
        }
    }

    // ---- TESSERACT2D_RECOVERY ----

    [Fact]
    public void RecoveryOffSkipsReportsButLoadsStayLenient()
    {
        var original = SetVar(RecoveryVar, "0");
        var path = Path.Combine(Path.GetTempPath(), $"t2d-db-{Guid.NewGuid():N}.database");
        File.WriteAllText(path, """
            ID: not-a-guid
            DataType: TileDataComponent
            Name: BadDb
            DataEntries:
              BrokenTile:
                DisplayName: BrokenTile
                TileType: Water
              AnotherTile:
                DisplayName: AnotherTile
                TileType: Stone
                AssetID: bad-guid
            """);

        try
        {
            // Serializer level: no report is produced...
            var database = DatabaseSerializer.LoadDatabase(path, strict: false, out var recovery);

            Assert.NotNull(database);
            Assert.Null(recovery);

            // ...but the load itself is unchanged (lenient): the malformed
            // IDs still recover with fresh GUIDs under the current rules.
            Assert.NotEqual(Guid.Empty, database.ID);
            Assert.Equal(2, database.ComponentDatabase.Count);
            var another = database.GetComponent("AnotherTile");
            Assert.NotNull(another);
            Assert.NotEqual(Guid.Empty, another.AssetID);

            // Aggregation is skipped too: the manager records nothing.
            var manager = new DatabaseManager();
            var loaded = manager.LoadDatabase(path);

            Assert.NotNull(loaded);
            Assert.Empty(manager.RecoveryReports);
        }
        finally
        {
            RestoreVar(RecoveryVar, original);
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    // ---- TESSERACT2D_REF_REGISTRY ----

    [Fact]
    public void RefRegistryOffRevertsToSameFileOnlyRewiring()
    {
        var original = SetVar(RefRegistryVar, "0");
        var tempRoot = Path.Combine(Path.GetTempPath(), "t2d-db-switch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var ownerAssetId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            var targetAssetId = Guid.Parse("dddddddd-1111-2222-3333-444444444444");

            // Target file loads first, so (with the registry ON) the owner's
            // cross-file references would re-wire immediately through it.
            var target = new Database
            {
                ID = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444"),
                Name = "TargetDb",
                DatabaseType = nameof(TileDataComponent)
            };
            target.ComponentDatabase[targetAssetId] = new TileDataComponent
            {
                DisplayName = "Target Row",
                AssetID = targetAssetId
            };
            var targetPath = Path.Combine(tempRoot, "Target.database");
            DatabaseSerializer.SaveDatabase(target, targetPath);

            var owner = new Database
            {
                ID = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444"),
                Name = "OwnerDb",
                DatabaseType = nameof(TileDataComponent)
            };
            owner.ComponentDatabase[ownerAssetId] = new TileDataComponent
            {
                DisplayName = "Owner Row",
                AssetID = ownerAssetId,
                DatabaseReference = target,
                DataReference = target.GetComponent(targetAssetId)
            };
            var ownerPath = Path.Combine(tempRoot, "Owner.database");
            DatabaseSerializer.SaveDatabase(owner, ownerPath);

            var manager = new DatabaseManager();
            Assert.NotNull(manager.LoadDatabase(targetPath));
            Assert.NotNull(manager.LoadDatabase(ownerPath));

            // Registry off: the cross-file references stay dangling (same-file
            // only rewiring, pre-registry behavior)...
            var ownerRow = Assert.IsType<TileDataComponent>(
                Assert.IsType<Database>(manager.GetDatabaseById(owner.ID)).GetComponent(ownerAssetId));
            Assert.Null(ownerRow.DatabaseReference);
            Assert.Null(ownerRow.DataReference);

            // ...the detector never queues a deferred rewire, and the
            // deferred pass on later loads is a no-op.
            var loadedOwner = Assert.IsType<Database>(manager.GetDatabaseById(owner.ID));
            Assert.Empty(loadedOwner.PendingReferenceRewires);

            // Same-file rewiring still works: a self-referencing database
            // re-wires through the owning database / row map as before.
            var selfRef = new Database
            {
                Name = "SelfRefDb",
                DatabaseType = nameof(TileDataComponent)
            };
            var selfRow = new TileDataComponent
            {
                DisplayName = "Self Row",
                AssetID = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444")
            };
            selfRef.ComponentDatabase[selfRow.AssetID] = selfRow;
            var owner2 = new TileDataComponent
            {
                DisplayName = "Owner 2",
                AssetID = Guid.Parse("ffffffff-1111-2222-3333-444444444444"),
                DatabaseReference = selfRef,
                DataReference = selfRow
            };
            selfRef.ComponentDatabase[owner2.AssetID] = owner2;

            var loadedSelf = DatabaseSerializer.LoadDatabaseFromString(
                DatabaseSerializer.SaveDatabaseToString(selfRef));

            var loadedOwner2 = Assert.IsType<TileDataComponent>(loadedSelf.GetComponent(owner2.AssetID));
            Assert.Same(loadedSelf, loadedOwner2.DatabaseReference);
            Assert.Same(
                Assert.IsType<TileDataComponent>(loadedSelf.GetComponent(selfRow.AssetID)),
                loadedOwner2.DataReference);
        }
        finally
        {
            RestoreVar(RefRegistryVar, original);
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch(IOException)
            {
            }
        }
    }
}
