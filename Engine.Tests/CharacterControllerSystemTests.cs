using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

public sealed class CharacterControllerSystemTests
{
    private const float DeltaTime = 0.1f;

    private static GameScene CreateScene(out GameObject entity, out CharacterControllerComponent controller, EngineContext? context = null)
    {
        context ??= new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);
        entity = scene.Spawn("Box", 0f, 0f);
        controller = entity.AddComponent<CharacterControllerComponent>();
        return scene;
    }

    [Fact]
    public void VelocityIntegratesOntoTransformEachFrame()
    {
        var scene = CreateScene(out var entity, out var controller);
        controller.UseGravity = false;
        controller.VelocityX = 50f;
        controller.VelocityY = -30f;

        scene.Update(DeltaTime, playModeActive: true);

        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.Equal(5f, transform.X, 3f);
        Assert.Equal(-3f, transform.Y, 3f);

        scene.Update(DeltaTime, playModeActive: true);

        Assert.Equal(10f, transform.X, 3f);
        Assert.Equal(-6f, transform.Y, 3f);
    }

    [Fact]
    public void GravityAccumulatesAndClampsToMaxFallSpeed()
    {
        var scene = CreateScene(out var entity, out var controller);
        controller.UseGravity = true;
        controller.Gravity = 100f;
        controller.MaxFallSpeed = 15f;

        // Step 1: v = 10, y = 1. Step 2: v clamps to 15, y = 2.5. Step 3: v stays 15, y = 4.
        scene.Update(DeltaTime, playModeActive: true);
        scene.Update(DeltaTime, playModeActive: true);
        scene.Update(DeltaTime, playModeActive: true);

        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.Equal(4f, transform.Y, 3f);
        Assert.Equal(15f, controller.VelocityY, 3f);
    }

    [Fact]
    public void DoesNotRunWhileEditing()
    {
        var context = new EngineContext { PlayState = false };
        var scene = CreateScene(out var entity, out var controller, context);
        controller.VelocityX = 50f;
        controller.VelocityY = 50f;

        scene.Update(DeltaTime, playModeActive: false);

        var transform = entity.GetComponent<TransformComponent>()!;
        Assert.Equal(0f, transform.X, 3f);
        Assert.Equal(0f, transform.Y, 3f);
    }
}
