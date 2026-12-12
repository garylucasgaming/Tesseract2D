using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

/// <summary>
/// BF15: GameEvent triples must not outlive their target — component removal
/// sweeps triples invoking that component type, GameObject removal (including
/// the destroy cascade) sweeps every triple targeting the removed object, and
/// scene save never persists a destroyed target as a live GUID.
/// </summary>
public sealed class GameEventRemovalSweepTests
{
    // Probe components: the triple holder (carries a GameEvent) and the
    // invoked target shapes (different component types on the removed owner).
    private sealed class HolderComponent : GameComponent
    {
        public GameEvent OnActivate { get; set; } = new();
    }

    private sealed class ProbeComponentA : GameComponent
    {
        public void Ping() { }
    }

    private sealed class ProbeComponentB : GameComponent
    {
        public void Ping() { }
    }

    private static GameEvent Triple(GameObject target, string componentTypeName) => new()
    {
        TargetGameObject = target,
        TargetComponentTypeName = componentTypeName,
        MethodName = "Ping"
    };

    [Fact]
    public void RemovingComponentSweepsOnlyMatchingTriples()
    {
        var context = new EngineContext();
        var scene = new GameScene(context, session: new SessionGlobals(context, new NullInputSource()));

        var owner = new GameObject { Name = "Owner" };
        scene.AddGameObject(owner);
        owner.AddComponent<ProbeComponentA>();
        owner.AddComponent<ProbeComponentB>();

        var holderGo = new GameObject { Name = "Holder" };
        scene.AddGameObject(holderGo);
        var holderA = holderGo.AddComponent<HolderComponent>();
        holderA.OnActivate = Triple(owner, nameof(ProbeComponentA));

        var holderBGo = new GameObject { Name = "HolderB" };
        scene.AddGameObject(holderBGo);
        var holderB = holderBGo.AddComponent<HolderComponent>();
        holderB.OnActivate = Triple(owner, nameof(ProbeComponentB));

        // Removing component A sweeps only the triple invoking component A.
        owner.RemoveComponent<ProbeComponentA>();

        Assert.Null(holderA.OnActivate.TargetGameObject);
        Assert.Same(owner, holderB.OnActivate.TargetGameObject);
        Assert.Equal(nameof(ProbeComponentB), holderB.OnActivate.TargetComponentTypeName);

        // Removing component B sweeps the remaining triple.
        owner.RemoveComponent<ProbeComponentB>();
        Assert.Null(holderB.OnActivate.TargetGameObject);
    }

    [Fact]
    public void DestroyingGameObjectSweepsAllTriplesIncludingChildCascade()
    {
        var context = new EngineContext();
        var scene = new GameScene(context, session: new SessionGlobals(context, new NullInputSource()));

        var parent = new GameObject { Name = "Parent" };
        scene.AddGameObject(parent);
        var child = new GameObject { Name = "Child" };
        scene.AddGameObject(child);
        parent.AddChild(child);

        var holderGo = new GameObject { Name = "Holder" };
        scene.AddGameObject(holderGo);
        var holder = holderGo.AddComponent<HolderComponent>();
        holder.OnActivate = Triple(parent, nameof(ProbeComponentA));

        var holderBGo = new GameObject { Name = "HolderB" };
        scene.AddGameObject(holderBGo);
        var holderB = holderBGo.AddComponent<HolderComponent>();
        holderB.OnActivate = Triple(child, nameof(ProbeComponentB));

        // Destroying the parent must sweep triples targeting the parent and,
        // through the cascade, triples targeting the destroyed child too.
        parent.Destroy();

        Assert.Null(holder.OnActivate.TargetGameObject);
        Assert.Null(holderB.OnActivate.TargetGameObject);

        // The swept event is a safe no-op afterwards.
        holder.OnActivate.Invoke();
    }

    [Fact]
    public void ComponentRemovalSweepKeepsUnrelatedTriplesIntact()
    {
        var context = new EngineContext();
        var scene = new GameScene(context, session: new SessionGlobals(context, new NullInputSource()));

        var owner = new GameObject { Name = "Owner" };
        var other = new GameObject { Name = "Other" };
        scene.AddGameObject(owner);
        scene.AddGameObject(other);
        owner.AddComponent<ProbeComponentA>();
        other.AddComponent<ProbeComponentB>();

        var holderGo = new GameObject { Name = "Holder" };
        scene.AddGameObject(holderGo);
        var holder = holderGo.AddComponent<HolderComponent>();
        holder.OnActivate = Triple(other, nameof(ProbeComponentB));

        owner.RemoveComponent<ProbeComponentA>();

        // Triples targeting a different GameObject are untouched.
        Assert.Same(other, holder.OnActivate.TargetGameObject);
    }

    [Fact]
    public void SaveFiltersDestroyedTargetAsEmptyGuid()
    {
        var context = new EngineContext();
        var scene = new GameScene(context, session: new SessionGlobals(context, new NullInputSource()));

        var target = new GameObject { Name = "Target" };
        scene.AddGameObject(target);
        target.AddComponent<ProbeComponentA>();

        var holderGo = new GameObject { Name = "Holder" };
        scene.AddGameObject(holderGo);
        var holder = holderGo.AddComponent<HolderComponent>();
        holder.OnActivate = Triple(target, nameof(ProbeComponentA));

        var exported = ComponentSerializer.ExportComponent(holder);
        var eventDict = Assert.IsType<Dictionary<string, object>>(exported["OnActivate"]);
        Assert.Equal(target.Id.ToString(), eventDict["TargetGameObjectId"]);

        // Destroy the target through the bare registry path (what the editor's
        // scene-graph delete does): the save must not persist it as a live GUID.
        scene.Entities.RemoveEntity(target);
        // The sweep already nulled the target; export treats null like load.
        exported = ComponentSerializer.ExportComponent(holder);
        eventDict = Assert.IsType<Dictionary<string, object>>(exported["OnActivate"]);
        Assert.Equal(Guid.Empty.ToString(), eventDict["TargetGameObjectId"]);

        // Safety net: a destroyed-but-still-referenced target (no sweep ran)
        // must also export as Guid.Empty instead of a dangling live GUID.
        var stale = new GameObject { Name = "Stale" };
        stale._isDestroyed = true;
        holder.OnActivate.TargetGameObject = stale;
        exported = ComponentSerializer.ExportComponent(holder);
        eventDict = Assert.IsType<Dictionary<string, object>>(exported["OnActivate"]);
        Assert.Equal(Guid.Empty.ToString(), eventDict["TargetGameObjectId"]);
    }
}
