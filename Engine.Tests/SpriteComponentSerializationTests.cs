using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

/// <summary>
/// Serialization round-trips for <see cref="SpriteComponent"/>'s asset paths,
/// including the Tier 2 <c>NormalMapPath</c> slot (LIGHTING_PLAN.md Phase 3).
/// Follows the ComponentSerializer.ExportComponent/ImportComponent pattern from
/// ComponentSerializerTests.
/// </summary>
public class SpriteComponentSerializationTests
{
    [Fact]
    public void NormalMapPath_RoundTrips()
    {
        var source = new SpriteComponent
        {
            TexturePath = "Enemies/goblin",
            NormalMapPath = "NormalMaps/goblin_normal"
        };

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.Equal("Enemies/goblin", exported["TexturePath"]);
        Assert.Equal("NormalMaps/goblin_normal", exported["NormalMapPath"]);

        // Runtime GPU fields stay out of the payload (same rule as Texture).
        Assert.False(exported.ContainsKey("NormalMap"));

        var target = new SpriteComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Equal(source.TexturePath, target.TexturePath);
        Assert.Equal(source.NormalMapPath, target.NormalMapPath);
    }

    [Fact]
    public void EmptyNormalMapPath_RoundTripsAsFlat()
    {
        var source = new SpriteComponent
        {
            TexturePath = "Props/barrel",
            NormalMapPath = null
        };

        var exported = ComponentSerializer.ExportComponent(source);
        var target = new SpriteComponent();
        ComponentSerializer.ImportComponent(target, exported);

        Assert.Null(target.NormalMapPath);
        // No path → no GPU texture; the lighting system leaves flat normals.
        Assert.Null(target.NormalMap);
        Assert.False(target.isNormalMapLoaded);
    }
}
