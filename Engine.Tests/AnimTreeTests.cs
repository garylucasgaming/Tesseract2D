using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

public class AnimTreeTests
{
    private static AnimTreeAnimation Animation(string id, string sheetPath) => new()
    {
        Id = id,
        SheetPath = sheetPath,
        X = -240f,
        Y = 20f,
    };

    private static AnimTreeState State(string id, string animationId) => new()
    {
        Id = id,
        DisplayName = id.ToUpperInvariant(),
        AnimationId = animationId,
        X = 10f,
        Y = 20f,
    };

    // --- serialization ------------------------------------------------------

    [Fact]
    public void SerializerRoundTripsTree()
    {
        var tree = new AnimTree
        {
            Name = "RoundTrip",
            EntryStateId = "idle",
        };

        var idleClip = Animation("anim-idle", "player/idle");
        idleClip.Frames.AddRange(new[] { 0, 1, 2 });
        idleClip.Loop = true;
        idleClip.CellEvents.Add(new AnimTreeCellEvent
        {
            CellIndex = 2,
            TargetGameObjectId = Guid.Empty,
            TargetComponentTypeName = "ParticleEmitter",
            MethodName = "Burst",
        });
        tree.Animations.Add(idleClip);
        tree.States.Add(State("idle", "anim-idle"));

        var attackClip = Animation("anim-attack", "player/attack");
        attackClip.ExposeCellPorts = true;
        attackClip.CellEvents.Add(new AnimTreeCellEvent
        {
            CellIndex = 4,
            TargetGameObjectId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            TargetComponentTypeName = "Hitbox",
            MethodName = "Enable",
        });
        tree.Animations.Add(attackClip);
        var attackState = State("attack", "anim-attack");
        attackState.Fps = 24f; // per-state overrides stay on the state
        attackState.Speed = 1.5f;
        tree.States.Add(attackState);

        var transition = new AnimTreeTransition
        {
            FromStateId = "idle",
            ToStateId = "attack",
            Trigger = "Attack",
            ExitTimeFraction = 0.75f,
            Priority = 3,
        };
        transition.Conditions.Add(new AnimTreeCondition
        {
            ComponentType = "HealthComponent",
            PropertyName = "Health",
            Operator = ">",
            Value = "0",
        });
        tree.Transitions.Add(transition);

        var path = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            AnimTreeSerializer.Save(tree, path);
            var loaded = AnimTreeSerializer.Load(path);

            Assert.Equal("RoundTrip", loaded.Name);
            Assert.Equal("idle", loaded.EntryStateId);
            Assert.Equal(2, loaded.Animations.Count);
            Assert.Equal(2, loaded.States.Count);

            var loadedIdleClip = loaded.FindAnimation("anim-idle")!;
            Assert.Equal("player/idle", loadedIdleClip.SheetPath);
            Assert.Equal(new[] { 0, 1, 2 }, loadedIdleClip.Frames);
            Assert.True(loadedIdleClip.Loop);
            Assert.Null(loadedIdleClip.Fps);
            Assert.False(loadedIdleClip.ExposeCellPorts);
            var idleEvent = loadedIdleClip.CellEvents.Single();
            Assert.Equal(2, idleEvent.CellIndex);
            Assert.Equal(Guid.Empty, idleEvent.TargetGameObjectId);
            Assert.Equal("ParticleEmitter", idleEvent.TargetComponentTypeName);
            Assert.Equal("Burst", idleEvent.MethodName);

            var loadedAttackClip = loaded.FindAnimation("anim-attack")!;
            Assert.True(loadedAttackClip.ExposeCellPorts);
            Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), loadedAttackClip.CellEvents.Single().TargetGameObjectId);

            var loadedIdle = loaded.FindState("idle")!;
            Assert.Equal("anim-idle", loadedIdle.AnimationId);
            Assert.Same(loadedIdleClip, loaded.ResolveStateAnimation(loadedIdle));

            var loadedAttack = loaded.FindState("attack")!;
            Assert.Equal("anim-attack", loadedAttack.AnimationId);
            Assert.Equal(24f, loadedAttack.Fps);
            Assert.Equal(1.5f, loadedAttack.Speed);
            Assert.Null(loadedAttack.Loop);

            var loadedTransition = loaded.Transitions.Single();
            Assert.Equal("idle", loadedTransition.FromStateId);
            Assert.Equal("attack", loadedTransition.ToStateId);
            Assert.Equal("Attack", loadedTransition.Trigger);
            Assert.Equal(0.75f, loadedTransition.ExitTimeFraction);
            Assert.Equal(3, loadedTransition.Priority);
            var condition = loadedTransition.Conditions.Single();
            Assert.Equal("HealthComponent", condition.ComponentType);
            Assert.Equal("Health", condition.PropertyName);
            Assert.Equal(">", condition.Operator);
            Assert.Equal("0", condition.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRoundTripIsStable()
    {
        // Save → load → save must not drift: the hybrid loader synthesizes
        // implicit animations only for states with an inline payload, and the
        // new shape never writes one, so a second save is byte-identical.
        var tree = new AnimTree { Name = "Stable", EntryStateId = "idle" };
        var clip = Animation("anim-idle", "player/idle");
        tree.Animations.Add(clip);
        tree.States.Add(State("idle", "anim-idle"));

        var firstPath = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        var secondPath = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            AnimTreeSerializer.Save(tree, firstPath);
            var loaded = AnimTreeSerializer.Load(firstPath);
            AnimTreeSerializer.Save(loaded, secondPath);

            Assert.Equal(File.ReadAllText(firstPath), File.ReadAllText(secondPath));
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    [Fact]
    public void LegacyInlineTreeLoadsUnchangedThroughImplicitAnimations()
    {
        // Trees authored before animations were separate nodes carry the clip
        // payload on the state; the loader synthesizes one implicit animation
        // per such state with a stable derived id so the runtime model is
        // uniform.
        var path = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            File.WriteAllText(path,
                "Version: 1\n" +
                "Name: Legacy\n" +
                "EntryStateId: idle\n" +
                "States:\n" +
                "- Id: idle\n" +
                "  DisplayName: Idle\n" +
                "  SheetPath: player/idle\n" +
                "  Frames:\n" +
                "  - 0\n" +
                "  - 1\n" +
                "  Fps: 12\n" +
                "  Loop: true\n" +
                "  CellEvents: []\n" +
                "  X: 10\n" +
                "  Y: 20\n" +
                "  ExposeCellPorts: true\n" +
                "- Id: empty\n" +
                "  DisplayName: ''\n" +
                "  SheetPath: ''\n" +
                "  Frames: []\n" +
                "  CellEvents: []\n" +
                "  X: 300\n" +
                "  Y: 40\n" +
                "  ExposeCellPorts: false\n" +
                "Transitions: []\n");
            var loaded = AnimTreeSerializer.Load(path);

            Assert.Equal("Legacy", loaded.Name);
            Assert.Single(loaded.Animations);
            var implicitClip = loaded.FindAnimation("anim-idle")!;
            Assert.Equal("player/idle", implicitClip.SheetPath);
            Assert.Equal(new[] { 0, 1 }, implicitClip.Frames);
            Assert.True(implicitClip.ExposeCellPorts);
            Assert.Null(implicitClip.Fps); // overrides stay on the state
            Assert.Null(implicitClip.Loop);

            var idle = loaded.FindState("idle")!;
            Assert.Equal("anim-idle", idle.AnimationId);
            Assert.Equal(12f, idle.Fps);
            Assert.True(idle.Loop);
            Assert.Same(implicitClip, loaded.ResolveStateAnimation(idle));

            // A legacy state with no inline payload stays unbound — the tool
            // surfaces that as its missing-binding warning.
            var unbound = loaded.FindState("empty")!;
            Assert.Equal(string.Empty, unbound.AnimationId);
            Assert.Null(loaded.ResolveStateAnimation(unbound));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LegacyTreeMigratesToNewShapeAfterASave()
    {
        var path = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        var migratedPath = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            File.WriteAllText(path,
                "Version: 1\n" +
                "Name: Legacy\n" +
                "EntryStateId: idle\n" +
                "States:\n" +
                "- Id: idle\n" +
                "  DisplayName: Idle\n" +
                "  SheetPath: player/idle\n" +
                "  Frames: []\n" +
                "  CellEvents: []\n" +
                "  X: 10\n" +
                "  Y: 20\n" +
                "  ExposeCellPorts: false\n" +
                "Transitions: []\n");

            var loaded = AnimTreeSerializer.Load(path);
            AnimTreeSerializer.Save(loaded, migratedPath);
            var roundTripped = AnimTreeSerializer.Load(migratedPath);

            // The new shape: the clip lives in the Animations list and the
            // state carries only its binding.
            Assert.Single(roundTripped.Animations);
            Assert.Equal("player/idle", roundTripped.FindAnimation("anim-idle")!.SheetPath);
            Assert.Equal("anim-idle", roundTripped.FindState("idle")!.AnimationId);
            Assert.Null(roundTripped.FindState("idle")!.Fps);
            Assert.Equal(10f, roundTripped.FindState("idle")!.X);

            // ... and the migrated file is the new shape (states carry no
            // inline payload), stable across further round trips.
            var text = File.ReadAllText(migratedPath);
            Assert.Contains("Animations:", text, StringComparison.Ordinal);
            Assert.Contains("AnimationId: anim-idle", text, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
            File.Delete(migratedPath);
        }
    }

    [Fact]
    public void SerializerRejectsUnknownVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            File.WriteAllText(path, "Version: 999\nName: future\n");
            Assert.Throws<SerializationVersionException>(() => AnimTreeSerializer.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRoundTripsAnyStatePosition()
    {
        var tree = new AnimTree
        {
            Name = "AnyState",
            EntryStateId = "idle",
            AnyStateX = -140.5f,
            AnyStateY = 88f,
        };
        tree.Animations.Add(Animation("anim-idle", "player/idle"));
        tree.States.Add(State("idle", "anim-idle"));

        var path = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            AnimTreeSerializer.Save(tree, path);
            var loaded = AnimTreeSerializer.Load(path);

            Assert.Equal(-140.5f, loaded.AnyStateX);
            Assert.Equal(88f, loaded.AnyStateY);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerLoadsLegacyTreesWithoutAnyStatePosition()
    {
        // Trees authored before the Any State node existed carry no position
        // fields; they must load unchanged with the null editor fallback.
        var path = Path.Combine(Path.GetTempPath(), $"animtree-test-{Guid.NewGuid():N}.animtree");
        try
        {
            File.WriteAllText(path,
                "Version: 1\n" +
                "Name: Legacy\n" +
                "EntryStateId: idle\n" +
                "States:\n" +
                "- Id: idle\n" +
                "  DisplayName: Idle\n" +
                "  SheetPath: player/idle\n" +
                "  Frames: []\n" +
                "  CellEvents: []\n" +
                "  X: 10\n" +
                "  Y: 20\n" +
                "  ExposeCellPorts: false\n" +
                "Transitions: []\n");
            var loaded = AnimTreeSerializer.Load(path);

            Assert.Equal("Legacy", loaded.Name);
            Assert.Null(loaded.AnyStateX);
            Assert.Null(loaded.AnyStateY);
            Assert.Equal(10f, loaded.FindState("idle")!.X);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // --- asset-key resolution ----------------------------------------------

    [Fact]
    public void ResolvePathPutsTreesUnderTheAnimTreesFolder()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), $"animtree-proj-{Guid.NewGuid():N}"),
            CurrentProjectName = "Demo",
        };

        var path = AnimTree.ResolvePath("player/combat", context);
        Assert.NotNull(path);
        Assert.StartsWith(Path.Combine(context.AnimTreesPath), path, StringComparison.Ordinal);
        Assert.EndsWith("combat.animtree", path, StringComparison.Ordinal);

        // A key that already carries the extension is not doubled.
        var explicitPath = AnimTree.ResolvePath("combat.animtree", context);
        Assert.Equal(AnimTree.ResolvePath("combat", context), explicitPath);

        Assert.Null(AnimTree.ResolvePath("", context));
        Assert.Null(AnimTree.ResolvePath("combat", new EngineContext()));
    }

    [Fact]
    public void TryLoadWarnsAndReturnsNullForMissingTrees()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = Path.Combine(Path.GetTempPath(), $"animtree-proj-{Guid.NewGuid():N}"),
            CurrentProjectName = "Demo",
        };

        Assert.Null(AnimTree.TryLoad("does-not-exist", context));
    }

    [Fact]
    public void TryLoadLoadsTreesThroughTheAssetKey()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"animtree-proj-{Guid.NewGuid():N}");
        var context = new EngineContext
        {
            CurrentProjectRoot = rootPath,
            CurrentProjectName = "Demo",
        };

        var tree = new AnimTree { Name = "ByKey", EntryStateId = "idle" };
        tree.Animations.Add(Animation("anim-idle", "player/idle"));
        tree.States.Add(State("idle", "anim-idle"));

        AnimTreeSerializer.Save(tree, AnimTree.ResolvePath("combat", context)!);
        var loaded = AnimTree.TryLoad("combat", context);

        Assert.NotNull(loaded);
        Assert.Equal("ByKey", loaded!.Name);
        Assert.Equal("idle", loaded.EntryStateId);
    }

    // --- state machine helpers ----------------------------------------------

    [Fact]
    public void TransitionsFromSortsByDescendingPriority()
    {
        var tree = new AnimTree { Name = "ordered", EntryStateId = "idle" };
        tree.Animations.Add(Animation("anim-idle", "sheet"));
        tree.States.Add(State("idle", "anim-idle"));

        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "idle", ToStateId = "b", Priority = 1 });
        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "idle", ToStateId = "a", Priority = 5 });
        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "other", ToStateId = "idle", Priority = 9 });

        var ordered = tree.TransitionsFrom("idle");
        Assert.Equal(2, ordered.Count);
        Assert.Equal("a", ordered[0].ToStateId);
        Assert.Equal("b", ordered[1].ToStateId);
    }

    // --- bindings -------------------------------------------------------------

    [Fact]
    public void ResolveStateAnimationIgnoresCaseAndMissingBindings()
    {
        var tree = new AnimTree { Name = "Bindings", EntryStateId = "idle" };
        tree.Animations.Add(Animation("anim-idle", "player/idle"));
        var bound = State("idle", "ANIM-IDLE"); // id lookup is case-insensitive, like FindState
        var unbound = State("blank", string.Empty);
        var dangling = State("dangling", "anim-nope");
        tree.States.Add(bound);
        tree.States.Add(unbound);
        tree.States.Add(dangling);

        Assert.Same(tree.Animations[0], tree.ResolveStateAnimation(bound));
        Assert.Null(tree.ResolveStateAnimation(unbound));
        Assert.Null(tree.ResolveStateAnimation(dangling));
    }
}
