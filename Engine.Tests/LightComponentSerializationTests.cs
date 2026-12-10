using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

/// <summary>
/// Serialization round-trips for the Tier 1 light components (LIGHTING_PLAN.md
/// Phase 1), following the ComponentSerializer.ExportComponent/ImportComponent
/// pattern from ComponentSerializerTests.
/// </summary>
public class LightComponentSerializationTests
{
    [Fact]
    public void PointLight2D_RoundTripsAllFields()
    {
        var source = new PointLight2D
        {
            Color = new Vector3(0.25f, 0.5f, 0.75f),
            Intensity = 1.5f,
            Radius = 320f,
            FalloffPower = 2.5f,
            Static = true,
            BlendMode = LightBlendMode.Additive,
            CastShadows = true,
            ModulationCurve = "builtin/flicker",
            ModulationMode = LightModulationMode.Both
        };

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.Equal(0.25f, ((Dictionary<string, float>)exported["Color"])["X"]);
        Assert.Equal("Additive", exported["BlendMode"]);
        Assert.Equal("Both", exported["ModulationMode"]);
        Assert.Equal("builtin/flicker", exported["ModulationCurve"]);

        var target = new PointLight2D();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(source.Color, target.Color);
        Assert.Equal(source.Intensity, target.Intensity);
        Assert.Equal(source.Radius, target.Radius);
        Assert.Equal(source.FalloffPower, target.FalloffPower);
        Assert.Equal(source.Static, target.Static);
        Assert.Equal(source.BlendMode, target.BlendMode);
        Assert.Equal(source.CastShadows, target.CastShadows);
        Assert.Equal(source.ModulationCurve, target.ModulationCurve);
        Assert.Equal(source.ModulationMode, target.ModulationMode);
    }

    [Fact]
    public void SpotLight2D_RoundTripsAllFields()
    {
        var source = new SpotLight2D
        {
            Color = new Vector3(1f, 0.4f, 0.1f),
            Intensity = 2f,
            Radius = 128f,
            FalloffPower = 3f,
            ConeAngle = 90f,
            ConeFalloff = 4f,
            Static = true,
            BlendMode = LightBlendMode.Multiplicative,
            CastShadows = true,
            ModulationCurve = "combat/pulse",
            ModulationMode = LightModulationMode.Radius
        };

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.Equal("Multiplicative", exported["BlendMode"]);
        Assert.Equal(90f, Convert.ToSingle(exported["ConeAngle"]));
        Assert.Equal(4f, Convert.ToSingle(exported["ConeFalloff"]));

        var target = new SpotLight2D();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(source.Color, target.Color);
        Assert.Equal(source.Intensity, target.Intensity);
        Assert.Equal(source.Radius, target.Radius);
        Assert.Equal(source.FalloffPower, target.FalloffPower);
        Assert.Equal(source.ConeAngle, target.ConeAngle);
        Assert.Equal(source.ConeFalloff, target.ConeFalloff);
        Assert.Equal(source.Static, target.Static);
        Assert.Equal(source.BlendMode, target.BlendMode);
        Assert.Equal(source.CastShadows, target.CastShadows);
        Assert.Equal(source.ModulationCurve, target.ModulationCurve);
        Assert.Equal(source.ModulationMode, target.ModulationMode);
    }

    [Fact]
    public void TextureLight2D_RoundTripsAllFields()
    {
        var source = new TextureLight2D
        {
            Color = new Vector3(0.2f, 0.3f, 0.9f),
            Intensity = 1.25f,
            Radius = 384f,
            Static = true,
            BlendMode = LightBlendMode.Additive,
            CastShadows = false,
            ModulationCurve = "builtin/pulse",
            ModulationMode = LightModulationMode.Both,
            TexturePath = "Assets/Textures/Lights/softglow"
        };

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.Equal("Additive", exported["BlendMode"]);
        Assert.Equal("Assets/Textures/Lights/softglow", exported["TexturePath"]);

        var target = new TextureLight2D();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(source.Color, target.Color);
        Assert.Equal(source.Intensity, target.Intensity);
        Assert.Equal(source.Radius, target.Radius);
        Assert.Equal(source.Static, target.Static);
        Assert.Equal(source.BlendMode, target.BlendMode);
        Assert.Equal(source.CastShadows, target.CastShadows);
        Assert.Equal(source.ModulationCurve, target.ModulationCurve);
        Assert.Equal(source.ModulationMode, target.ModulationMode);
        Assert.Equal(source.TexturePath, target.TexturePath);
    }

    [Fact]
    public void DirectionalLight2D_RoundTripsAllFields()
    {
        var source = new DirectionalLight2D
        {
            Color = new Vector3(0.9f, 0.8f, 0.7f),
            Intensity = 0.5f,
            Radius = 64f,
            FalloffPower = 1f,
            Static = true,
            BlendMode = LightBlendMode.Multiplicative,
            CastShadows = false,
            ModulationCurve = string.Empty,
            ModulationMode = LightModulationMode.Both
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var target = new DirectionalLight2D();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(source.Color, target.Color);
        Assert.Equal(source.Intensity, target.Intensity);
        Assert.Equal(source.Radius, target.Radius);
        Assert.Equal(source.FalloffPower, target.FalloffPower);
        Assert.Equal(source.Static, target.Static);
        Assert.Equal(source.BlendMode, target.BlendMode);
        Assert.Equal(source.CastShadows, target.CastShadows);
        Assert.Equal(source.ModulationCurve, target.ModulationCurve);
        Assert.Equal(source.ModulationMode, target.ModulationMode);
    }

    [Fact]
    public void AmbientLight2D_RoundTripsAllFields()
    {
        var source = new AmbientLight2D
        {
            Color = new Vector3(0.1f, 0.2f, 0.3f),
            Intensity = 1.25f,
            Radius = 16f,
            FalloffPower = 2f,
            Static = true,
            BlendMode = LightBlendMode.Additive,
            CastShadows = true,
            ModulationCurve = "builtin/sine-pulse",
            ModulationMode = LightModulationMode.Intensity
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var target = new AmbientLight2D();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(source.Color, target.Color);
        Assert.Equal(source.Intensity, target.Intensity);
        Assert.Equal(source.Radius, target.Radius);
        Assert.Equal(source.FalloffPower, target.FalloffPower);
        Assert.Equal(source.Static, target.Static);
        Assert.Equal(source.BlendMode, target.BlendMode);
        Assert.Equal(source.CastShadows, target.CastShadows);
        Assert.Equal(source.ModulationCurve, target.ModulationCurve);
        Assert.Equal(source.ModulationMode, target.ModulationMode);
    }

    [Fact]
    public void LightComponents_ExportEveryFlattenedFieldWithDefaults()
    {
        // Every light type exposes the shared flattened field set (Radius is
        // present even on directional/ambient, where it is ignored), plus the
        // inert Phase 2 modulation fields, so one schema round-trip suffices.
        string[] sharedFields =
        {
            "Color", "Intensity", "Radius", "FalloffPower", "Static",
            "BlendMode", "CastShadows", "ModulationCurve", "ModulationMode"
        };

        foreach(var component in new GameComponent[]
        {
            new PointLight2D(),
            new SpotLight2D(),
            new TextureLight2D(),
            new DirectionalLight2D(),
            new AmbientLight2D()
        })
        {
            var exported = ComponentSerializer.ExportComponent(component);
            foreach(var field in sharedFields)
            {
                Assert.True(exported.ContainsKey(field), $"{component.GetType().Name} is missing '{field}'.");
            }

            // Re-importing a fresh component's own export must not move any
            // default (covers the default values incl. enum defaults).
            var roundTrip = (GameComponent)Activator.CreateInstance(component.GetType())!;
            ComponentSerializer.ImportComponent(roundTrip, exported);
            var reExported = ComponentSerializer.ExportComponent(roundTrip);
            Assert.Equal(exported.Count, reExported.Count);
        }
    }
}
