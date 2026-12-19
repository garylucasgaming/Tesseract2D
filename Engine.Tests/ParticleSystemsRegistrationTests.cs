using Engine.Core.ECS;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Particle plan verification (doc 36 §6): registration-presence smoke for
/// both particle systems — gameplay band (update) and render band (render),
/// both with the editor-viewport preview contract (UsedInEditor = true).
/// </summary>
public sealed class ParticleSystemsRegistrationTests
{
    [Fact]
    public void BothParticleSystemsAreRegisteredAndEditorPreviewCapable()
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var update = scene.Systems.GetSystem<ParticleUpdateSystem>();
        var render = scene.Systems.GetSystem<ParticleRenderSystem>();

        Assert.NotNull(update);
        Assert.NotNull(render);
        Assert.True(update!.UsedInEditor);
        Assert.True(render!.UsedInEditor);
    }
}
