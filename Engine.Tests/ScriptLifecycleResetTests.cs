using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

public class ScriptLifecycleResetTests
{
    [Fact]
    public void ResetScriptLifecycleClearsHasStartedOnAllScriptComponents()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);

        var started = scene.Spawn("Runner").AddComponent<ScriptComponent>();
        started.hasStarted = true;

        var child = scene.Spawn("Nested").AddComponent<ProbeScript>();
        child.hasStarted = true;

        var idle = scene.Spawn("Idle").AddComponent<ScriptComponent>();

        scene.ResetScriptLifecycle();

        Assert.False(started.hasStarted);
        Assert.False(child.hasStarted);
        Assert.False(idle.hasStarted);
    }

    private sealed class ProbeScript : ScriptComponent
    {
    }
}
