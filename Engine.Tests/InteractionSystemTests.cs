using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// <see cref="InteractionSystem"/> contract: proximity gating via
/// <see cref="InteractionComponent.InRange"/>, the interact press edge fires
/// <see cref="InteractionComponent.OnInteract"/>, empty
/// <see cref="InteractionComponent.InteractAction"/> falls back to the
/// interactor's own <c>InteractAction</c>, explicit per-target actions win,
/// and <see cref="InteractionComponent.OneShot"/> consumes the target.
/// </summary>
public sealed class InteractionSystemTests
{
    private const float DeltaTime = 0.1f;

    /// <summary>Counts OnInteract dispatches (GameEvent reflection target).</summary>
    public sealed class InteractionReceiver : GameComponent
    {
        public int Calls;
        public void OnInteract() => Calls++;
    }

    private static (GameScene Scene, SessionGlobals Session, NullInputSource Source, GameObject Target, InteractionComponent Interaction, InteractionReceiver Receiver, GameObject Player) CreateScene(
        float targetX)
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        session.InputManager.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Button("Interact", InputBinding.Key(Keys.E)),
            InputActionBinding.Button("Custom", InputBinding.Key(Keys.F)),
        }));

        var player = scene.Spawn("Player", 0f, 0f);
        var playerController = player.AddComponent<PlayerControllerComponent>();
        playerController.InteractAction = "Interact";

        var target = scene.Spawn("NPC", targetX, 0f);
        var interaction = target.AddComponent<InteractionComponent>();
        interaction.Radius = 50f;
        var receiver = target.AddComponent<InteractionReceiver>();
        interaction.OnInteract = new GameEvent
        {
            TargetGameObject = target,
            TargetComponentTypeName = nameof(InteractionReceiver),
            MethodName = nameof(InteractionReceiver.OnInteract),
        };

        return (scene, session, source, target, interaction, receiver, player);
    }

    private static void PressAndWait(GameScene scene, SessionGlobals session, NullInputSource source, Keys key)
    {
        source.KeyboardState = new KeyboardState(key);
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    private static void ReleaseAndWait(GameScene scene, SessionGlobals session, NullInputSource source)
    {
        source.KeyboardState = new KeyboardState();
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);
    }

    [Fact]
    public void PressEdgeInsideRadiusFiresTheTargetEvent()
    {
        var (scene, session, source, target, interaction, receiver, player) = CreateScene(targetX: 40f);

        Assert.False(interaction.InRange);
        PressAndWait(scene, session, source, Keys.E);

        Assert.True(interaction.InRange);
        Assert.Equal(1, receiver.Calls);
        Assert.Equal(player, interaction.LastInteractor);
    }

    [Fact]
    public void OutOfRangePressFiresNothing()
    {
        var (scene, session, source, target, interaction, receiver, player) = CreateScene(targetX: 200f);

        PressAndWait(scene, session, source, Keys.E);

        Assert.False(interaction.InRange);
        Assert.Equal(0, receiver.Calls);
    }

    [Fact]
    public void HoldingTheKeyFiresOncePerPressEdge()
    {
        var (scene, session, source, target, interaction, receiver, player) = CreateScene(targetX: 40f);

        PressAndWait(scene, session, source, Keys.E);
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true); // still held: no new edge
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);

        Assert.Equal(1, receiver.Calls);

        ReleaseAndWait(scene, session, source);
        PressAndWait(scene, session, source, Keys.E);
        Assert.Equal(2, receiver.Calls);
    }

    [Fact]
    public void OneShotConsumesAfterTheFirstInteraction()
    {
        var (scene, session, source, target, interaction, receiver, player) = CreateScene(targetX: 40f);
        interaction.OneShot = true;

        PressAndWait(scene, session, source, Keys.E);
        Assert.Equal(1, receiver.Calls);

        ReleaseAndWait(scene, session, source);
        PressAndWait(scene, session, source, Keys.E);
        Assert.Equal(1, receiver.Calls); // consumed: in range, but dormant
        Assert.True(interaction.InRange);
    }

    [Fact]
    public void OnePressFiresExactlyTheNearestOverlappingTarget()
    {
        var context = new EngineContext { PlayState = true };
        var source = new NullInputSource();
        var session = new SessionGlobals(context, source);
        var scene = new GameScene(context, session: session);

        session.InputManager.SetActionMap(new InputActionMap(new[]
        {
            InputActionBinding.Button("Interact", InputBinding.Key(Keys.E)),
        }));

        var player = scene.Spawn("Player", 0f, 0f);
        player.AddComponent<PlayerControllerComponent>().InteractAction = "Interact";

        // Two overlapping in-range targets: NEAR (10px) added first, FAR (40px) second.
        var near = scene.Spawn("NearNPC", 10f, 0f);
        var nearInteraction = near.AddComponent<InteractionComponent>();
        nearInteraction.Radius = 50f;
        var nearReceiver = near.AddComponent<InteractionReceiver>();
        nearInteraction.OnInteract = new GameEvent
        {
            TargetGameObject = near,
            TargetComponentTypeName = nameof(InteractionReceiver),
            MethodName = nameof(InteractionReceiver.OnInteract),
        };

        var far = scene.Spawn("FarNPC", 40f, 0f);
        var farInteraction = far.AddComponent<InteractionComponent>();
        farInteraction.Radius = 50f;
        var farReceiver = far.AddComponent<InteractionReceiver>();
        farInteraction.OnInteract = new GameEvent
        {
            TargetGameObject = far,
            TargetComponentTypeName = nameof(InteractionReceiver),
            MethodName = nameof(InteractionReceiver.OnInteract),
        };

        // One press edge inside both radii: exactly ONE target fires — the
        // one nearest the interactor (10px vs 40px → NearNPC).
        source.KeyboardState = new KeyboardState(Keys.E);
        session.InputManager.Update();
        scene.Update(DeltaTime, playModeActive: true);

        Assert.Equal(1, nearReceiver.Calls);
        Assert.Equal(0, farReceiver.Calls);

        // Both targets report proximity honestly even though only one fired.
        Assert.True(nearInteraction.InRange);
        Assert.True(farInteraction.InRange);
    }

    [Fact]
    public void ExplicitActionWinsOverThePlayerFallback()
    {
        var (scene, session, source, target, interaction, receiver, player) = CreateScene(targetX: 40f);
        interaction.InteractAction = "Custom";

        PressAndWait(scene, session, source, Keys.E); // the player's action only
        Assert.Equal(0, receiver.Calls);

        ReleaseAndWait(scene, session, source);
        PressAndWait(scene, session, source, Keys.F); // the target's action
        Assert.Equal(1, receiver.Calls);
    }
}
