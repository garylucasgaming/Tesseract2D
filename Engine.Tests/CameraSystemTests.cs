using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

public sealed class CameraSystemTests
{
    private static (GameScene Scene, EngineContext Context) Scene(bool playing)
    {
        var context = new EngineContext { PlayState = playing };
        var scene = new GameScene(context);
        return (scene, context);
    }

    private static GameCameraComponent AddCamera(GameObject entity)
    {
        entity.AddComponent<TransformComponent>();
        return entity.AddComponent<GameCameraComponent>();
    }

    [Fact]
    public void PlayModeDrivesTheSceneCameraFromTheTransform()
    {
        var (scene, _) = Scene(playing: true);
        var entity = scene.Spawn("CameraRig", 100f, 200f);
        var camera = AddCamera(entity);
        camera.Zoom = 2f;
        camera.Offset = new Vector2(10f, -20f);

        scene.Update(0.016f, playModeActive: true);

        Assert.True(scene.HasActiveCamera);
        Assert.Equal(new Vector2(110f, 180f), scene.ActiveCamera.Position);
        Assert.Equal(2f, scene.ActiveCamera.Zoom);
        Assert.Equal(110f, camera.Position.X);
        Assert.Equal(180f, camera.Position.Y);
    }

    [Fact]
    public void PlayModeCarriesTheCameraBackgroundIntoTheSceneCamera()
    {
        var (scene, _) = Scene(playing: true);
        var entity = scene.Spawn("CameraRig", 0f, 0f);
        var camera = AddCamera(entity);
        camera.BackgroundColor = new Vector4(0.1f, 0.2f, 0.3f, 0.4f);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(new Vector4(0.1f, 0.2f, 0.3f, 0.4f), scene.ActiveCamera.BackgroundColor);
    }

    [Fact]
    public void NoAuthoredCameraLeavesTheEditorCameraInCharge()
    {
        var (scene, _) = Scene(playing: true);
        scene.Spawn("Empty", 5f, 5f);

        scene.Update(0.016f, playModeActive: true);

        Assert.False(scene.HasActiveCamera);
        Assert.Equal(0f, scene.ActiveCamera.Position.X);
    }

    [Fact]
    public void EditModeNeverClaimsTheSceneCamera()
    {
        var (scene, _) = Scene(playing: false);
        var entity = scene.Spawn("CameraRig", 1f, 2f);
        AddCamera(entity);

        scene.Update(0.016f, playModeActive: false);

        Assert.False(scene.HasActiveCamera);
    }

    [Fact]
    public void FollowTargetAnchorsTheCameraWithOffsetAndDeadZone()
    {
        var (scene, _) = Scene(playing: true);
        var rig = scene.Spawn("CameraRig", 0f, 0f);
        var camera = AddCamera(rig);
        var target = scene.Spawn("Player", 500f, 500f);
        camera.FollowTarget = target;
        camera.FollowOffset = new Vector2(0f, -100f);
        camera.Offset = new Vector2(50f, 0f);

        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(550f, 400f), scene.ActiveCamera.Position);

        // Within the dead zone the camera does not move.
        camera.DeadZone = 40f;
        target.GetComponent<TransformComponent>()!.X = 520f;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(550f, 400f), scene.ActiveCamera.Position);

        // Beyond it the camera tracks the anchor again.
        target.GetComponent<TransformComponent>()!.X = 700f;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(750f, 400f), scene.ActiveCamera.Position);
    }

    [Fact]
    public void FollowSmoothingTrailsTowardTheAnchor()
    {
        var (scene, _) = Scene(playing: true);
        var rig = scene.Spawn("CameraRig", 0f, 0f);
        var camera = AddCamera(rig);
        camera.FollowSmoothing = 10f;

        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(0f, scene.ActiveCamera.Position.X);

        var transform = rig.GetComponent<TransformComponent>()!;
        transform.X = 200f;
        scene.Update(0.016f, playModeActive: true);

        var first = scene.ActiveCamera.Position.X;
        Assert.True(first > 0f && first < 200f);

        scene.Update(0.016f, playModeActive: true);
        Assert.True(scene.ActiveCamera.Position.X > first);
    }

    [Fact]
    public void LimitsClampTheOutput()
    {
        var (scene, _) = Scene(playing: true);
        var rig = scene.Spawn("CameraRig", 5000f, 5000f);
        var camera = AddCamera(rig);
        camera.LimitEnabled = true;
        camera.LimitLeft = 0;
        camera.LimitTop = 0;
        camera.LimitRight = 800;
        camera.LimitBottom = 600;

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(new Vector2(800f, 600f), scene.ActiveCamera.Position);
    }

    [Fact]
    public void SnapToPixelsRoundsTheFinalPosition()
    {
        var (scene, _) = Scene(playing: true);
        var rig = scene.Spawn("CameraRig", 10.4f, 20.6f);
        var camera = AddCamera(rig);
        camera.SnapToPixels = true;

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(new Vector2(10f, 21f), scene.ActiveCamera.Position);
    }

    [Fact]
    public void IgnoreRotationKeepsTheViewAxisAligned()
    {
        var (scene, _) = Scene(playing: true);
        var rig = scene.Spawn("CameraRig", 0f, 0f);
        var camera = AddCamera(rig);
        camera.Rotation = MathF.PI / 4f;

        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(MathF.PI / 4f, scene.ActiveCamera.Rotation, 5);

        camera.IgnoreRotation = true;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(0f, scene.ActiveCamera.Rotation);
    }

    [Fact]
    public void FirstAddedCameraWinsAndPrimariesArePreferred()
    {
        var (scene, _) = Scene(playing: true);
        var first = scene.Spawn("CamA", 10f, 10f);
        AddCamera(first);
        var second = scene.Spawn("CamB", 90f, 90f);
        var secondCamera = AddCamera(second);

        // First added camera drives the scene regardless of hash order.
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(10f, 10f), scene.ActiveCamera.Position);

        // Disabling it falls through to the next camera.
        first.GetComponent<GameCameraComponent>()!.isEnabled = false;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(90f, 90f), scene.ActiveCamera.Position);

        // Re-enabling with both non-primary returns to first-added order.
        var firstCamera = first.GetComponent<GameCameraComponent>()!;
        firstCamera.isEnabled = true;
        firstCamera.IsPrimary = false;
        secondCamera.IsPrimary = false;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(10f, 10f), scene.ActiveCamera.Position);

        // A primary is preferred over a non-primary, even when added later.
        secondCamera.IsPrimary = true;
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new Vector2(90f, 90f), scene.ActiveCamera.Position);
    }

    [Fact]
    public void NewPlaySessionReseedsSmoothingState()
    {
        var (scene, context) = Scene(playing: true);
        var rig = scene.Spawn("CameraRig", 0f, 0f);
        var camera = AddCamera(rig);
        camera.FollowSmoothing = 5f;

        scene.Update(0.016f, playModeActive: true);
        var transform = rig.GetComponent<TransformComponent>()!;
        transform.X = 300f;
        scene.Update(0.016f, playModeActive: true);
        Assert.True(scene.ActiveCamera.Position.X < 300f);

        context.PlayState = false;
        scene.Systems.cameraSystem.TickWhenNotPlaying();
        Assert.False(scene.HasActiveCamera);

        transform.X = 0f;
        context.PlayState = true;
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(0f, scene.ActiveCamera.Position.X);
    }

    [Fact]
    public void DisabledCameraStaysSilent()
    {
        var (scene, _) = Scene(playing: true);
        var entity = scene.Spawn("CameraRig", 10f, 10f);
        var camera = AddCamera(entity);
        camera.isEnabled = false;

        scene.Update(0.016f, playModeActive: true);

        Assert.False(scene.HasActiveCamera);
    }

    [Fact]
    public void CameraSettingsRoundTrip()
    {
        var target = new GameObject { Name = "Player" };
        var source = new GameCameraComponent
        {
            IsPrimary = false,
            Zoom = 1.5f,
            Rotation = 0.25f,
            IgnoreRotation = true,
            FollowTarget = target,
            FollowOffset = new Vector2(1f, 2f),
            FollowSmoothing = 4f,
            LimitEnabled = true,
            LimitLeft = -10,
            LimitTop = -20,
            LimitRight = 800,
            LimitBottom = 600,
            LimitSmoothed = true,
            DeadZone = 12f,
            Offset = new Vector2(3f, 4f),
            SnapToPixels = true,
            BackgroundColor = new Vector4(0.2f, 0.4f, 0.8f, 0.5f),
        };

        var exported = Engine.Core.Serialization.ComponentSerializer.ExportComponent(source);
        var loaded = new GameCameraComponent();
        Engine.Core.Serialization.ComponentSerializer.ImportComponent(loaded, exported);
        Engine.Core.Serialization.ComponentSerializer.ResolveComponentReferences(
            loaded,
            exported,
            new System.Collections.Generic.Dictionary<Guid, GameObject> { [target.Id] = target });

        Assert.False(loaded.IsPrimary);
        Assert.Equal(1.5f, loaded.Zoom);
        Assert.Equal(0.25f, loaded.Rotation);
        Assert.True(loaded.IgnoreRotation);
        Assert.Same(target, loaded.FollowTarget);
        Assert.Equal(new Vector2(1f, 2f), loaded.FollowOffset);
        Assert.Equal(4f, loaded.FollowSmoothing);
        Assert.True(loaded.LimitEnabled);
        Assert.Equal(-10, loaded.LimitLeft);
        Assert.Equal(-20, loaded.LimitTop);
        Assert.Equal(800, loaded.LimitRight);
        Assert.Equal(600, loaded.LimitBottom);
        Assert.True(loaded.LimitSmoothed);
        Assert.Equal(12f, loaded.DeadZone);
        Assert.Equal(new Vector2(3f, 4f), loaded.Offset);
        Assert.True(loaded.SnapToPixels);
        Assert.Equal(new Vector4(0.2f, 0.4f, 0.8f, 0.5f), loaded.BackgroundColor);
        Assert.False(exported.ContainsKey("Position"));
        Assert.False(exported.ContainsKey("TargetPosition"));
    }
}
