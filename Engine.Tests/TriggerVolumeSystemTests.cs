using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Doc 35 §4.4: <see cref="TriggerVolumeComponent"/> /
/// <see cref="TriggerVolumeSystem"/> — filtered enter/stay/exit semantics,
/// one-shot consumption with deferred disable, and reentrancy safety.
/// </summary>
public sealed class TriggerVolumeSystemTests
{
    private const float DeltaTime = 0.1f;

    private static (GameScene Scene, GameObject VolumeEntity, TriggerVolumeComponent Volume) CreateScene(
        float width = 64f, float height = 64f)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        var volumeEntity = scene.Spawn("Volume", 100f, 100f);
        var volume = volumeEntity.AddComponent<TriggerVolumeComponent>();
        volume.Width = width;
        volume.Height = height;
        return (scene, volumeEntity, volume);
    }

    private static GameObject SpawnMover(GameScene scene, float x, float y, string name = "Mover")
    {
        var mover = scene.Spawn(name, x, y);
        mover.GetComponent<TransformComponent>()!.X = x;
        mover.GetComponent<TransformComponent>()!.Y = y;
        return mover;
    }

    private static void MoveTo(GameObject mover, float x, float y)
    {
        mover.GetComponent<TransformComponent>()!.X = x;
        mover.GetComponent<TransformComponent>()!.Y = y;
    }

    [Fact]
    public void FiresEnterStayExitAsTheMoverCrossesTheVolume()
    {
        var (scene, _, volume) = CreateScene();
        var mover = SpawnMover(scene, 100f, 100f);

        var entered = new List<GameObject>();
        var stayed = new List<GameObject>();
        var exited = new List<GameObject>();
        volume.Entered += entered.Add;
        volume.Stay += stayed.Add;
        volume.Exited += exited.Add;

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Single(entered, mover);
        Assert.Empty(stayed);
        Assert.Empty(exited);
        Assert.Equal(1, volume.OccupantCount);

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Single(stayed, mover);
        Assert.Single(entered, mover); // no duplicate enter

        MoveTo(mover, 300f, 300f);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Single(exited, mover);
        Assert.Equal(0, volume.OccupantCount);
        Assert.False(volume.HasOccupants);

        // Re-entry fires a new enter (no one-shot).
        MoveTo(mover, 100f, 100f);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(2, entered.Count);
    }

    [Fact]
    public void VolumeEntityNeverTriggersItself()
    {
        var (scene, volumeEntity, volume) = CreateScene(width: 1000f, height: 1000f);
        volume.Entered += _ => Assert.Fail("the volume entity must not trigger its own volume");

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(0, volume.OccupantCount);
    }

    [Fact]
    public void FilterComponentTypeOnlyAcceptsMatchingEntities()
    {
        var (scene, _, volume) = CreateScene();
        volume.FilterComponentType = nameof(HealthComponent);

        var plain = SpawnMover(scene, 100f, 100f, "Plain");
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(0, volume.OccupantCount); // no HealthComponent → filtered out

        plain.AddComponent<HealthComponent>();
        var entered = new List<GameObject>();
        volume.Entered += entered.Add;
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Single(entered, plain);
    }

    [Fact]
    public void OneShotDisablesDeferredAndStaysDormantUntilReEnabled()
    {
        var (scene, volumeEntity, volume) = CreateScene();
        volume.OneShot = true;
        var mover = SpawnMover(scene, 100f, 100f);

        var enteredCount = 0;
        volume.Entered += _ => enteredCount++;

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, enteredCount);
        Assert.True(volume.IsConsumed);
        Assert.False(volume.isEnabled); // deferred to the end of the update

        MoveTo(mover, 300f, 300f);
        scene.Update(DeltaTime, playModeActive: true);
        MoveTo(mover, 100f, 100f);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, enteredCount); // disabled volume fires nothing

        volume.isEnabled = true; // re-enable restarts clean
        MoveTo(mover, 300f, 300f);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.False(volume.IsConsumed); // clean restart state while nobody is inside

        MoveTo(mover, 100f, 100f);
        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(2, enteredCount);
        Assert.True(volume.IsConsumed); // and one-shot re-arms after its new first enter
    }

    [Fact]
    public void HandlerDestroyingTheVolumeDuringEnterDoesNotReenterOrSkip()
    {
        var (scene, volumeEntity, volume) = CreateScene();
        volume.OneShot = true;
        SpawnMover(scene, 100f, 100f);

        var enteredCount = 0;
        volume.Entered += _ =>
        {
            enteredCount++;
            volumeEntity.Destroy(); // reentrancy stress from inside the event
        };

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, enteredCount);
        Assert.True(volumeEntity._isDestroyed);

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, enteredCount); // destroyed volume fires nothing further
    }

    [Fact]
    public void HandlerDestroyingAStayOccupantDoesNotCorruptThePass()
    {
        var (scene, _, volume) = CreateScene();
        var mover = SpawnMover(scene, 100f, 100f);

        var enterCount = 0;
        volume.Entered += e =>
        {
            enterCount++;
            e.Destroy(); // destroy the enterer from inside its own event
        };

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, enterCount);

        scene.Update(DeltaTime, playModeActive: true);
        Assert.Equal(1, enterCount);
        Assert.Equal(0, volume.OccupantCount); // destroyed entity left the inside-set
    }

    [Fact]
    public void PausedSceneDoesNotFireTriggerEvents()
    {
        var (scene, _, volume) = CreateScene();
        SpawnMover(scene, 100f, 100f);
        volume.Entered += _ => Assert.Fail("paused scene must not resolve triggers");

        scene.Update(DeltaTime, playModeActive: false);
        Assert.Equal(0, volume.OccupantCount);
    }
}
