using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

/// <summary>
/// BF16/BF17/BF18: GameEvent dispatch resolves canonical full type names with
/// legacy short-name fallback, discovers public inherited methods like the
/// editor dropdown now does, and logs every swallowed dispatch failure with
/// full detail without breaking the update loop.
/// </summary>
public sealed class GameEventDispatchTests
{
    private abstract class MethodBaseComponent : GameComponent
    {
        public bool Pinged;
        public void Ping() => Pinged = true;
    }

    private sealed class InheritedMethodComponent : MethodBaseComponent
    {
    }

    private sealed class ThrowingComponent : GameComponent
    {
        public void Explode() => throw new InvalidOperationException("boom");
    }

    private static (GameScene Scene, GameObject Target) CreateSceneWithTarget(string targetName)
    {
        var context = new EngineContext();
        var scene = new GameScene(context, session: new SessionGlobals(context, new NullInputSource()));
        var target = new GameObject { Name = targetName };
        scene.AddGameObject(target);
        return (scene, target);
    }

    private sealed class LogCapture : IDisposable
    {
        public readonly List<LogEntry> Entries = new();

        public LogCapture()
        {
            Log.OnLogEntry += Capture;
        }

        private void Capture(LogEntry entry) => Entries.Add(entry);

        public void Dispose()
        {
            Log.OnLogEntry -= Capture;
        }
    }

    [Fact]
    public void InvokeBindsPublicInheritedMethod()
    {
        // BF17: the runtime has always searched inherited methods; the editor
        // dropdown was made a superset to match. Pin the runtime semantics.
        var (scene, target) = CreateSceneWithTarget("Target");
        var component = target.AddComponent<InheritedMethodComponent>();

        var gameEvent = new GameEvent
        {
            TargetGameObject = target,
            TargetComponentTypeName = typeof(InheritedMethodComponent).FullName!,
            MethodName = "Ping"
        };

        gameEvent.Invoke();

        Assert.True(component.Pinged);
    }

    [Fact]
    public void InvokeResolvesLegacyShortComponentName()
    {
        // BF16: scenes saved before canonical names landed store the short
        // component name; it must keep loading and dispatching.
        var (scene, target) = CreateSceneWithTarget("Target");
        var component = target.AddComponent<InheritedMethodComponent>();

        var gameEvent = new GameEvent
        {
            TargetGameObject = target,
            TargetComponentTypeName = nameof(InheritedMethodComponent),
            MethodName = "Ping"
        };

        gameEvent.Invoke();

        Assert.True(component.Pinged);
    }

    [Fact]
    public void InvokeLogsMissingComponentWithFullDetail()
    {
        // BF18: a dangling target logs full detail (target, component, method)
        // as a warning and stays safe to call again.
        var (scene, target) = CreateSceneWithTarget("Target");
        target.AddComponent<InheritedMethodComponent>();

        var gameEvent = new GameEvent
        {
            TargetGameObject = target,
            TargetComponentTypeName = "GoneComponent",
            MethodName = "Ping"
        };

        using var capture = new LogCapture();
        gameEvent.Invoke();

        var entry = Assert.Single(capture.Entries);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.Contains("Target", entry.Message);
        Assert.Contains("GoneComponent", entry.Message);
        Assert.Contains("Ping", entry.Message);
    }

    [Fact]
    public void InvokeLogsAndContinuesWhenTargetMethodThrows()
    {
        var (scene, target) = CreateSceneWithTarget("Target");
        target.AddComponent<ThrowingComponent>();

        var gameEvent = new GameEvent
        {
            TargetGameObject = target,
            TargetComponentTypeName = typeof(ThrowingComponent).FullName!,
            MethodName = "Explode"
        };

        using var capture = new LogCapture();
        gameEvent.Invoke();
        // The throw cleared the cached delegate; the next dispatch rebinds and
        // fires again instead of being dead, and dispatch keeps running.
        gameEvent.Invoke();

        Assert.Equal(2, capture.Entries.Count);
        foreach(var entry in capture.Entries)
        {
            Assert.Equal(LogSeverity.Error, entry.Severity);
            Assert.Contains("InvalidOperationException", entry.Message);
            Assert.Contains("boom", entry.Message);
            Assert.Contains("Explode", entry.Message);
            Assert.Contains(typeof(ThrowingComponent).FullName!, entry.Message);
        }
    }

    [Fact]
    public void InvokeLogsUnknownMethodWithFullDetail()
    {
        // BF18: a configured method the target does not expose is logged, not
        // silently swallowed.
        var (scene, target) = CreateSceneWithTarget("Target");
        target.AddComponent<InheritedMethodComponent>();

        var gameEvent = new GameEvent
        {
            TargetGameObject = target,
            TargetComponentTypeName = typeof(InheritedMethodComponent).FullName!,
            MethodName = "Nope"
        };

        using var capture = new LogCapture();
        gameEvent.Invoke();

        var entry = Assert.Single(capture.Entries);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.Contains("Nope", entry.Message);
    }
}
