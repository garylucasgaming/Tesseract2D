using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Dynamics;
using System.ComponentModel;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 3 physics-mode pathfinding end-to-end coverage: while Following, the
/// <see cref="PhysicsPathfindingSystem"/> steers the Aether body's linear
/// velocity toward the next waypoint at MoveSpeed / PixelsPerMeter, and
/// <c>PhysicsSystem</c>'s post-step body→transform sync means physics owns the
/// position. Per simulated frame the tests run <c>TickUpdate</c> (tilemap
/// colliders + physics Step + pose sync) then <c>Update</c> (pathfinding build
/// + steering), so a velocity written in frame N is consumed by frame N+1's
/// Step — the same one-frame latency the engine frame loop produces.
/// </summary>
public class PathfindingPhysicsIntegrationTests
{
    private const float Tile = 32f;
    private const float Dt = 1f / 60f;

    private static (GameScene Scene, Map Map) CreateOpenScene(int width = 10, int height = 10)
    {
        var scene = new GameScene();

        var database = new Database
        {
            Name = "PathPhysicsDb",
            DatabaseType = nameof(TileDataComponent),
        };
        var map = new Map(width, height) { MapName = "PathPhysics", ContextScene = scene };
        map.TileDatabase = database;
        scene.SceneMaps = new BindingList<Map> { map };

        return (scene, map);
    }

    private static GameObject SpawnPhysicsAgent(GameScene scene, string name, int cellX, int cellY)
    {
        var go = scene.Spawn(name, cellX * Tile + Tile * 0.5f, cellY * Tile + Tile * 0.5f);
        go.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            ignoreGravity = true,
        });
        go.AddComponent(new BoxColliderComponent());
        go.AddComponent(new PathfinderComponent());
        return go;
    }

    private static PathfinderComponent Pathfinder(GameObject go) => go.GetComponent<PathfinderComponent>()!;

    private static TransformComponent Transform(GameObject go) => go.GetComponent<TransformComponent>()!;

    private static PhysicsBodyComponent Body(GameObject go) => go.GetComponent<PhysicsBodyComponent>()!;

    private static Vector2 CellCenter(int x, int y) => new(x * Tile + Tile * 0.5f, y * Tile + Tile * 0.5f);

    [Fact]
    public void Following_SteersVelocityTowardWaypoint_AtMoveSpeedOverPixelsPerMeter()
    {
        var (scene, _) = CreateOpenScene();
        var agent = SpawnPhysicsAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        // One tick first so PhysicsSystem has created the actual Aether body.
        scene.TickUpdate(Dt, playModeActive: true);
        var body = Body(agent).physicsBody;
        Assert.NotNull(body);

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));

        // Frame N: build + steer. Velocity points at the next waypoint (+X on
        // the straight path) with magnitude MoveSpeed / PixelsPerMeter.
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);
        var ppm = scene.Physics.PixelsPerMeter;
        Assert.InRange(body.LinearVelocity.X, 100f / ppm - 0.01f, 100f / ppm + 0.01f);
        Assert.InRange(MathF.Abs(body.LinearVelocity.Y), 0f, 0.01f);

        // Frame N+1: physics steps the body and syncs the transform from it.
        scene.TickUpdate(Dt, playModeActive: true);
        Assert.True(body.LinearVelocity.X > 0f, "body did not keep moving after the step");
        var bodyPosition = body.Position * ppm;
        Assert.InRange(Transform(agent).WorldPosition.X, bodyPosition.X - 0.5f, bodyPosition.X + 0.5f);
        Assert.InRange(Transform(agent).WorldPosition.Y, bodyPosition.Y - 0.5f, bodyPosition.Y + 0.5f);

        // Steering keeps magnitude ≈ MoveSpeed/ppm for as long as it follows.
        for(var i = 0; i < 30; i++)
        {
            scene.Update(Dt, playModeActive: true);
            scene.TickUpdate(Dt, playModeActive: true);
            if(pathfinder.State != PathState.Following)
                break;
            Assert.InRange(body.LinearVelocity.Length(), 100f / ppm - 0.01f, 100f / ppm + 0.01f);
        }
        Assert.Equal(PathState.Following, pathfinder.State);
    }

    [Fact]
    public void ArrivalWithinStoppingDistance_Completes_DampsVelocity_PhysicsOwnsPosition()
    {
        var (scene, _) = CreateOpenScene();
        var agent = SpawnPhysicsAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        pathfinder.StoppingDistance = 8f;

        var results = new List<PathResult>();
        pathfinder.PathCompleted += result => results.Add(result);

        scene.TickUpdate(Dt, playModeActive: true);
        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));

        for(var frames = 0; frames < 600 && pathfinder.State != PathState.Completed; frames++)
        {
            scene.Update(Dt, playModeActive: true);
            scene.TickUpdate(Dt, playModeActive: true);
        }

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Single(results);
        Assert.True(results[0].IsSuccess);

        var body = Body(agent).physicsBody;
        Assert.InRange(body.LinearVelocity.Length(), 0f, 0.01f);

        // No snapping: the body rests wherever physics put it, within the
        // StoppingDistance ring of the final waypoint (+ small float slack).
        var remaining = Vector2.Distance(body.Position * scene.Physics.PixelsPerMeter, CellCenter(8, 1));
        Assert.InRange(remaining, 0f, 8f + 2f);

        // The transform mirrors the body pose (post-step body→transform sync).
        var bodyPosition = body.Position * scene.Physics.PixelsPerMeter;
        Assert.InRange(Transform(agent).WorldPosition.X, bodyPosition.X - 0.5f, bodyPosition.X + 0.5f);
        Assert.InRange(Transform(agent).WorldPosition.Y, bodyPosition.Y - 0.5f, bodyPosition.Y + 0.5f);

        // Completed agents are not steered anymore — the body stays at rest.
        var positionAtRest = body.Position;
        for(var i = 0; i < 10; i++)
        {
            scene.Update(Dt, playModeActive: true);
            scene.TickUpdate(Dt, playModeActive: true);
        }
        Assert.Equal(positionAtRest, body.Position);
    }

    [Fact]
    public void PhysicsBodyModeWithoutBody_FailsWithEvent_NoSilentFallback()
    {
        var (scene, _) = CreateOpenScene();
        var go = scene.Spawn("GhostAgent", Tile + 16f, Tile + 16f);
        go.AddComponent(new PathfinderComponent { MovementMode = PathMovementMode.PhysicsBody });
        var pathfinder = Pathfinder(go);

        var failures = new List<PathResult>();
        pathfinder.PathCompleted += result => failures.Add(result);

        scene.TickUpdate(Dt, playModeActive: true);
        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));

        // Frame N+1: path builds (Following), then the kinematic system —
        // which is the only one that sees a body-less PhysicsBody-mode agent —
        // fails it loudly. No silent kinematic fallback.
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Failed, pathfinder.State);
        Assert.Empty(pathfinder.CurrentPath);
        Assert.Single(failures);
        Assert.False(failures[0].IsSuccess);

        var position = Transform(go).WorldPosition;
        for(var i = 0; i < 10; i++)
            scene.Update(Dt, playModeActive: true);
        Assert.Equal(position, Transform(go).WorldPosition);
        Assert.Equal(PathState.Failed, pathfinder.State);
    }
}
