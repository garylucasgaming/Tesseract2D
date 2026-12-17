using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Tests;

/// <summary>
/// <see cref="PathFollowerSystem"/> contract: linear waypoint advance, Loop
/// wrap, PingPong reversal, Once completion, waypoint dwell and the
/// relative-to-start path space.
/// </summary>
public sealed class PathFollowerSystemTests
{
    private const float DeltaTime = 0.1f;

    private static (GameScene Scene, GameObject Entity, PathFollowerComponent Follower, TransformComponent Transform) CreateScene(
        params Vector2[] waypoints)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var entity = scene.Spawn("Mover", 0f, 0f);
        var follower = entity.AddComponent<PathFollowerComponent>();
        follower.MoveSpeed = 100f;
        follower.Waypoints = new System.Collections.Generic.List<Vector2>(waypoints);
        return (scene, entity, follower, entity.GetComponent<TransformComponent>()!);
    }

    [Fact]
    public void MovesTowardWaypointsAtSpeedAndWrapsInLoopMode()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(100f, 0f), new Vector2(100f, 100f));

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(10f, transform.X, 3f); // 100 px/s * 0.1 s
        Assert.Equal(0f, transform.Y, 3f);
        Assert.True(follower.IsMoving);
        Assert.Equal(0, follower.CurrentWaypointIndex);

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(20f, transform.X, 3f);

        // Eight more frames: 20 + 80 = 100 → snap to waypoint 0, advance to 1.
        for(var i = 0; i < 8; i++)
            scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);
        Assert.Equal(0f, transform.Y, 3f);
        Assert.Equal(1, follower.CurrentWaypointIndex);

        // Nine frames toward (100,100): Y = 10..90.
        for(var i = 0; i < 9; i++)
            scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);
        Assert.Equal(90f, transform.Y, 3f);

        // One more frame snaps to (100,100) and wraps to waypoint 0 (Loop).
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);
        Assert.Equal(100f, transform.Y, 3f);
        Assert.Equal(0, follower.CurrentWaypointIndex);
        Assert.True(follower.IsMoving);
    }

    [Fact]
    public void PingPongReversesDirectionAtTheEnds()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(100f, 0f), new Vector2(200f, 0f));
        follower.LoopMode = PathLoopMode.PingPong;

        for(var i = 0; i < 10; i++)
            scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);
        Assert.Equal(1, follower.CurrentWaypointIndex);

        // Nine frames toward (200,0): X = 110..190.
        for(var i = 0; i < 9; i++)
            scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(190f, transform.X, 3f);

        // Snap at the end → direction flips → movement heads back.
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(200f, transform.X, 3f);
        Assert.Equal(0, follower.CurrentWaypointIndex);

        scene.Update(DeltaTime, playModeActive: true);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(180f, transform.X, 3f);
        Assert.True(follower.IsMoving);
    }

    [Fact]
    public void OnceModeCompletesAtTheFinalWaypoint()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(50f, 0f));
        follower.LoopMode = PathLoopMode.Once;

        for(var i = 0; i < 10; i++)
            scene.Update(DeltaTime, playModeActive: true);

        Assert.Equal(50f, transform.X, 3f);
        Assert.True(follower.Completed);
        Assert.False(follower.IsMoving);

        // Completed: further ticks never move the entity again.
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(50f, transform.X, 3f);
    }

    [Fact]
    public void DwellAtWaypointPausesThenAdvances()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(100f, 0f), new Vector2(0f, 0f));
        follower.PauseAtWaypoint = 0.2f; // 2 frames at DeltaTime

        for(var i = 0; i < 10; i++)
            scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);

        // Dwell frame 1: parked at the waypoint, not moving.
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);
        Assert.False(follower.IsMoving);

        // Dwell frame 2 → timer satisfied → wrap to waypoint 0 (Loop), and
        // the advance frame itself does not move yet.
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(100f, transform.X, 3f);
        Assert.True(follower.IsMoving);

        // Next frame moves back toward (0,0).
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(90f, transform.X, 3f);
    }

    [Fact]
    public void RelativeWaypointsResolveAgainstTheCapturedStart()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(10f, 0f));
        transform.WorldPosition = new Vector2(500f, 300f);

        scene.Update(DeltaTime, playModeActive: true);

        // Target = captured origin (500,300) + (10,0) → moving right.
        Assert.Equal(510f, transform.X, 3f);
        Assert.Equal(300f, transform.Y, 3f);
        Assert.Equal(new Vector2(500f, 300f), follower.PathOrigin);
    }

    [Fact]
    public void AbsolutePathTargetsScenePositions()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(200f, 400f));
        follower.AbsolutePath = true;

        // Straight-line movement toward (200,400): 10px/frame along the
        // normalized direction (200,400)/|.| → (4.472, 8.944).
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(4.472f, transform.X, 3);
        Assert.Equal(8.944f, transform.Y, 3);
    }

    [Fact]
    public void EditModeTicksNeverMoveTheEntity()
    {
        var (scene, entity, follower, transform) = CreateScene(new Vector2(100f, 0f));
        scene.Update(DeltaTime, playModeActive: false);
        Assert.Equal(0f, transform.X, 3f);
    }
}
