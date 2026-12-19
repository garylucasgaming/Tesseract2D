using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// M4 shader-integration coverage for <see cref="ParticleRenderSystem"/>
/// (doc 36 §3.3): the (blend mode, effect, parameter signature) group keys,
/// group membership, and first-driver selection behind the sprite
/// EffectGroup semantics. GPU-dependent parts (Effect compilation, the
/// actual re-Begin/Draw discipline, MatrixTransform values) are not covered
/// here — see the report note on the manual viewport smoke step.
/// </summary>
public class ParticleRenderSystemShaderGroupingTests
{
    private static ParticleBatchData EmptyBatch() =>
        new(System.Array.Empty<Vector2>(), System.Array.Empty<float>(), System.Array.Empty<float>(), System.Array.Empty<Color>(), 0);

    private static ParticleEmitterComponent EmitterOn(GameObject go, ParticleBlendMode blend)
    {
        var emitter = new ParticleEmitterComponent { BlendMode = blend };
        go.AddComponent(emitter);
        return emitter;
    }

    private static ShaderComponent ShaderOn(GameObject go, string effectPath)
    {
        var shader = new ShaderComponent { EffectPath = effectPath };
        go.AddComponent(shader);
        return shader;
    }

    private static GameObject NewGameObject(string name)
    {
        var go = new GameObject { Name = name };
        go.AddComponent(new TransformComponent());
        return go;
    }

    [Fact]
    public void GroupKey_SameEffectAndParameters_IsShared()
    {
        var goA = NewGameObject("A");
        var goB = NewGameObject("B");

        var keyA = ParticleRenderSystem.BuildEffectGroupKey(
            ParticleBlendMode.Alpha, ShaderOn(goA, "duotone"));
        var keyB = ParticleRenderSystem.BuildEffectGroupKey(
            ParticleBlendMode.Alpha, ShaderOn(goB, "duotone"));

        Assert.Equal(keyA, keyB);
    }

    [Fact]
    public void GroupKey_DifferentEffectPath_Splits()
    {
        var goA = NewGameObject("A");
        var goB = NewGameObject("B");

        var keyA = ParticleRenderSystem.BuildEffectGroupKey(
            ParticleBlendMode.Alpha, ShaderOn(goA, "duotone"));
        var keyB = ParticleRenderSystem.BuildEffectGroupKey(
            ParticleBlendMode.Alpha, ShaderOn(goB, "post/vignette"));

        Assert.NotEqual(keyA, keyB);
    }

    [Fact]
    public void GroupKey_DifferentExplicitParameters_Splits()
    {
        var goA = NewGameObject("A");
        var goB = NewGameObject("B");

        var shaderA = ShaderOn(goA, "duotone");
        var shaderB = ShaderOn(goB, "duotone");
        shaderB.SetParameters(new List<ShaderParameterValue>
        {
            new() { Name = "Strength", Kind = ShaderParameterKind.Float, Number = 0.5f },
        });

        var keyA = ParticleRenderSystem.BuildEffectGroupKey(ParticleBlendMode.Alpha, shaderA);
        var keyB = ParticleRenderSystem.BuildEffectGroupKey(ParticleBlendMode.Alpha, shaderB);

        Assert.NotEqual(keyA, keyB);
    }

    [Fact]
    public void GroupKey_DifferentBlendMode_Splits()
    {
        var go = NewGameObject("A");
        var shader = ShaderOn(go, "duotone");

        var alphaKey = ParticleRenderSystem.BuildEffectGroupKey(ParticleBlendMode.Alpha, shader);
        var additiveKey = ParticleRenderSystem.BuildEffectGroupKey(ParticleBlendMode.Additive, shader);

        Assert.NotEqual(alphaKey, additiveKey);
    }

    [Fact]
    public void JoinEffectGroup_NoShaderOrEmptyPath_ReturnsFalse()
    {
        var plain = NewGameObject("plain");
        var emptyPath = NewGameObject("emptyPath");

        var plainEmitter = EmitterOn(plain, ParticleBlendMode.Alpha);
        var emptyPathEmitter = EmitterOn(emptyPath, ParticleBlendMode.Alpha);
        ShaderOn(emptyPath, string.Empty);

        var groups = new List<ParticleRenderSystem.ParticleDrawGroup>();

        Assert.False(ParticleRenderSystem.JoinEffectGroup(plainEmitter, EmptyBatch(), groups));
        Assert.False(ParticleRenderSystem.JoinEffectGroup(emptyPathEmitter, EmptyBatch(), groups));
        Assert.Empty(groups);
    }

    [Fact]
    public void JoinEffectGroup_SameKeyEmitters_SingleGroupFirstDriverWins()
    {
        var goA = NewGameObject("A");
        var goB = NewGameObject("B");

        var emitterA = EmitterOn(goA, ParticleBlendMode.Alpha);
        var emitterB = EmitterOn(goB, ParticleBlendMode.Alpha);
        var shaderA = ShaderOn(goA, "duotone");
        ShaderOn(goB, "duotone");

        var groups = new List<ParticleRenderSystem.ParticleDrawGroup>();

        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitterA, EmptyBatch(), groups));
        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitterB, EmptyBatch(), groups));

        var group = Assert.Single(groups);
        Assert.Equal(2, group.Entries.Count);
        Assert.Same(shaderA, group.Shader);
        Assert.Equal(ParticleBlendMode.Alpha, group.BlendMode);
    }

    [Fact]
    public void JoinEffectGroup_DifferingParameters_SplitGroupsWithOwnDriver()
    {
        var goA = NewGameObject("A");
        var goB = NewGameObject("B");

        var emitterA = EmitterOn(goA, ParticleBlendMode.Alpha);
        var emitterB = EmitterOn(goB, ParticleBlendMode.Alpha);
        var shaderA = ShaderOn(goA, "duotone");
        var shaderB = ShaderOn(goB, "duotone");
        shaderB.SetParameters(new List<ShaderParameterValue>
        {
            new() { Name = "Strength", Kind = ShaderParameterKind.Float, Number = 0.5f },
        });

        var groups = new List<ParticleRenderSystem.ParticleDrawGroup>();

        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitterA, EmptyBatch(), groups));
        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitterB, EmptyBatch(), groups));

        Assert.Equal(2, groups.Count);
        Assert.Single(groups[0].Entries);
        Assert.Single(groups[1].Entries);
        Assert.Same(shaderA, groups[0].Shader);
        Assert.Same(shaderB, groups[1].Shader);
    }

    [Fact]
    public void JoinEffectGroup_SameEffectDifferingBlendMode_SplitsByBlend()
    {
        var goA = NewGameObject("A");
        var goB = NewGameObject("B");

        var emitterA = EmitterOn(goA, ParticleBlendMode.Alpha);
        var emitterB = EmitterOn(goB, ParticleBlendMode.Additive);
        ShaderOn(goA, "duotone");
        ShaderOn(goB, "duotone");

        var groups = new List<ParticleRenderSystem.ParticleDrawGroup>();

        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitterA, EmptyBatch(), groups));
        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitterB, EmptyBatch(), groups));

        Assert.Equal(2, groups.Count);
        Assert.Equal(ParticleBlendMode.Alpha, groups[0].BlendMode);
        Assert.Equal(ParticleBlendMode.Additive, groups[1].BlendMode);
    }

    [Fact]
    public void UnloadedEffectGroup_IsFormedButMarkedUnresolved()
    {
        // A shader-emitter whose effect has not been loaded yet still forms
        // the group (the load pass will resolve it), with Effect null — the
        // render pass skips the group rather than falling back to the
        // default shader (sprite semantics).
        var go = NewGameObject("A");
        var emitter = EmitterOn(go, ParticleBlendMode.Additive);
        ShaderOn(go, "duotone");

        var groups = new List<ParticleRenderSystem.ParticleDrawGroup>();
        Assert.True(ParticleRenderSystem.JoinEffectGroup(emitter, EmptyBatch(), groups));

        var group = Assert.Single(groups);
        Assert.Null(group.Effect);
        Assert.NotNull(group.Shader);
        Assert.Single(group.Entries);
    }
}
