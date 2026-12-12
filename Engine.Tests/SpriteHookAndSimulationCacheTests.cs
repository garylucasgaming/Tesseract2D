using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Dynamics;
using Xunit;

namespace Engine.Tests;

// BF26 (SpriteRenderSystem hooking) and BF28 (Script/Physics caches + contact
// log gating) acceptance tests.
public class SpriteHookAndSimulationCacheTests
{
    // --- BF26: hook/unhook symmetry ---

    [Fact]
    public void SpriteEntityIsHookedExactlyOnce()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());

        scene.Update(1f / 60f, playModeActive: true);
        scene.Update(1f / 60f, playModeActive: true);
        scene.Update(1f / 60f, playModeActive: true);

        var sprite = entity.GetComponent<SpriteComponent>();
        var spriteRenderer = scene.Systems.GetSystem<SpriteRenderSystem>()!;
        Assert.True(spriteRenderer.IsHooked(sprite));
        Assert.Single(spriteRenderer.HookedSprites);
    }

    [Fact]
    public void DestroyedSpriteEntityIsUnhookedAndLeavesNoRegistration()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());

        scene.Update(1f / 60f, playModeActive: true);
        var sprite = entity.GetComponent<SpriteComponent>();
        var spriteRenderer = scene.Systems.GetSystem<SpriteRenderSystem>()!;
        Assert.True(spriteRenderer.IsHooked(sprite));

        entity.Destroy();
        scene.Update(1f / 60f, playModeActive: true);

        Assert.False(spriteRenderer.IsHooked(sprite));
        Assert.Empty(spriteRenderer.HookedSprites);
    }

    [Fact]
    public void BareEntityRemovalIsUnhookedToo()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());

        scene.Update(1f / 60f, playModeActive: true);
        var sprite = entity.GetComponent<SpriteComponent>();
        var spriteRenderer = scene.Systems.GetSystem<SpriteRenderSystem>()!;
        Assert.True(spriteRenderer.IsHooked(sprite));

        // Editor bare hierarchy delete path: registry removal without the
        // Destroy cascade (EntityManager.RemoveEntity).
        scene.Entities.RemoveEntity(entity);
        scene.Update(1f / 60f, playModeActive: true);

        Assert.False(spriteRenderer.IsHooked(sprite));
        Assert.Empty(spriteRenderer.HookedSprites);
    }

    [Fact]
    public void DetachedSpriteComponentIsUnhooked()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());

        scene.Update(1f / 60f, playModeActive: true);
        var sprite = entity.GetComponent<SpriteComponent>();
        var spriteRenderer = scene.Systems.GetSystem<SpriteRenderSystem>()!;
        Assert.True(spriteRenderer.IsHooked(sprite));

        entity.RemoveComponent<SpriteComponent>();
        scene.Update(1f / 60f, playModeActive: true);

        Assert.False(spriteRenderer.IsHooked(sprite));
        Assert.Empty(spriteRenderer.HookedSprites);
    }

    [Fact]
    public void SpriteCanBeReHookedAfterItsComponentIsReAdded()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Sprite", 0f, 0f);
        entity.AddComponent(new SpriteComponent());

        scene.Update(1f / 60f, playModeActive: true);
        var sprite = entity.GetComponent<SpriteComponent>();
        var spriteRenderer = scene.Systems.GetSystem<SpriteRenderSystem>()!;

        entity.RemoveComponent<SpriteComponent>();
        scene.Update(1f / 60f, playModeActive: true);
        Assert.False(spriteRenderer.IsHooked(sprite));

        entity.AddComponent(sprite);
        scene.Update(1f / 60f, playModeActive: true);

        Assert.True(spriteRenderer.IsHooked(sprite));
        Assert.Single(spriteRenderer.HookedSprites);
    }

    // --- BF28: ScriptComponent cache invalidation ---

    [Fact]
    public void ScriptPairCacheInvalidatesOnComponentRemoval()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Scripted", 0f, 0f);
        entity.AddComponent(new ScriptComponent());

        scene.Update(1f / 60f, playModeActive: true);
        var scriptSystem = scene.Systems.GetSystem<ScriptComponentSystem>()!;
        Assert.True(scriptSystem.HasCachedScript(entity));

        entity.RemoveComponent<ScriptComponent>();
        scene.Update(1f / 60f, playModeActive: true);

        Assert.False(scriptSystem.HasCachedScript(entity));
    }

    [Fact]
    public void ScriptPairCacheDropsDestroyedEntity()
    {
        var scene = new GameScene();
        var entity = scene.Spawn("Scripted", 0f, 0f);
        entity.AddComponent(new ScriptComponent());

        scene.Update(1f / 60f, playModeActive: true);
        var scriptSystem = scene.Systems.GetSystem<ScriptComponentSystem>()!;
        Assert.True(scriptSystem.HasCachedScript(entity));

        entity.Destroy();
        scene.Update(1f / 60f, playModeActive: true);

        Assert.False(scriptSystem.HasCachedScript(entity));
    }

    // --- BF28: Physics body/transform pair cache invalidation ---

    [Fact]
    public void PhysicsPairCacheDropsDestroyedEntity()
    {
        var scene = new GameScene();
        var entity = SpawnKinematic(scene, "Body", 0f, 0f);

        scene.TickUpdate(1f / 60f, playModeActive: true);
        var physicsSystem = scene.Systems.GetSystem<PhysicsSystem>()!;
        Assert.True(physicsSystem.HasCachedBodyPair(entity));

        entity.Destroy();
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.False(physicsSystem.HasCachedBodyPair(entity));
    }

    [Fact]
    public void PhysicsSimulationStillSyncsAfterCaching()
    {
        var scene = new GameScene();
        var entity = SpawnKinematic(scene, "Moved", 0f, 0f);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        var transform = entity.GetComponent<TransformComponent>();
        var bodyComponent = entity.GetComponent<PhysicsBodyComponent>();
        float ppm = scene.Physics.PixelsPerMeter;

        transform.WorldPosition = new Vector2(ppm * 3f, ppm * 1f);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Equal(3f, bodyComponent.physicsBody.Position.X, 3);
        Assert.Equal(1f, bodyComponent.physicsBody.Position.Y, 3);
    }

    // --- BF28: per-contact collision log gating ---

    [Fact]
    public void CollisionContactLogsAreSilentByDefault()
    {
        var original = Log.Verbose;
        Log.Verbose = false;
        try
        {
            var lines = CaptureCollisionLinesDuringOverlap();

            Assert.Empty(lines);
        }
        finally
        {
            Log.Verbose = original;
        }
    }

    [Fact]
    public void CollisionContactLogsAppearWithVerbosityFlagOn()
    {
        var original = Log.Verbose;
        Log.Verbose = true;
        try
        {
            var lines = CaptureCollisionLinesDuringOverlap();

            Assert.NotEmpty(lines);
            Assert.All(lines, line => Assert.Contains("[Collision Event]", line));
        }
        finally
        {
            Log.Verbose = original;
        }
    }

    // Spawns two overlapping bodies and lets the physics tick generate
    // contacts, capturing any [Collision Event] lines raised meanwhile.
    private static List<string> CaptureCollisionLinesDuringOverlap()
    {
        var scene = new GameScene();
        var a = SpawnGravityFreeDynamic(scene, "ColliderA", 0f, 0f);
        var b = SpawnGravityFreeDynamic(scene, "ColliderB", 4f, 0f);

        var lines = new List<string>();
        void Capture(LogSeverity severity, string message)
        {
            if(message.Contains("[Collision Event]"))
                lines.Add(message);
        }

        Log.OnLogMessage += Capture;
        try
        {
            scene.TickUpdate(1f / 60f, playModeActive: true);
            scene.TickUpdate(1f / 60f, playModeActive: true);
        }
        finally
        {
            Log.OnLogMessage -= Capture;
        }

        Assert.NotNull(a.GetComponent<PhysicsBodyComponent>().physicsBody);
        return lines;
    }

    private static GameObject SpawnKinematic(GameScene scene, string name, float x, float y)
    {
        var entity = scene.Spawn(name, x, y);
        entity.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Kinematic,
            ignoreGravity = true
        });
        entity.AddComponent(new BoxColliderComponent());
        return entity;
    }

    private static GameObject SpawnGravityFreeDynamic(GameScene scene, string name, float x, float y)
    {
        var entity = scene.Spawn(name, x, y);
        entity.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            ignoreGravity = true
        });
        entity.AddComponent(new BoxColliderComponent());
        return entity;
    }
}
