using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using nkast.Aether.Physics2D.Dynamics;
using Xunit;
namespace Engine.Tests;

// Destroy-time physics teardown: a destroyed entity's body must leave the
// Aether world (so the simulation stops advancing it and its fixture
// callbacks stop firing into dead components), and the destroyed colliders
// must be unhooked. PhysicsSystem defers the world removal to its stale-pair
// prune (outside the Step, because Destroy can run inside a collision
// callback where Aether forbids structural world changes).
public class PhysicsBodyTeardownTests
{
    [Fact]
    public void DestroyedEntityBodyLeavesTheWorldAndCollidersUnhook()
    {
        var scene = new GameScene();
        var entity = SpawnKinematic(scene, "Body", 0f, 0f);

        scene.TickUpdate(1f / 60f, playModeActive: true);

        var bodyComponent = entity.GetComponent<PhysicsBodyComponent>();
        var collider = entity.GetComponent<BoxColliderComponent>();
        var world = scene.Physics.PhysicsSpace;
        Assert.NotNull(bodyComponent.physicsBody);
        var body = bodyComponent.physicsBody;
        Assert.Contains(body, world.BodyList);
        Assert.NotNull(collider.collider);

        entity.Destroy();
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Null(bodyComponent.physicsBody);
        Assert.Null(collider.collider);
        Assert.DoesNotContain(body, world.BodyList);
    }

    [Fact]
    public void BareRegistryRemovalTearsTheBodyDownToo()
    {
        // Editor bare hierarchy delete path: registry removal without the
        // Destroy cascade must tear the body down on the next tick as well.
        var scene = new GameScene();
        var entity = SpawnKinematic(scene, "Body", 0f, 0f);

        scene.TickUpdate(1f / 60f, playModeActive: true);
        var bodyComponent = entity.GetComponent<PhysicsBodyComponent>();
        var body = bodyComponent.physicsBody;
        var world = scene.Physics.PhysicsSpace;
        Assert.Contains(body, world.BodyList);

        scene.Entities.RemoveEntity(entity);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        Assert.Null(bodyComponent.physicsBody);
        Assert.DoesNotContain(body, world.BodyList);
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
}
