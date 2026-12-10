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
/// loaded through the asset key, exactly as in play mode. States bind separate
/// animation clips; a legacy tree with inline sheet payloads loads through a
/// synthesized implicit clip and must play identically.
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

    /// <summary>
    /// Adds a bound pair to the tree: one animation clip (the sheet payload)
    /// plus one state referencing it, mirroring the editor's binding edge.
    /// </summary>
    private static AnimTreeState State(
        AnimTree tree,
        string id,
        string sheetPath = "player/idle",
        int[]? frames = null,
        float? fps = null,
        bool? loop = null,
        float? speed = null)
    {
        var animation = new AnimTreeAnimation
        {
            Id = $"anim-{id}",
            SheetPath = sheetPath,
            Fps = null,
            Loop = null,
            Speed = null,
        };
        if (frames is not null)
            animation.Frames.AddRange(frames);
        tree.Animations.Add(animation);

        var state = new AnimTreeState
        {
            Id = id,
            DisplayName = id.ToUpperInvariant(),
            AnimationId = animation.Id,
            Fps = fps,
            Loop = loop,
            Speed = speed,
        };
        tree.States.Add(state);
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
        State(tree, "idle", "player/idle", new[] { 0, 1 }, fps: 12f, loop: true);
        State(tree, "attack", "player/attack", new[] { 2, 3 }, fps: 24f, loop: false);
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
        State(tree, "idle", "player/idle", new[] { 0, 1 }, fps: 12f, loop: true);
        var attack = State(tree, "attack", "player/attack", new[] { 2, 3 }, fps: 24f);
        attack.Speed = 2f; // Loop stays null: the animation's current value survives.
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

    // --- shared clips ----------------------------------------------------------

    [Fact]
    public void SharedAnimationServesTwoStatesWithDifferentOverrides()
    {
        // Walk/Run reuse one clip; the states differ only in playback
        // overrides — the reuse win of separating states from animations.
        var tree = new AnimTree { Name = "Shared", EntryStateId = "walk" };
        var sharedClip = new AnimTreeAnimation
        {
            Id = "anim-move",
            SheetPath = "player/move",
            Fps = 8f,
            Loop = true,
            Speed = 1f,
        };
        sharedClip.Frames.AddRange(new[] { 0, 1, 2, 3 });
        tree.Animations.Add(sharedClip);

        var walk = new AnimTreeState { Id = "walk", DisplayName = "WALK", AnimationId = "anim-move" };
        var run = new AnimTreeState { Id = "run", DisplayName = "RUN", AnimationId = "anim-move", Fps = 24f, Speed = 1.5f };
        tree.States.Add(walk);
        tree.States.Add(run);
        tree.Transitions.Add(Transition("walk", "run", trigger: "Run"));

        var context = ProjectWithTree("combat", tree);
        var (scene, animation, component) = Rig(context);

        component.Play();
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("walk", component.CurrentStateId);
        Assert.Equal(new[] { 0, 1, 2, 3 }, animation.Frames);
        Assert.Equal(8f, animation.Fps); // animation defaults when the state overrides nothing
        Assert.Equal(1f, animation.Speed);
        Assert.True(animation.Loop);

        component.SetTrigger("Run");
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("run", component.CurrentStateId);
        Assert.Equal("player/move", animation.SpriteSheetPath); // same clip
        Assert.Equal(new[] { 0, 1, 2, 3 }, animation.Frames);
        Assert.Equal(24f, animation.Fps); // state override wins
        Assert.Equal(1.5f, animation.Speed);
        Assert.True(animation.Loop); // null override keeps the clip's loop
    }

    [Fact]
    public void LegacyInlineStateStillPlaysEndToEnd()
    {
        // A tree authored in the pre-split format (SheetPath on the state)
        // loads through a synthesized implicit animation and plays unchanged.
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), $"animtree-runtime-{Guid.NewGuid():N}"),
            CurrentProjectName = "Demo",
            PlayState = true,
        };
        Directory.CreateDirectory(context.AnimTreesPath);
        File.WriteAllText(AnimTree.ResolvePath("combat", context)!,
            "Version: 1\n" +
            "Name: Legacy\n" +
            "EntryStateId: idle\n" +
            "States:\n" +
            "- Id: idle\n" +
            "  DisplayName: IDLE\n" +
            "  SheetPath: player/idle\n" +
            "  Frames:\n" +
            "  - 0\n" +
            "  - 1\n" +
            "  Fps: 12\n" +
            "  Loop: true\n" +
            "  CellEvents: []\n" +
            "  X: 10\n" +
            "  Y: 20\n" +
            "  ExposeCellPorts: false\n" +
            "- Id: attack\n" +
            "  DisplayName: ATTACK\n" +
            "  SheetPath: player/attack\n" +
            "  Frames:\n" +
            "  - 2\n" +
            "  - 3\n" +
            "  Fps: 24\n" +
            "  Loop: false\n" +
            "  CellEvents: []\n" +
            "  X: 300\n" +
            "  Y: 20\n" +
            "  ExposeCellPorts: false\n" +
            "Transitions:\n" +
            "- FromStateId: idle\n" +
            "  ToStateId: attack\n" +
            "  Trigger: Attack\n" +
            "  ExitTimeFraction: 0\n" +
            "  Priority: 0\n");

        var (scene, animation, component) = Rig(context);

        component.Play();
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("idle", component.CurrentStateId);
        Assert.Equal("player/idle", animation.SpriteSheetPath);
        Assert.Equal(new[] { 0, 1 }, animation.Frames);
        Assert.Equal(12f, animation.Fps);

        component.SetTrigger("Attack");
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("attack", component.CurrentStateId);
        Assert.Equal("player/attack", animation.SpriteSheetPath);
        Assert.Equal(new[] { 2, 3 }, animation.Frames);
        Assert.Equal(24f, animation.Fps);
        Assert.False(animation.Loop);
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
        State(tree, "idle", "player/idle", new[] { 0, 1 }, fps: 10f, loop: false);
        State(tree, "done", "player/done", new[] { 0 }, fps: 10f, loop: true);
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
        State(tree, "idle", "player/idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: true);
        State(tree, "done", "player/done", new[] { 0 }, fps: 10f, loop: true);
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

    // --- drive from StateComponent -------------------------------------------

    [Fact]
    public void StateEntryMergesNamesAndWritesBackIntoStateComponent()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, animation, tree) = Rig(context);
        var state = tree.gameObject!.GetComponent<StateComponent>()!;
        state.AddState("Handmade"); // hand-authored extras survive the merge

        tree.Play();
        scene.Update(0.016f, playModeActive: true);

        // Track initialization merged the tree's state names (DisplayName when
        // authored, else Id) into the StateComponent without replacing the
        // hand-added one, and the entered idle state was written back.
        Assert.Contains("IDLE", state.States);
        Assert.Contains("ATTACK", state.States);
        Assert.Contains("Handmade", state.States);
        Assert.Equal("IDLE", state.CurrentState);

        // The attack transition's write-back follows the tree.
        tree.SetTrigger("Attack");
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal("attack", tree.CurrentStateId);
        Assert.Equal("player/attack", animation.SpriteSheetPath);
        Assert.Equal("ATTACK", state.CurrentState);
    }

    [Fact]
    public void StateComponentChangeJumpsTheTree()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, animation, tree) = Rig(context);
        var state = tree.gameObject!.GetComponent<StateComponent>()!;

        tree.Play();
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal("idle", tree.CurrentStateId);

        // External state change: the tree jumps to the matching state as if
        // that transition had fired, and the write-back no-ops (already current).
        state.SetState("ATTACK");
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal("attack", tree.CurrentStateId);
        Assert.Equal("player/attack", animation.SpriteSheetPath);
        Assert.Equal(new[] { 2, 3 }, animation.Frames);
        Assert.Equal("ATTACK", state.CurrentState);
    }

    [Fact]
    public void StateComponentChangeOverridesPendingExitTime()
    {
        var treeDef = new AnimTree { Name = "Override", EntryStateId = "idle" };
        State(treeDef, "idle", "player/idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: true);
        State(treeDef, "done", "player/done", new[] { 0 }, fps: 10f, loop: true);
        State(treeDef, "attack", "player/attack", new[] { 2, 3 }, fps: 24f, loop: false);
        treeDef.Transitions.Add(Transition("idle", "done", exitTime: 0.5f));

        var context = ProjectWithTree("combat", treeDef);
        var (scene, _, tree) = Rig(context);
        var state = tree.gameObject!.GetComponent<StateComponent>()!;

        tree.Play();
        scene.Update(0.1f, playModeActive: true); // 1 of 4 frames: exit time pending
        Assert.Equal("idle", tree.CurrentStateId);

        state.SetState("ATTACK");
        scene.Update(0.1f, playModeActive: true);

        Assert.Equal("attack", tree.CurrentStateId);
        Assert.Equal("ATTACK", state.CurrentState);
    }

    [Fact]
    public void DriveFromStateOffKeepsTheOldBehavior()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, _, tree) = Rig(context);
        tree.DriveFromState = false;
        var state = tree.gameObject!.GetComponent<StateComponent>()!;
        state.AddState("ATTACK");

        tree.Play();
        scene.Update(0.016f, playModeActive: true);

        // No merge, no write-back: the tree plays exactly as before.
        Assert.Equal("idle", tree.CurrentStateId);
        Assert.Null(state.CurrentState);
        Assert.DoesNotContain("IDLE", state.States);

        // External state changes are ignored too.
        state.SetState("ATTACK");
        scene.Update(0.016f, playModeActive: true);

        Assert.Equal("idle", tree.CurrentStateId);
    }

    [Fact]
    public void ParameterlessSetStateFiresDefaultStateAndEmptyDefaultNoOps()
    {
        var context = ProjectWithTree("combat", IdleAttackTree());
        var (scene, _, tree) = Rig(context);
        var state = tree.gameObject!.GetComponent<StateComponent>()!;

        tree.Play();
        scene.Update(0.016f, playModeActive: true); // merge registered the tree names
        Assert.Equal(string.Empty, state.DefaultState);
        Assert.Equal("IDLE", state.CurrentState); // entry write-back

        state.SetState(); // empty default: no-op, no event
        Assert.Equal("IDLE", state.CurrentState);

        var setEvent = new GameEvent { TargetGameObject = tree.gameObject, TargetComponentTypeName = "StateComponent", MethodName = "SetState" };
        setEvent.Invoke();
        Assert.Equal("IDLE", state.CurrentState);

        state.DefaultState = "ATTACK";
        setEvent.Invoke();
        Assert.Equal("ATTACK", state.CurrentState);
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
