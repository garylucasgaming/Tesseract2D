using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// M1 serialization coverage for <see cref="ParticleEmitterComponent"/>:
/// the full authoring surface (emission, start properties + randomness,
/// curve references, behavior, renderer) survives a GameObject round trip
/// with non-default values everywhere, the burst list round-trips through
/// its targeted <see cref="ComponentSerializer"/> branch, and the runtime
/// state (Texture / isTextureLoaded / playback bookkeeping) is never
/// exported.
/// </summary>
public class ParticleEmitterComponentRoundTripTests
{
    private static ParticleEmitterComponent FullyAuthored() => new()
    {
        RateOverTime = 24.5f,
        Bursts = new List<ParticleBurst>
        {
            new(0.25f, 40),
            new(1.5f, 12),
        },
        EmissionShape = ParticleEmissionShape.Circle,
        ShapeExtents = new Vector2(64f, 32f),
        MaxParticles = 512,

        StartLifetime = 3.25f,
        StartSpeed = 18.5f,
        StartSize = 2.5f,
        StartRotation = 45f,
        StartColor = new Vector4(0.9f, 0.4f, 0.2f, 0.75f),

        StartLifetimeRandomness = 0.4f,
        StartSpeedRandomness = 0.25f,
        StartSizeRandomness = 0.1f,
        StartRotationRandomness = 0.5f,
        StartColorRandomness = 0.6f,

        SizeCurvePath = "particles/size",
        SpeedCurvePath = "particles/speed",
        RotationCurvePath = "particles/spin",
        ColorCurvePath = "particles/fade",
        GravityCurvePath = "particles/gravity",

        Looping = false,
        PlayOnAwake = false,
        SimulationSpace = ParticleSimulationSpace.World,
        GravityModifier = 9.75f,
        TurbulenceStrength = 1.25f,
        BlendMode = ParticleBlendMode.Additive,

        TexturePath = "particles/spark",
        SortingLayer = DrawLayer.Foreground,
        LayerDepth = 0.42f,
    };

    [Fact]
    public void SettingsRoundTrip_AllPropertiesSurvive()
    {
        var source = new GameObject { Name = "Emitter" };
        source.AddComponent(new TransformComponent());
        source.AddComponent(FullyAuthored());

        var dto = GameObjectSerializer.ExportGameObject(source);
        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<ParticleEmitterComponent>();

        Assert.NotNull(restored);

        // Emission
        Assert.Equal(24.5f, restored.RateOverTime);
        Assert.Equal(2, restored.Bursts.Count);
        Assert.Equal(0.25f, restored.Bursts[0].Time);
        Assert.Equal(40, restored.Bursts[0].Count);
        Assert.Equal(1.5f, restored.Bursts[1].Time);
        Assert.Equal(12, restored.Bursts[1].Count);
        Assert.Equal(ParticleEmissionShape.Circle, restored.EmissionShape);
        Assert.Equal(new Vector2(64f, 32f), restored.ShapeExtents);
        Assert.Equal(512, restored.MaxParticles);

        // Start properties + randomness
        Assert.Equal(3.25f, restored.StartLifetime);
        Assert.Equal(18.5f, restored.StartSpeed);
        Assert.Equal(2.5f, restored.StartSize);
        Assert.Equal(45f, restored.StartRotation);
        Assert.Equal(new Vector4(0.9f, 0.4f, 0.2f, 0.75f), restored.StartColor);
        Assert.Equal(0.4f, restored.StartLifetimeRandomness);
        Assert.Equal(0.25f, restored.StartSpeedRandomness);
        Assert.Equal(0.1f, restored.StartSizeRandomness);
        Assert.Equal(0.5f, restored.StartRotationRandomness);
        Assert.Equal(0.6f, restored.StartColorRandomness);

        // Over-lifetime curve references
        Assert.Equal("particles/size", restored.SizeCurvePath);
        Assert.Equal("particles/speed", restored.SpeedCurvePath);
        Assert.Equal("particles/spin", restored.RotationCurvePath);
        Assert.Equal("particles/fade", restored.ColorCurvePath);
        Assert.Equal("particles/gravity", restored.GravityCurvePath);

        // Behavior
        Assert.False(restored.Looping);
        Assert.False(restored.PlayOnAwake);
        Assert.Equal(ParticleSimulationSpace.World, restored.SimulationSpace);
        Assert.Equal(9.75f, restored.GravityModifier);
        Assert.Equal(1.25f, restored.TurbulenceStrength);
        Assert.Equal(ParticleBlendMode.Additive, restored.BlendMode);

        // Renderer
        Assert.Equal("particles/spark", restored.TexturePath);
        Assert.Equal(DrawLayer.Foreground, restored.SortingLayer);
        Assert.Equal(0.42f, restored.LayerDepth);
    }

    [Fact]
    public void RuntimeStateIsNotExported()
    {
        var source = new GameObject { Name = "Emitter" };
        source.AddComponent(FullyAuthored());
        var emitter = source.GetComponent<ParticleEmitterComponent>()!;

        // Populate runtime state the serializer must NOT persist. The GPU
        // texture cannot be constructed without a graphics device, so the
        // playback bookkeeping stands in for all ignored runtime fields.
        emitter.isPlaying = true;
        emitter.playbackTime = 3.3f;
        emitter.emissionAccumulator = 0.7f;

        var dto = GameObjectSerializer.ExportGameObject(source);
        var exported = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(ParticleEmitterComponent)]);

        foreach(var runtimeKey in new[] { "Texture", "isTextureLoaded", "isPlaying", "playbackTime", "emissionAccumulator" })
            Assert.False(exported.ContainsKey(runtimeKey), $"runtime state '{runtimeKey}' must not be serialized");

        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<ParticleEmitterComponent>()!;

        // Runtime state resets to fresh defaults on load.
        Assert.False(restored.isPlaying);
        Assert.Equal(0f, restored.playbackTime);
        Assert.Equal(0f, restored.emissionAccumulator);
        Assert.False(restored.isTextureLoaded);
        Assert.Null(restored.Texture);
    }

    [Fact]
    public void EmptyBurstListExportsAsEmptyAndImportsAsEmpty()
    {
        var source = new GameObject { Name = "Emitter" };
        source.AddComponent(new ParticleEmitterComponent());

        var dto = GameObjectSerializer.ExportGameObject(source);
        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<ParticleEmitterComponent>()!;

        Assert.NotNull(restored.Bursts);
        Assert.Empty(restored.Bursts);
        // Defaults keep their Unity-parity starting values.
        Assert.Equal(10f, restored.RateOverTime);
        Assert.True(restored.Looping);
        Assert.True(restored.PlayOnAwake);
        Assert.Equal(ParticleSimulationSpace.Local, restored.SimulationSpace);
        Assert.Equal(ParticleBlendMode.Alpha, restored.BlendMode);
        Assert.Equal(DrawLayer.Default, restored.SortingLayer);
        Assert.Equal(ParticleEmissionShape.Point, restored.EmissionShape);
    }
}
