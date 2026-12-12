using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

// BF25 + BF27 verification: O(1) destroy bucket invariants, duplicate spawn
// reconciliation, and TransformSystem dirty tracking / cached child lists.
public class TransformDirtyAndBucketTests
{
    private static HashSet<GameObject> Run(TransformSystem system, GameScene scene)
    {
        var warm = new HashSet<GameObject>();
        foreach(var entity in scene.Entities.GetSerializableEntities())
            warm.Add(entity);
        system.Update(warm, 1f / 60f);
        return warm;
    }

    // --- BF25: bucket consistency after destroy ---

    [Fact]
    public void DestroyRemovesEntityFromAllComponentBuckets()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Entity", new SpriteComponent(), new PhysicsBodyComponent());

        entity.Destroy();

        Assert.False(scene.Entities.HasEntity(entity.Id));
        Assert.Empty(scene.Entities.GetEntitiesWithComponent(typeof(TransformComponent)));
        Assert.Empty(scene.Entities.GetEntitiesWithComponent(typeof(SpriteComponent)));
        Assert.Empty(scene.Entities.GetEntitiesWithComponent(typeof(PhysicsBodyComponent)));
    }

    [Fact]
    public void DestroySubtreeKeepsSiblingBucketsIntact()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent", new SpriteComponent());
        var child = scene.Spawn("Child", new SpriteComponent(), new PhysicsBodyComponent());
        parent.AddChild(child);
        var survivor = scene.Spawn("Survivor", new SpriteComponent());

        child.Destroy();

        // Destroyed entity is gone from every bucket...
        Assert.Empty(scene.Entities.GetEntitiesWithComponent(typeof(PhysicsBodyComponent)));
        var spriteBucket = scene.Entities.GetEntitiesWithComponent(typeof(SpriteComponent));
        Assert.DoesNotContain(child, spriteBucket);
        // ...while unrelated entities keep their bucket membership.
        Assert.Contains(parent, spriteBucket);
        Assert.Contains(survivor, spriteBucket);
    }

    [Fact]
    public void DestroyedEntityBucketMembershipSurvivesMixedComponentOrder()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("A", new SpriteComponent());
        var other = scene.Spawn("B", new SpriteComponent());

        // Component removal via the manager path keeps buckets in sync.
        scene.Entities.RemoveComponentFromEntity<SpriteComponent>(entity);
        Assert.DoesNotContain(entity, scene.Entities.GetEntitiesWithComponent(typeof(SpriteComponent)));
        Assert.Contains(other, scene.Entities.GetEntitiesWithComponent(typeof(SpriteComponent)));

        entity.Destroy();
        Assert.DoesNotContain(entity, scene.Entities.GetEntitiesWithComponent(typeof(TransformComponent)));
        Assert.Contains(other, scene.Entities.GetEntitiesWithComponent(typeof(TransformComponent)));
    }

    // --- BF25: duplicate spawn reconciliation ---

    [Fact]
    public void DuplicateSpawnRegistrationIsCoalesced()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Entity");
        var bucketBefore = scene.Entities.GetEntitiesWithComponent(typeof(TransformComponent));

        // Re-adding the same entity (duplicate spawn) must not duplicate bucket entries.
        scene.Entities.AddEntity(entity);

        var bucketAfter = scene.Entities.GetEntitiesWithComponent(typeof(TransformComponent));
        Assert.Same(bucketBefore, bucketAfter);
        int occurrences = 0;
        foreach(var member in bucketAfter)
            if(ReferenceEquals(member, entity))
                occurrences++;
        Assert.Equal(1, occurrences);

        // Removing it once leaves no ghost entry behind.
        scene.Entities.RemoveEntity(entity);
        Assert.DoesNotContain(entity, scene.Entities.GetEntitiesWithComponent(typeof(TransformComponent)));
    }

    [Fact]
    public void ReAddedEntityRebuildsBucketMembership()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Entity", new SpriteComponent());

        scene.Entities.RemoveEntity(entity);
        Assert.Empty(scene.Entities.GetEntitiesWithComponent(typeof(SpriteComponent)));

        scene.Entities.AddEntity(entity);
        var bucket = scene.Entities.GetEntitiesWithComponent(typeof(SpriteComponent));
        Assert.Contains(entity, bucket);
        int occurrences = 0;
        foreach(var member in bucket)
            if(ReferenceEquals(member, entity))
                occurrences++;
        Assert.Equal(1, occurrences);
    }

    // --- BF27: dirty tracking + cached child lists ---

    [Fact]
    public void FirstUpdateSyncsDeserializedChildWorldFromParentAndOffsets()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var child = scene.Spawn("Child");
        parent.AddChild(child);

        // Simulate a deserialized state set before the system ever hooked the transforms.
        var parentTransform = parent.GetComponent<TransformComponent>()!;
        var childTransform = child.GetComponent<TransformComponent>()!;
        parentTransform.X = 100f;
        parentTransform.Y = 50f;
        childTransform.LocalPosition = new Vector2(10f, 20f);

        var system = new TransformSystem();
        Run(system, scene);

        Assert.Equal(110f, childTransform.X, 2);
        Assert.Equal(70f, childTransform.Y, 2);
    }

    [Fact]
    public void ParentMovePropagatesToChildrenThroughDirtyPath()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var child = scene.Spawn("Child");
        var grandChild = scene.Spawn("GrandChild");
        parent.AddChild(child);
        child.AddChild(grandChild);

        var system = new TransformSystem();
        Run(system, scene); // establish consistent state + caches

        var parentTransform = parent.GetComponent<TransformComponent>()!;
        var childTransform = child.GetComponent<TransformComponent>()!;
        var grandTransform = grandChild.GetComponent<TransformComponent>()!;
        childTransform.LocalPosition = new Vector2(5f, 5f);
        grandTransform.LocalPosition = new Vector2(1f, 1f);

        parentTransform.X += 30f;
        parentTransform.Y += 40f;

        Run(system, scene);

        Assert.Equal(35f, childTransform.X, 2);
        Assert.Equal(45f, childTransform.Y, 2);
        Assert.Equal(36f, grandTransform.X, 2);
        Assert.Equal(46f, grandTransform.Y, 2);
    }

    [Fact]
    public void SetParentInvalidatesCachedChildList()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var preExisting = scene.Spawn("PreExisting");
        var child = scene.Spawn("Child");
        parent.AddChild(preExisting);

        var system = new TransformSystem();
        Run(system, scene); // parent's cached snapshot now holds [preExisting]

        var parentTransform = parent.GetComponent<TransformComponent>()!;
        var childTransform = child.GetComponent<TransformComponent>()!;

        // Attach AFTER the cache was built: HierarchyVersion bump must invalidate the
        // stale [preExisting]-only snapshot so the new child participates in walks.
        parent.AddChild(child);
        Assert.Equal(0f, childTransform.X, 2);
        Assert.Equal(0f, childTransform.Y, 2);

        // Child offsets resolve against the parent (event path).
        childTransform.LocalPosition = new Vector2(3f, 4f);
        Assert.Equal(3f, childTransform.X, 2);
        Assert.Equal(4f, childTransform.Y, 2);

        // A later parent move walks the rebuilt snapshot, which must include the child.
        parentTransform.X = 100f;
        parentTransform.Y = 100f;

        Run(system, scene);

        Assert.Equal(103f, childTransform.X, 2);
        Assert.Equal(104f, childTransform.Y, 2);
        Assert.Equal(100f, preExisting.GetComponent<TransformComponent>()!.X, 2);
        Assert.Equal(100f, preExisting.GetComponent<TransformComponent>()!.Y, 2);
    }

    [Fact]
    public void RemovedChildStaysOutOfSyncWalk()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var child = scene.Spawn("Child");

        var system = new TransformSystem();
        Run(system, scene);

        parent.AddChild(child);
        child.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(7f, 7f);
        var parentTransform = parent.GetComponent<TransformComponent>()!;
        parentTransform.X = 500f;
        Assert.Equal(507f, child.GetComponent<TransformComponent>()!.X, 2);

        parent.RemoveChild(child);
        // Detached child is now a root: its own world stays authoritative and a
        // subsequent parent move must not drag it along.
        parentTransform.X = 900f;

        Run(system, scene);

        var childTransform = child.GetComponent<TransformComponent>()!;
        Assert.Equal(507f, childTransform.X, 2);
        Assert.Equal(7f, childTransform.Y, 2);
    }

    [Fact]
    public void DestroyedChildLeavesParentCacheAndSync()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var child = scene.Spawn("Child");

        var system = new TransformSystem();
        Run(system, scene);

        child.Destroy();
        var parentTransform = parent.GetComponent<TransformComponent>()!;
        parentTransform.X = 42f;

        // Must not throw walking a cached snapshot that still referenced the destroyed child.
        Run(system, scene);
    }

    [Fact]
    public void ChildTransformGainsComponentAfterCacheBuilt()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var bareChild = new GameObject { Name = "Bare" };

        var system = new TransformSystem();
        Run(system, scene); // caches built while bareChild is not part of the scene

        parent.AddChild(bareChild);
        bareChild.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(2f, 2f);
        var parentTransform = parent.GetComponent<TransformComponent>()!;
        parentTransform.X = 8f;
        parentTransform.Y = 9f;

        Run(system, scene);

        var childTransform = bareChild.GetComponent<TransformComponent>()!;
        Assert.Equal(10f, childTransform.X, 2);
        Assert.Equal(11f, childTransform.Y, 2);
    }

    [Fact]
    public void DeepChainResolvesTopDownEvenWhenAllDirty()
    {
        var scene = new GameScene();
        var root = scene.Spawn("Root");
        var mid = scene.Spawn("Mid");
        var leaf = scene.Spawn("Leaf");
        root.AddChild(mid);
        mid.AddChild(leaf);

        // Deserialized-style: every node dirty on first sight, offsets saved, worlds stale.
        root.GetComponent<TransformComponent>()!.X = 1f;
        mid.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(1f, 0f);
        leaf.GetComponent<TransformComponent>()!.LocalPosition = new Vector2(1f, 0f);

        var system = new TransformSystem();
        Run(system, scene);

        var midTransform = mid.GetComponent<TransformComponent>()!;
        var leafTransform = leaf.GetComponent<TransformComponent>()!;
        Assert.Equal(2f, midTransform.X, 2);
        Assert.Equal(3f, leafTransform.X, 2);
    }

    [Fact]
    public void HierarchyVersionBumpsOnAttachDetach()
    {
        var scene = new GameScene();
        var parent = scene.Spawn("Parent");
        var child = scene.Spawn("Child");
        int versionBefore = parent.HierarchyVersion;

        parent.AddChild(child);
        Assert.True(parent.HierarchyVersion > versionBefore);

        int versionAttached = parent.HierarchyVersion;
        parent.RemoveChild(child);
        Assert.True(parent.HierarchyVersion > versionAttached);
    }
}
