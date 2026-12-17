using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Dynamics;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// One-way (jump-through) platform filtering end to end over the real Aether
/// world: a static platform entity with <see cref="OneWayPlatformComponent"/>,
/// a dynamic ball driven by <see cref="CharacterControllerComponent"/> —
/// landing on the marked face holds, approaching from below passes through,
/// and the pass-through ball falls back onto the marked face and lands
/// (the disabled contact state must not stick).
/// </summary>
public class OneWayPlatformTests
{
    private const float DeltaTime = 1f / 60f;

    private static (GameScene Scene, GameObject Platform, GameObject Ball, CharacterControllerComponent BallController) CreateScene(
        Vector2 platformNormal, bool oneWayEnabled)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var platform = scene.Spawn("Platform", 0f, 0f);
        platform.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Static,
            ignoreGravity = true,
        });
        platform.AddComponent(new BoxColliderComponent { Size = new Vector2(128f, 8f) });
        var oneWay = platform.AddComponent<OneWayPlatformComponent>();
        oneWay.PlatformNormal = platformNormal;
        oneWay.isEnabled = oneWayEnabled;

        var ball = scene.Spawn("Ball", 0f, 20f);
        ball.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            ignoreGravity = true,
            fixedRotation = true,
        });
        ball.AddComponent(new CircleColliderComponent { Radius = 5f });
        var controller = ball.AddComponent<CharacterControllerComponent>();
        controller.UseGravity = true;
        controller.Gravity = 1200f;
        controller.MaxFallSpeed = 1000f;

        // Realistic gravity through the manager so the solver behaves like play
        // (the live Aether world gets the vector directly — PhysicsManager's
        // Gravity property is a stored setting only).
        scene.Physics.PhysicsSpace.Gravity = new Vector2(0f, 12f);

        return (scene, platform, ball, controller);
    }

    /// <summary>Frame loop: variable Update (controller velocity) + fixed ticks (physics step).</summary>
    private static void Step(GameScene scene, CharacterControllerComponent controller, int frames, bool ballMovesUp = false)
    {
        controller.VelocityY = ballMovesUp ? -300f : 0f;

        var accumulator = 0f;
        for(var frame = 0; frame < frames; frame++)
        {
            scene.Update(DeltaTime, playModeActive: true);
            accumulator += DeltaTime;
            while(accumulator >= DeltaTime)
            {
                scene.TickUpdate(DeltaTime, playModeActive: true);
                accumulator -= DeltaTime;
            }
        }
    }

    [Fact]
    public void BallLandsOnTheMarkedTopFace()
    {
        var (scene, platform, ball, controller) = CreateScene(new Vector2(0f, -1f), true);

        // Ball starts above the platform (smaller Y): falls, lands, rests.
        var transform = ball.GetComponent<TransformComponent>()!;
        transform.WorldPosition = new Vector2(0f, -20f);
        Step(scene, controller, 180);

        // Resting center = box half (4px) + circle radius (5px) above the platform.
        Assert.InRange(transform.WorldPosition.Y, -14f, -5f);
        Assert.True(transform.WorldPosition.Y < -4f, "ball must rest above the platform surface");
    }

    [Fact]
    public void BallFromBelowPassesThroughAndLandsOnTop()
    {
        var (scene, platform, ball, controller) = CreateScene(new Vector2(0f, -1f), true);

        // Ball starts below (larger Y), moving up through the platform; after
        // passing, gravity brings it back down and it must land on the top.
        Step(scene, controller, 240, ballMovesUp: true);

        var transform = ball.GetComponent<TransformComponent>()!;
        Assert.InRange(transform.WorldPosition.Y, -14f, -5f);
        Assert.True(transform.WorldPosition.Y < -4f, "ball must have passed through and landed on top");
    }

    [Fact]
    public void FlippedNormalMarksTheBottomFaceSolid()
    {
        var (scene, platform, ball, controller) = CreateScene(new Vector2(0f, 1f), true);

        // Ball starts below (larger Y), moving up: with the normal flipped the
        // bottom face is solid, so the ball is stopped at the underside and
        // never passes through. (It does not stay there — the controller keeps
        // integrating and it falls away after the up-tick ends.)
        float minY = TrackMinY(scene, controller, ball, 180);

        Assert.InRange(minY, 5f, 14f);
        Assert.True(minY > 4f, "ball must never pass through the solid bottom face");
    }

    [Fact]
    public void DisabledComponentActsAsASolidPlatform()
    {
        var (scene, platform, ball, controller) = CreateScene(new Vector2(0f, -1f), false);

        // isEnabled = false → no filtering: the ball below moving up must be
        // stopped by the underside (it cannot pass through).
        float minY = TrackMinY(scene, controller, ball, 120);

        Assert.InRange(minY, 5f, 14f);
        Assert.True(minY > 4f, "ball must never pass through the solid platform");
    }

    [Fact]
    public void ZeroNormalFallsBackToTheDefaultSolidTop()
    {
        var (scene, platform, ball, controller) = CreateScene(Vector2.Zero, true);

        // A zeroed PlatformNormal must behave exactly like the default solid
        // top (the filter maps zero back to (0,-1)): the ball launched from
        // below passes through, then lands on the top face. If zero meant
        // "always pass-through" it would never land.
        Step(scene, controller, 240, ballMovesUp: true);

        var transform = ball.GetComponent<TransformComponent>()!;
        Assert.InRange(transform.WorldPosition.Y, -14f, -5f);
        Assert.True(transform.WorldPosition.Y < -4f, "ball must have passed through and landed on the default solid top");
    }

    [Fact]
    public void RotatedPlatformSolidFaceFollowsTheBodyRotation()
    {
        // Platform body rotated 90°: the authored local top face (0,-1) now
        // points +X in scene space. With the component's scene-space normal
        // rotated to match, a ball approaching from the +X side moving -X is
        // stopped at the rotated face instead of passing through.
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var platform = scene.Spawn("Platform", 0f, 0f);
        platform.GetComponent<TransformComponent>()!.Rotation = MathF.PI / 2f;
        platform.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Static,
            ignoreGravity = true,
        });
        platform.AddComponent(new BoxColliderComponent { Size = new Vector2(128f, 8f) });
        var oneWay = platform.AddComponent<OneWayPlatformComponent>();
        oneWay.PlatformNormal = new Vector2(1f, 0f); // (0,-1) rotated by +90°
        oneWay.isEnabled = true;

        var ball = scene.Spawn("Ball", 40f, 0f);
        ball.AddComponent(new PhysicsBodyComponent
        {
            bodyType = BodyType.Dynamic,
            ignoreGravity = true,
            fixedRotation = true,
        });
        ball.AddComponent(new CircleColliderComponent { Radius = 5f });
        var controller = ball.AddComponent<CharacterControllerComponent>();
        controller.UseGravity = false;
        controller.VelocityX = -300f;

        scene.Physics.PhysicsSpace.Gravity = new Vector2(0f, 12f);

        // Box half (4px) + ball radius (5px): blocked at X ≈ +9. Track the
        // smallest X reached; crossing past ~-6 would mean pass-through.
        float minX = float.MaxValue;
        for(var frame = 0; frame < 120; frame++)
        {
            scene.Update(DeltaTime, playModeActive: true);
            scene.TickUpdate(DeltaTime, playModeActive: true);
            minX = Math.Min(minX, ball.GetComponent<TransformComponent>()!.WorldPosition.X);
        }

        Assert.InRange(minX, 5f, 14f);
        Assert.True(minX > 4f, "ball must be stopped by the rotated solid face");
    }

    /// <summary>Runs the frame loop and returns the smallest ball Y reached (the highest point it climbed to).</summary>
    private static float TrackMinY(GameScene scene, CharacterControllerComponent controller, GameObject ball, int frames)
    {
        controller.VelocityY = -300f;
        var ballTransform = ball.GetComponent<TransformComponent>()!;
        float minY = float.MaxValue;

        var accumulator = 0f;
        for(var frame = 0; frame < frames; frame++)
        {
            scene.Update(DeltaTime, playModeActive: true);
            accumulator += DeltaTime;
            while(accumulator >= DeltaTime)
            {
                scene.TickUpdate(DeltaTime, playModeActive: true);
                accumulator -= DeltaTime;
            }

            minY = Math.Min(minY, ballTransform.WorldPosition.Y);
        }

        return minY;
    }
}
