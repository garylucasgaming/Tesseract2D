using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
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

    [Fact]
    public void BareRegistryRemovalBodyIsPrunedAtTheSceneBoundaryWithoutATick()
    {
        // Bare delete with no final tick: RemoveEntity never touches the
        // Aether world (structural changes are unsafe during Step), so the
        // lingering body can only leave at the host's scene-boundary teardown
        // prune — here DeactivateScene, which also covers Unload/Clear.
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "TestContent", "Fonts");
        var context = new EngineContext { CurrentProjectRoot = fixtureRoot };
        var session = new SessionGlobals(context, new NullInputSource());
        var host = new GameHost(context, session, new NullFrameRenderer());

        var scene = new GameScene(context, session: session);
        host.RegisterScene("Boundary", scene, 0);
        host.ActivateScene("Boundary");

        var entity = SpawnKinematic(scene, "Body", 0f, 0f);
        scene.TickUpdate(1f / 60f, playModeActive: true);

        var bodyComponent = entity.GetComponent<PhysicsBodyComponent>();
        Assert.NotNull(bodyComponent);
        var body = bodyComponent.physicsBody;
        var world = scene.Physics.PhysicsSpace;
        Assert.Contains(body, world.BodyList);

        scene.Entities.RemoveEntity(entity);

        // No Destroy cascade ran and no tick followed, so the body is still
        // live in the world at this point.
        Assert.Contains(body, world.BodyList);

        host.DeactivateScene("Boundary");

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
