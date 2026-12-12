using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Xunit;

namespace Engine.Tests;

// BF31 verification: composite (Or/Not) queries resolve from event-reconciled
// per-query result sets instead of rescanning the registry on every evaluation.
// Invariants pinned here:
//   - correctness before/after component add/remove and destroy (incl. cascade),
//   - destroy PRUNES cached sets (no stale entity references),
//   - repeated evaluation does not rescan (diagnostic scan counter, deterministic),
//   - the A17 exact-match fast path is untouched (Has<T> never rescans),
//   - the cache is per-EntityManager state, never shared across scenes.
//
// The scan counter starts above zero on a fresh scene: GameScene's
// FinalizeInitialization → Systems.SetContextScene → RebuildCaches evaluates
// the built-in systems' composite queries (SpriteRenderSystem's Not, the
// lighting Or) once. Every test therefore asserts DELTAS against a baseline
// captured right after scene construction.
public class CompositeQueryCacheTests
{
    private static IComponentQuery OrSpriteOrOther()
        => Query.Or(Query.Has<SpriteComponent>(), Query.Has<OtherFixtureComponent>());

    // --- correctness: Or ---

    [Fact]
    public void OrQueryResultsTrackComponentAddsWithoutRescan()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var spriteHolder = scene.Spawn("Sprite", new SpriteComponent());
        var bare = scene.Spawn("Bare");

        var query = OrSpriteOrOther();
        var before = scene.Entities.GetQuery(query);
        Assert.Contains(spriteHolder, before);
        Assert.DoesNotContain(bare, before);
        int scansAfterFirst = scene.Entities.CompositeQueryScanCount;

        bare.AddComponent(new OtherFixtureComponent());

        var after = scene.Entities.GetQuery(query);
        Assert.Contains(spriteHolder, after);
        Assert.Contains(bare, after);
        // Reconcile, not rescan: the mutation only re-evaluated the touched entity.
        Assert.Equal(scansAfterFirst, scene.Entities.CompositeQueryScanCount);
    }

    [Fact]
    public void OrQueryResultsTrackComponentRemovals()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var entity = scene.Spawn("Entity", new SpriteComponent());
        var query = OrSpriteOrOther();

        Assert.Contains(entity, scene.Entities.GetQuery(query));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        scene.Entities.RemoveComponentFromEntity<SpriteComponent>(entity);

        var after = scene.Entities.GetQuery(query);
        Assert.DoesNotContain(entity, after);
        Assert.Empty(after);
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    // --- correctness: Not (SpriteRenderSystem's query shape) ---

    [Fact]
    public void NotQueryExcludesEntityUntilComponentRemoved()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var plain = scene.Spawn("Plain", new SpriteComponent());
        var ui = scene.Spawn("UI", new SpriteComponent(), new OtherFixtureComponent());

        var query = Query.Has<SpriteComponent>().And<TransformComponent>().Not<OtherFixtureComponent>();
        var result = scene.Entities.GetQuery(query);
        Assert.Contains(plain, result);
        Assert.DoesNotContain(ui, result);
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        scene.Entities.RemoveComponentFromEntity<OtherFixtureComponent>(ui);

        var after = scene.Entities.GetQuery(query);
        Assert.Contains(ui, after);
        Assert.Contains(plain, after);
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    [Fact]
    public void NotQueryAddsEntityWhoseDisqualifyingComponentIsRemoved()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var entity = scene.Spawn("Entity", new OtherFixtureComponent());
        var query = Query.Not<OtherFixtureComponent>();

        Assert.Empty(scene.Entities.GetQuery(query));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        scene.Entities.RemoveComponentFromEntity<OtherFixtureComponent>(entity);

        Assert.Contains(entity, scene.Entities.GetQuery(query));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    // --- lifecycle: destroy pruning ---

    [Fact]
    public void DestroyRemovesEntityFromCachedQuerySets()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var doomed = scene.Spawn("Doomed", new SpriteComponent());
        var survivor = scene.Spawn("Survivor", new OtherFixtureComponent());
        var query = OrSpriteOrOther();

        Assert.Contains(doomed, scene.Entities.GetQuery(query));

        doomed.Destroy();

        var after = scene.Entities.GetQuery(query);
        Assert.DoesNotContain(doomed, after);
        Assert.Contains(survivor, after);
        // Prune, not rescan: destroy only touched the destroyed entity.
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    [Fact]
    public void ChildCascadeDestroyPrunesBothEntitiesFromCachedQuerySets()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var parent = scene.Spawn("Parent", new SpriteComponent());
        var child = scene.Spawn("Child", new OtherFixtureComponent());
        parent.AddChild(child);
        var unrelated = scene.Spawn("Unrelated", new SpriteComponent());
        var query = OrSpriteOrOther();

        var before = scene.Entities.GetQuery(query);
        Assert.Contains(parent, before);
        Assert.Contains(child, before);
        Assert.Contains(unrelated, before);

        parent.Destroy();

        var after = scene.Entities.GetQuery(query);
        Assert.DoesNotContain(parent, after);
        Assert.DoesNotContain(child, after);
        Assert.Contains(unrelated, after);
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    // --- active-state semantics ---

    [Fact]
    public void CachedQueryResultObeysActiveStateWithoutRescan()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var entity = scene.Spawn("Entity", new SpriteComponent());
        var query = OrSpriteOrOther();

        Assert.Contains(entity, scene.Entities.GetQuery(query));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        entity.isActive = false;
        Assert.DoesNotContain(entity, scene.Entities.GetQuery(query));

        entity.isActive = true;
        Assert.Contains(entity, scene.Entities.GetQuery(query));

        // Activation toggles never rescanned the registry.
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    [Fact]
    public void InactiveEntitySatisfiedByQueryJoinsResultsWhenActivatedAfterCacheFill()
    {
        // Guards the active-agnostic cache design: an entity that was inactive
        // (and therefore absent from the returned snapshot) when the cache was
        // built must still appear once it activates — no stale miss.
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var entity = scene.Spawn("Entity", new SpriteComponent());
        entity.isActive = false;
        var query = OrSpriteOrOther();

        Assert.DoesNotContain(entity, scene.Entities.GetQuery(query));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        entity.isActive = true;

        Assert.Contains(entity, scene.Entities.GetQuery(query));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    // --- cache-hit economics ---

    [Fact]
    public void RepeatedEvaluationScansOnlyOncePerQueryInstance()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var query = OrSpriteOrOther();

        for(int i = 0; i < 10; i++)
            scene.Spawn($"E{i}", new SpriteComponent());

        Assert.Equal(10, scene.Entities.GetQuery(query).Count);
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        for(int i = 0; i < 100; i++)
            scene.Entities.GetQuery(query);

        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }

    // --- exact-match fast path must not regress ---

    [Fact]
    public void ExactMatchQueriesNeverEnterCompositeScanPath()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        scene.Spawn("A", new SpriteComponent());
        scene.Spawn("B", new SpriteComponent(), new OtherFixtureComponent());
        scene.Spawn("C");

        var bucketResult = scene.Entities.GetQuery(Query.Has<SpriteComponent>());
        Assert.Equal(2, bucketResult.Count);

        var andResult = scene.Entities.GetQuery(
            Query.Has<SpriteComponent>().And<OtherFixtureComponent>());
        Assert.Single(andResult);

        // Both resolved from the A17 bucket fast path — the composite fallback
        // (and its cache) was never engaged.
        Assert.Equal(baseline, scene.Entities.CompositeQueryScanCount);
    }

    // --- cache is instance-owned, per scene ---

    [Fact]
    public void QueryCachesAreIndependentPerScene()
    {
        var sceneA = new GameScene();
        var sceneB = new GameScene();
        int baselineA = sceneA.Entities.CompositeQueryScanCount;
        int baselineB = sceneB.Entities.CompositeQueryScanCount;
        sceneA.Spawn("A", new SpriteComponent());

        var query = OrSpriteOrOther();

        Assert.Single(sceneA.Entities.GetQuery(query));
        Assert.Empty(sceneB.Entities.GetQuery(query));
        Assert.Equal(baselineA + 1, sceneA.Entities.CompositeQueryScanCount);
        Assert.Equal(baselineB + 1, sceneB.Entities.CompositeQueryScanCount);
    }

    // --- LRU bound ---

    [Fact]
    public void CacheEvictsLeastRecentlyUsedPastCapacity()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        scene.Spawn("E", new SpriteComponent());

        var retained = Query.Or(Query.Has<SpriteComponent>(), Query.Has<OtherFixtureComponent>());

        // Warm it first: this is the entry the filler loop must evict.
        Assert.Single(scene.Entities.GetQuery(retained));
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);

        // Fill past the LRU cap with distinct one-off query instances.
        IComponentQuery? lastFiller = null;
        for(int i = 0; i < 80; i++)
        {
            lastFiller = Query.Or(
                Query.Has<TransformComponent>(),
                Query.Not<SpriteComponent>());
            scene.Entities.GetQuery(lastFiller);
        }
        Assert.Equal(baseline + 81, scene.Entities.CompositeQueryScanCount);

        // The least recently used entry was evicted: re-evaluating it pays a
        // fresh scan...
        Assert.Single(scene.Entities.GetQuery(retained));
        Assert.Equal(baseline + 82, scene.Entities.CompositeQueryScanCount);

        // ...while recent entries stay cached: re-evaluating one is a hit.
        int scans = scene.Entities.CompositeQueryScanCount;
        Assert.Single(scene.Entities.GetQuery(lastFiller!));
        Assert.Equal(scans, scene.Entities.CompositeQueryScanCount);
    }

    // --- reconciliation runs before listeners observe the mutation ---

    [Fact]
    public void CachedSetIsConsistentWhenComponentListenerQueries()
    {
        var scene = new GameScene();
        int baseline = scene.Entities.CompositeQueryScanCount;
        var entity = scene.Spawn("Entity", new SpriteComponent());
        var query = OrSpriteOrOther();
        Assert.Single(scene.Entities.GetQuery(query));

        IReadOnlyList<GameObject>? observedDuringRemove = null;
        scene.Entities.OnComponentRemoved += (_, _) =>
        {
            // A listener (SystemsManager.OnEntityChanged-style) observing the
            // removal event must already see the post-mutation cached set.
            observedDuringRemove = scene.Entities.GetQuery(query);
        };

        scene.Entities.RemoveComponentFromEntity<SpriteComponent>(entity);

        Assert.NotNull(observedDuringRemove);
        Assert.Empty(observedDuringRemove);
        Assert.Equal(baseline + 1, scene.Entities.CompositeQueryScanCount);
    }
}
