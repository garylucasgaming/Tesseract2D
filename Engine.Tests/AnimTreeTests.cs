using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

public class AnimTreeTests
{
    private static AnimTreeState State(string id, string sheetPath) => new()
    {
        Id = id,
        DisplayName = id.ToUpperInvariant(),
        SheetPath = sheetPath,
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

        var idle = State("idle", "player/idle");
        idle.Frames.AddRange(new[] { 0, 1, 2 });
        idle.Loop = true;
        idle.CellEvents.Add(new AnimTreeCellEvent
        {
            CellIndex = 2,
            TargetGameObjectId = Guid.Empty,
            TargetComponentTypeName = "ParticleEmitter",
            MethodName = "Burst",
        });
        tree.States.Add(idle);

        var attack = State("attack", "player/attack");
        attack.Fps = 24f;
        attack.Speed = 1.5f;
        attack.ExposeCellPorts = true;
        attack.CellEvents.Add(new AnimTreeCellEvent
        {
            CellIndex = 4,
            TargetGameObjectId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            TargetComponentTypeName = "Hitbox",
            MethodName = "Enable",
        });
        tree.States.Add(attack);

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
            Assert.Equal(2, loaded.States.Count);

            var loadedIdle = loaded.FindState("idle")!;
            Assert.Equal(3, loadedIdle.Frames.Count);
            Assert.Equal(new[] { 0, 1, 2 }, loadedIdle.Frames);
            Assert.True(loadedIdle.Loop);
            Assert.Null(loadedIdle.Fps);
            Assert.False(loadedIdle.ExposeCellPorts);
            var idleEvent = loadedIdle.CellEvents.Single();
            Assert.Equal(2, idleEvent.CellIndex);
            Assert.Equal(Guid.Empty, idleEvent.TargetGameObjectId);
            Assert.Equal("ParticleEmitter", idleEvent.TargetComponentTypeName);
            Assert.Equal("Burst", idleEvent.MethodName);

            var loadedAttack = loaded.FindState("attack")!;
            Assert.Equal(24f, loadedAttack.Fps);
            Assert.Equal(1.5f, loadedAttack.Speed);
            Assert.Null(loadedAttack.Loop);
            Assert.True(loadedAttack.ExposeCellPorts);
            Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), loadedAttack.CellEvents.Single().TargetGameObjectId);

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
        tree.States.Add(State("idle", "player/idle"));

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
        tree.States.Add(State("idle", "sheet"));

        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "idle", ToStateId = "b", Priority = 1 });
        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "idle", ToStateId = "a", Priority = 5 });
        tree.Transitions.Add(new AnimTreeTransition { FromStateId = "other", ToStateId = "idle", Priority = 9 });

        var ordered = tree.TransitionsFrom("idle");
        Assert.Equal(2, ordered.Count);
        Assert.Equal("a", ordered[0].ToStateId);
        Assert.Equal("b", ordered[1].ToStateId);
    }
}
