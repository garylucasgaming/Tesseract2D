using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Slice C runtime tests: AnimTreeComponent/AnimTreeSystem drive the sibling
/// AnimationComponent on state entry, and trigger / completion / exit-time
/// transitions chain states. Trees are written to a scratch AnimTrees folder and
/// loaded through the asset key, exactly as in play mode.
/// </summary>
public class AnimTreeRuntimeTests
{
    private static Spritesheet Sheet()
    {
        var sheet = new Spritesheet
        {
            Name = "sheet",
            TexturePath = "tiles/sheet",
            CellWidth = 16,
            CellHeight = 16,
        };
        sheet.ConfigureGrid(4 * 16, 1 * 16);
        return sheet;
    }

    private static AnimTreeState State(
        string id,
        string sheetPath = "player/idle",
        int[]? frames = null,
        float? fps = null,
        bool? loop = null)
    {
        var state = new AnimTreeState
        {
            Id = id,
            DisplayName = id.ToUpperInvariant(),
            SheetPath = sheetPath,
            Fps = fps,
            Loop = loop,
        };
        if (frames is not null)
            state.Frames.AddRange(frames);
        return state;
    }

    private static AnimTreeTransition Transition(
        string from,
        string to,
        string trigger = "",
        float exitTime = 0f,
        int priority = 0) => new()
    {
        FromStateId = from,
        ToStateId = to,
        Trigger = trigger,
        ExitTimeFraction = exitTime,
        Priority = priority,
    };

    /// <summary>Saves a tree under a scratch project root and returns its context.</summary>
    private static EngineContext ProjectWithTree(string key, AnimTree tree)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), $"animtree-runtime-{Guid.NewGuid():N}"),
            CurrentProjectName = "Demo",
            PlayState = true,
        };
        Directory.CreateDirectory(context.AnimTreesPath);
        AnimTreeSerializer.Save(tree, AnimTree.ResolvePath(key, context)!);
        return context;
    }

    private static (GameScene Scene, AnimationComponent Animation, AnimTreeComponent Tree) Rig(EngineContext context)
    {
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        entity.AddComponent<SpriteComponent>();
        var animation = entity.AddComponent<AnimationComponent>();
        animation.SpriteSheetPath = "authored/look";
        var tree = entity.AddComponent<AnimTreeComponent>();
        tree.AnimTreePath = "combat";

        scene.Systems.animationSystem.SheetResolver = _ => Sheet();
        scene.Systems.animTreeSystem.SheetResolver = _ => Sheet();
        return (scene, animation, tree);
    }

    private static AnimTree IdleAttackTree()
    {
        var tree = new AnimTree { Name = "Combat", EntryStateId = "idle" };
        tree.States.Add(State("idle", "player/idle", new[] { 0, 1 }, fps: 12f, loop: true));
        tree.States.Add(State("attack", "player/attack", new[] { 2, 3 }, fps: 24f, loop: false));
        tree.Transitions.Add(Transition("idle", "attack", trigger: "Attack", exitTime: 0f));
        return tree;
    }

    // --- state entry drives the sibling AnimationComponent -------------------

    [Fact]
    public void PlayEntersEntryStateAndDrivesTheAnimation()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, animation, tree) = Rig(context);

        tree.Play();
        scene.Update(0.016f, playModeActive: true);

        Assert.True(tree.IsPlaying);
        Assert.Equal("idle", tree.CurrentStateId);
        Assert.Equal("player/idle", animation.SpriteSheetPath);
        Assert.Equal(new[] { 0, 1 }, animation.Frames);
        Assert.Equal(12f, animation.Fps);
        Assert.True(animation.Loop);
        Assert.True(animation.Playing);
        Assert.Equal(0, animation.CurrentFrame);
    }

    [Fact]
    public void StateOverridesApplyOnEntryAndNullsKeepAnimationValues()
    {
        var tree = new AnimTree { Name = "Overrides", EntryStateId = "idle" };
        tree.States.Add(State("idle", "player/idle", new[] { 0, 1 }, fps: 12f, loop: true));
        var attack = State("attack", "player/attack", new[] { 2, 3 }, fps: 24f);
        attack.Speed = 2f; // Loop stays null: the animation's current value survives.
        tree.States.Add(attack);
        tree.Transitions.Add(Transition("idle", "attack", trigger: "Attack"));

        var context = ProjectWithTree("combat", tree);
        var (scene, animation, component) = Rig(context);

        component.Play();
        scene.Update(0.016f, playModeActive: true);
        component.SetTrigger("Attack");
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal("attack", component.CurrentStateId);
        Assert.Equal("player/attack", animation.SpriteSheetPath);
        Assert.Equal(new[] { 2, 3 }, animation.Frames);
        Assert.Equal(24f, animation.Fps);
        Assert.Equal(2f, animation.Speed);
        Assert.True(animation.Loop); // null override keeps the idle state's value
        Assert.True(animation.Playing);
        Assert.Equal(0, animation.CurrentFrame);
    }

    // --- trigger transitions -------------------------------------------------

    [Fact]
    public void TriggerTransitionFiresOnceAndConsumesTheTrigger()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, animation, tree) = Rig(context);

        tree.Play();
        scene.Update(0.016f, playModeActive: true);

        tree.SetTrigger("Attack");
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal("attack", tree.CurrentStateId);
        Assert.Empty(tree.PendingTriggers); // consumed by the transition

        // No new trigger: the tree stays in attack (no idle->attack from here).
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("attack", tree.CurrentStateId);
        Assert.Equal(new[] { 2, 3 }, animation.Frames);
    }

    [Fact]
    public void TriggerStaysPendingUntilATransitionUsesIt()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, _, tree) = Rig(context);

        tree.SetTrigger("Attack");
        tree.Play();
        scene.Update(0.016f, playModeActive: true);

        // The trigger fired before Play was immediately consumed by the entry
        // state's transition on the first tick after starting.
        Assert.Equal("attack", tree.CurrentStateId);
        Assert.Empty(tree.PendingTriggers);
    }

    // --- completion / exit-time transitions ---------------------------------

    [Fact]
    public void CompletionTransitionFiresWhenANonLoopingStateFinishes()
    {
        var tree = new AnimTree { Name = "Chained", EntryStateId = "idle" };
        tree.States.Add(State("idle", "player/idle", new[] { 0, 1 }, fps: 10f, loop: false));
        tree.States.Add(State("done", "player/done", new[] { 0 }, fps: 10f, loop: true));
        tree.Transitions.Add(Transition("idle", "done", exitTime: 1f)); // no trigger: pure completion

        var context = ProjectWithTree("combat", tree);
        var (scene, animation, component) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("idle", component.CurrentStateId); // one frame in, not done

        // Second interval finishes the two-frame animation; the transition
        // fires on the same tick (the tree runs after AnimationSystem).
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("done", component.CurrentStateId);
        Assert.True(animation.Playing); // re-armed by the new state's entry
        Assert.Equal(0, animation.CurrentFrame);
    }

    [Fact]
    public void ExitTimeFractionGatesALoopingTransition()
    {
        var tree = new AnimTree { Name = "LoopChain", EntryStateId = "idle" };
        tree.States.Add(State("idle", "player/idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: true));
        tree.States.Add(State("done", "player/done", new[] { 0 }, fps: 10f, loop: true));
        tree.Transitions.Add(Transition("idle", "done", exitTime: 0.5f));

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true); // 1 of 4 frames played
        Assert.Equal("idle", component.CurrentStateId);

        scene.Update(0.1f, playModeActive: true); // 2 of 4 frames played = 50%
        Assert.Equal("done", component.CurrentStateId);
    }

    // --- Play / Stop / SetTrigger -------------------------------------------

    [Fact]
    public void StopHaltsTheTreeAndDropsPendingTriggers()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, animation, tree) = Rig(context);

        tree.Play();
        tree.SetTrigger("Attack");
        tree.Stop();

        Assert.False(tree.IsPlaying);
        Assert.True(tree.StoppedByRequest);
        Assert.Empty(tree.PendingTriggers);

        scene.Update(0.016f, playModeActive: true);

        Assert.Equal(string.Empty, tree.CurrentStateId); // never entered a state
        Assert.Equal("authored/look", animation.SpriteSheetPath); // animation untouched
    }

    [Fact]
    public void AutoPlayStartsTheTreeAndStopKeepsItDown()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, _, tree) = Rig(context);

        tree.AutoPlay = true;
        scene.Update(0.016f, playModeActive: true);
        Assert.True(tree.IsPlaying);
        Assert.Equal("idle", tree.CurrentStateId);

        tree.Stop();
        scene.Update(0.016f, playModeActive: true);
        Assert.False(tree.IsPlaying);
        Assert.Equal(string.Empty, tree.CurrentStateId);
    }

    [Fact]
    public void GameEventsInvokePlayStopAndParameterlessSetTrigger()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, _, tree) = Rig(context);
        tree.DefaultTrigger = "Attack";

        var play = new GameEvent { TargetGameObject = tree.gameObject, TargetComponentTypeName = "AnimTreeComponent", MethodName = "Play" };
        play.Invoke();
        Assert.True(tree.IsPlaying);

        var trigger = new GameEvent { TargetGameObject = tree.gameObject, TargetComponentTypeName = "AnimTreeComponent", MethodName = "SetTrigger" };
        trigger.Invoke();
        Assert.Contains("Attack", tree.PendingTriggers);

        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("attack", tree.CurrentStateId);

        var stop = new GameEvent { TargetGameObject = tree.gameObject, TargetComponentTypeName = "AnimTreeComponent", MethodName = "Stop" };
        stop.Invoke();
        Assert.False(tree.IsPlaying);
    }

    // --- coexistence ---------------------------------------------------------

    [Fact]
    public void EntityWithoutATreeAnimatesUnchanged()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, _, tree) = Rig(context);

        var plain = scene.Spawn("Plain");
        plain.AddComponent<SpriteComponent>();
        var plainAnimation = plain.AddComponent<AnimationComponent>();
        plainAnimation.SpriteSheetPath = "heroes";
        plainAnimation.Fps = 10f;

        // The tree entity never plays, so its animation stays authored.
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal(1, plainAnimation.CurrentFrame);
        Assert.Equal(string.Empty, tree.CurrentStateId);
    }
}
