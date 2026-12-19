using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Dynamics;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// Horizontal moving-platform rider carry over the real Aether world: a
/// Kinematic platform driven by <see cref="PathFollowerComponent"/> must carry
/// a dynamic rider standing on it, through the solver's friction at the
/// platform/rider contact (the platform body is driven by a one-tick carry
/// velocity in <c>PhysicsSystem</c>'s pre-step sync, not by SetTransform).
/// Vertical elevator carry is asserted alongside as the preserved behavior.
/// </summary>
public class MovingPlatformRiderCarryTests
{
    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, GameObject Platform, GameObject Rider) CreateScene(
        Vector2 waypoint, float moveSpeed)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        // Kinematic mover: 128x16 px slab driven by the path follower.
        var platform = scene.Spawn("Platform", 0f, 0f);
        platform.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Kinematic,
            ignoreGravity = true,
        });
        platform.AddComponent(new BoxColliderComponent
        {
            Size = new Vector2(128f, 16f),
            friction = 1f,
        });
        var follower = platform.AddComponent<PathFollowerComponent>();
        follower.Waypoints.Add(waypoint);
        follower.AbsolutePath = false;
        follower.LoopMode = PathLoopMode.Once;
        follower.MoveSpeed = moveSpeed;

        // Dynamic rider box resting on the slab top (slab top at y = -8 px).
        var rider = scene.Spawn("Rider", 0f, -21f);
        rider.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            fixedRotation = true,
        });
        rider.AddComponent(new BoxColliderComponent
        {
            Size = new Vector2(24f, 24f),
            friction = 1f,
        });

        // Realistic gravity so the rider keeps a resting (normal-force) contact
        // for the solver to push friction through — same scale as the one-way
        // platform tests.
        scene.Physics.PhysicsSpace.Gravity = new Vector2(0f, 12f);

        return (scene, platform, rider);
    }

    /// <summary>Frame loop: variable Update (frame systems) + fixed ticks (physics step).</summary>
    private static void RunFrames(GameScene scene, int frames)
    {
        var accumulator = 0f;
        for (var frame = 0; frame < frames; frame++)
        {
            scene.Update(DeltaTime, playModeActive: true);
            accumulator += DeltaTime;
            while (accumulator >= DeltaTime)
            {
                scene.TickUpdate(DeltaTime, playModeActive: true);
                accumulator -= DeltaTime;
            }
        }
    }

    [Fact]
    public void HorizontallyMovingPlatformCarriesItsRider()
    {
        // 120 px/s rightward for 1s, then the path completes and stops.
        var (scene, platform, rider) = CreateScene(new Vector2(120f, 0f), 120f);

        var platformTransform = platform.GetComponent<TransformComponent>()!;
        var riderTransform = rider.GetComponent<TransformComponent>()!;
        var startX = riderTransform.WorldPosition.X;

        RunFrames(scene, 150);

        // Platform reached its waypoint (+120 px).
        Assert.InRange(platformTransform.WorldPosition.X, 119f, 121f);

        // The rider was carried with it: friction at the moving contact drags
        // the box along. A small slip against the instant platform speed is
        // expected (accelerating the rider takes a few tenths of a second), but
        // the vast majority of the platform's +dx must transfer. Before the
        // velocity-carry fix the platform teleported via SetTransform with zero
        // linear velocity and the rider stayed put (~0 px of carry).
        var riderDx = riderTransform.WorldPosition.X - startX;
        Assert.InRange(riderDx, 85f, 121f);
    }

    [Fact]
    public void VerticallyMovingPlatformCarriesItsRiderDown()
    {
        // 80 px/s downward (Y grows down) for 1s: the elevator carries the
        // rider down with it instead of leaving it behind.
        var (scene, platform, rider) = CreateScene(new Vector2(0f, 80f), 80f);

        var platformTransform = platform.GetComponent<TransformComponent>()!;
        var riderTransform = rider.GetComponent<TransformComponent>()!;
        var startY = riderTransform.WorldPosition.Y;

        RunFrames(scene, 150);

        Assert.InRange(platformTransform.WorldPosition.Y, 79f, 81f);

        var riderDy = riderTransform.WorldPosition.Y - startY;
        Assert.InRange(riderDy, 60f, 82f);
    }
}
