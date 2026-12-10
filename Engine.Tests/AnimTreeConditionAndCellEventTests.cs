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
/// Slice D + E runtime tests: component-data conditions through cached
/// reflection getters and operators, timer transitions, priority selection
/// with conditions, and per-cell GameEvents fired exactly once per crossing
/// (including loop wrap-around) with own-entity / by-Guid targets.
/// </summary>
public class AnimTreeConditionAndCellEventTests
{
    /// <summary>Fake gameplay component the conditions poll; methods double as cell-event targets.</summary>
    public class ProbeComponent : GameComponent
    {
        public bool IsGrounded { get; set; }

        public float Health { get; set; } = 100f;

        public int TickCount { get; private set; }

        public int SwingCount { get; private set; }

        public void OnTick() => TickCount++;

        public void OnSwing() => SwingCount++;
    }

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
        AnimTree tree,
        string id,
        int[]? frames = null,
        float? fps = null,
        bool? loop = null,
        AnimTreeCellEvent[]? cellEvents = null)
    {
        // Cell events live on the animation clip now: they fire in whichever
        // state is playing that clip.
        var animation = new AnimTreeAnimation
        {
            Id = $"anim-{id}",
            SheetPath = "player/idle",
        };
        if (frames is not null)
            animation.Frames.AddRange(frames);
        if (cellEvents is not null)
        {
            foreach (var cellEvent in cellEvents)
                animation.CellEvents.Add(cellEvent);
        }

        tree.Animations.Add(animation);
        var state = new AnimTreeState
        {
            Id = id,
            DisplayName = id.ToUpperInvariant(),
            AnimationId = animation.Id,
            Fps = fps,
            Loop = loop,
        };
        tree.States.Add(state);
        return state;
    }

    private static AnimTreeCondition Condition(string componentType, string propertyName, string op, string value) => new()
    {
        ComponentType = componentType,
        PropertyName = propertyName,
        Operator = op,
        Value = value,
    };

    private static (GameScene Scene, AnimationComponent Animation, AnimTreeComponent Tree, ProbeComponent Probe) Rig(EngineContext context)
    {
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        entity.AddComponent<SpriteComponent>();
        var animation = entity.AddComponent<AnimationComponent>();
        animation.SpriteSheetPath = "authored/look";
        var probe = entity.AddComponent<ProbeComponent>();
        var tree = entity.AddComponent<AnimTreeComponent>();
        tree.AnimTreePath = "combat";

        scene.Systems.animationSystem.SheetResolver = _ => Sheet();
        scene.Systems.animTreeSystem.SheetResolver = _ => Sheet();
        return (scene, animation, tree, probe);
    }

    /// <summary>Saves a tree under a scratch project root and returns its context.</summary>
    private static EngineContext ProjectWithTree(string key, AnimTree tree)
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), $"animtree-de-{Guid.NewGuid():N}"),
            CurrentProjectName = "Demo",
            PlayState = true,
        };
        Directory.CreateDirectory(context.AnimTreesPath);
        AnimTreeSerializer.Save(tree, AnimTree.ResolvePath(key, context)!);
        return context;
    }

    // --- Slice D: cached-reflection getters + operators ----------------------

    [Fact]
    public void GettersAreCachedPerComponentTypeAndProperty()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        var probe = entity.AddComponent<ProbeComponent>();

        AnimTreeConditionEvaluator.ClearGetterCache();
        try
        {
            var condition = Condition("ProbeComponent", "IsGrounded", "IsTrue", "");
            Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, condition));
            Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, condition)); // same getter reused
            Assert.Equal(1, AnimTreeConditionEvaluator.CachedGetterCount);

            probe.IsGrounded = true;
            Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, condition)); // live value, still cached
            Assert.Equal(1, AnimTreeConditionEvaluator.CachedGetterCount);
        }
        finally
        {
            AnimTreeConditionEvaluator.ClearGetterCache();
        }
    }

    [Fact]
    public void OperatorEvaluationCoversNumbersBoolsStringsAndEnums()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        var probe = entity.AddComponent<ProbeComponent>();
        probe.IsGrounded = true;
        probe.Health = 25f;

        // == / != on numbers (with int/float coercion)
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "==", "25")));
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "==", "25.0")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "==", "26")));
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "!=", "26")));

        // == / != on bools
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "==", "true")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "==", "false")));
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "!=", "false")));

        // > / < with both sides coerced to numbers
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", ">", "0")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", ">", "50")));
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "<", "50")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "<", "0")));

        // IsTrue / IsFalse
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "IsTrue", "")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "IsFalse", "")));
        probe.IsGrounded = false;
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "IsFalse", "")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", "IsTrue", "")));

        // bools order as 1/0 for the > operator
        probe.IsGrounded = true;
        Assert.True(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "IsGrounded", ">", "0")));
    }

    [Fact]
    public void UnknownOperatorMissingComponentOrPropertyEvaluateFalse()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        entity.AddComponent<ProbeComponent>();

        // Unknown operator / garbage value: never satisfied, never throws.
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", "=>", "0")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "Health", ">", "not-a-number")));

        // Missing property on a present component.
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "DoesNotExist", "==", "0")));
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("ProbeComponent", "DoesNotExist", "IsTrue", "")));

        // Present component type, absent from this entity.
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("AnimationComponent", "Fps", ">", "0")));

        // Component type that resolves to nothing anywhere.
        Assert.False(AnimTreeConditionEvaluator.IsSatisfied(entity, Condition("NoSuchComponent", "X", "IsTrue", "")));

        // Empty entity: nothing can hold.
        Assert.False(AnimTreeConditionEvaluator.AreSatisfied(null, new[] { Condition("ProbeComponent", "Health", ">", "0") }));
    }

    // --- Slice D: component-data-driven transitions --------------------------

    [Fact]
    public void ComponentDataConditionDrivesIdleToLand()
    {
        var tree = new AnimTree { Name = "Landing", EntryStateId = "idle" };
        State(tree, "idle", new[] { 0, 1 }, fps: 10f, loop: true);
        State(tree, "land", new[] { 2, 3 }, fps: 10f, loop: true);
        var transition = new AnimTreeTransition { FromStateId = "idle", ToStateId = "land", ExitTimeFraction = 0f };
        transition.Conditions.Add(Condition("ProbeComponent", "IsGrounded", "IsTrue", ""));
        tree.Transitions.Add(transition);

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component, probe) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("idle", component.CurrentStateId); // grounded == false

        probe.IsGrounded = true; // component data flips mid-test
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("land", component.CurrentStateId);
    }

    [Fact]
    public void HighestPrioritySatisfiedTransitionWins()
    {
        var tree = new AnimTree { Name = "Priority", EntryStateId = "idle" };
        State(tree, "idle", new[] { 0, 1 }, fps: 10f, loop: true);
        State(tree, "high", new[] { 2, 3 }, fps: 10f, loop: true);
        State(tree, "low", new[] { 0 }, fps: 10f, loop: true);

        var gated = new AnimTreeTransition { FromStateId = "idle", ToStateId = "high", Priority = 10, ExitTimeFraction = 0f };
        gated.Conditions.Add(Condition("ProbeComponent", "IsGrounded", "IsTrue", ""));
        tree.Transitions.Add(gated);
        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "idle", ToStateId = "low", Priority = 0, ExitTimeFraction = 0f });

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component, probe) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("low", component.CurrentStateId); // priority 10 unsatisfied, priority 0 wins

        probe.IsGrounded = true;
        component.Play(); // restart from entry
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal("high", component.CurrentStateId); // now the higher priority satisfies
    }

    // --- Slice D: timer transitions ------------------------------------------

    [Fact]
    public void TimerTransitionFiresAfterTheAuthoredDuration()
    {
        var tree = new AnimTree { Name = "Timed", EntryStateId = "idle" };
        State(tree, "idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: true);
        State(tree, "done", new[] { 0 }, fps: 10f, loop: true);
        tree.Transitions.Add(new AnimTreeTransition
        {
            FromStateId = "idle",
            ToStateId = "done",
            ExitTimeFraction = 1f, // would not have fired yet at 2/4 frames
            TimerSeconds = 0.15f,
        });

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component, _) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true); // 0.1s in state, exit time not reached
        Assert.Equal("idle", component.CurrentStateId);

        scene.Update(0.1f, playModeActive: true); // 0.2s in state >= timer
        Assert.Equal("done", component.CurrentStateId);
    }

    // --- Slice D: any-state edges --------------------------------------------

    [Fact]
    public void AnyStateTransitionLeavesWhateverStateIsCurrent()
    {
        var tree = new AnimTree { Name = "AnyState", EntryStateId = "idle" };
        State(tree, "idle", new[] { 0, 1 }, fps: 10f, loop: true);
        State(tree, "attack", new[] { 2, 3 }, fps: 10f, loop: true);
        State(tree, "hurt", new[] { 0 }, fps: 10f, loop: true);
        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "idle", ToStateId = "attack", Trigger = "Attack", ExitTimeFraction = 0f });

        // Any-state edge on a timer: fires from whichever state is active.
        tree.Transitions.Add(new AnimTreeTransition
        {
            FromStateId = string.Empty,
            ToStateId = "hurt",
            TimerSeconds = 0.25f,
        });

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component, _) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true); // enters idle (0.1s in state)
        component.SetTrigger("Attack");
        scene.Update(0.1f, playModeActive: true); // -> attack (timer restarts on entry)
        Assert.Equal("attack", component.CurrentStateId);

        scene.Update(0.1f, playModeActive: true); // 0.1s in attack: timer not reached
        Assert.Equal("attack", component.CurrentStateId);

        scene.Update(0.1f, playModeActive: true); // 0.2s in attack: still short of 0.25s
        Assert.Equal("attack", component.CurrentStateId);

        scene.Update(0.1f, playModeActive: true); // 0.3s in attack: any-state timer fires
        Assert.Equal("hurt", component.CurrentStateId);
    }

    // --- Slice E: per-cell events --------------------------------------------

    [Fact]
    public void CellEventsFireExactlyOncePerCrossingAndWrapAround()
    {
        var tree = new AnimTree { Name = "Cells", EntryStateId = "idle" };
        State(tree, "idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: true, cellEvents: new[]
        {
            new AnimTreeCellEvent { CellIndex = 1, TargetGameObjectId = Guid.Empty, TargetComponentTypeName = "ProbeComponent", MethodName = "OnTick" },
            new AnimTreeCellEvent { CellIndex = 3, TargetGameObjectId = Guid.Empty, TargetComponentTypeName = "ProbeComponent", MethodName = "OnSwing" },
        });

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component, probe) = Rig(context);

        component.Play();
        for (var tick = 0; tick < 8; tick++)
            scene.Update(0.1f, playModeActive: true); // one frame per tick

        // Crossings: cells 1,2,3,0,1,2,3,0 — cell 1 twice, cell 3 twice.
        Assert.Equal(2, probe.TickCount);
        Assert.Equal(2, probe.SwingCount);
    }

    [Fact]
    public void CellEventsDoNotRefireWhileDwellingOnACell()
    {
        var tree = new AnimTree { Name = "Cells", EntryStateId = "idle" };
        // Non-looping: AnimationSystem parks on the last frame, so the tree
        // dwells there — the cleanest dwell scenario.
        State(tree, "idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: false, cellEvents: new[]
        {
            new AnimTreeCellEvent { CellIndex = 1, TargetGameObjectId = Guid.Empty, TargetComponentTypeName = "ProbeComponent", MethodName = "OnTick" },
        });

        var context = ProjectWithTree("combat", tree);
        var (scene, _, component, probe) = Rig(context);

        component.Play();
        scene.Update(0.1f, playModeActive: true); // entry tick: still on cell 0
        Assert.Equal(0, probe.TickCount);

        scene.Update(0.1f, playModeActive: true); // crossing to cell 1
        Assert.Equal(1, probe.TickCount);

        // Cells 2 and 3 carry no events, and the animation then parks on the
        // last frame: dwelling never re-fires the cell-1 event.
        for (var tick = 0; tick < 6; tick++)
            scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, probe.TickCount);
    }

    [Fact]
    public void CellEventTargetsResolveThroughTheSceneLikeTimelineSystem()
    {
        // Entities are spawned before the tree is saved so the authored
        // by-Guid target can be written into the .animtree file.
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), $"animtree-de-{Guid.NewGuid():N}"),
            CurrentProjectName = "Demo",
            PlayState = true,
        };
        Directory.CreateDirectory(context.AnimTreesPath);

        var scene = new GameScene(context);
        var own = scene.Spawn("Hero");
        own.AddComponent<SpriteComponent>();
        var animation = own.AddComponent<AnimationComponent>();
        animation.SpriteSheetPath = "authored/look";
        // Match the state's fps so the authored playback's leftover accumulator
        // cannot double-step on the tick after entry.
        animation.Fps = 10f;
        var ownProbe = own.AddComponent<ProbeComponent>();
        var component = own.AddComponent<AnimTreeComponent>();
        component.AnimTreePath = "combat";
        var other = scene.Spawn("Target");
        var otherProbe = other.AddComponent<ProbeComponent>();

        scene.Systems.animationSystem.SheetResolver = _ => Sheet();
        scene.Systems.animTreeSystem.SheetResolver = _ => Sheet();

        var tree = new AnimTree { Name = "Cells", EntryStateId = "idle" };
        // Cell 1 targets the tree's own entity (Guid.Empty); cell 2 targets the
        // other entity by Guid, like a timeline Event action would.
        State(tree, "idle", new[] { 0, 1, 2, 3 }, fps: 10f, loop: true, cellEvents: new[]
        {
            new AnimTreeCellEvent { CellIndex = 1, TargetGameObjectId = Guid.Empty, TargetComponentTypeName = "ProbeComponent", MethodName = "OnTick" },
            new AnimTreeCellEvent { CellIndex = 2, TargetGameObjectId = other.Id, TargetComponentTypeName = "ProbeComponent", MethodName = "OnSwing" },
        });
        AnimTreeSerializer.Save(tree, AnimTree.ResolvePath("combat", context)!);

        component.Play();
        scene.Update(0.1f, playModeActive: true); // entry

        scene.Update(0.1f, playModeActive: true); // crossing cell 1 -> own entity
        Assert.Equal(1, ownProbe.TickCount);
        Assert.Equal(0, otherProbe.SwingCount);

        scene.Update(0.1f, playModeActive: true); // crossing cell 2 -> entity by Guid
        Assert.Equal(1, otherProbe.SwingCount);
        Assert.Equal(1, ownProbe.TickCount);

        scene.Update(0.1f, playModeActive: true); // wrap: cell 3 then 0, no authored events
        scene.Update(0.1f, playModeActive: true);
        Assert.Equal(1, ownProbe.TickCount);
        Assert.Equal(1, otherProbe.SwingCount);
    }
}
