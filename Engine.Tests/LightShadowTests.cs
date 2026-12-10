using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

/// <summary>
/// Phase 4 cast shadows (LIGHTING_PLAN.md "### Phase 4"): the
/// <see cref="LightOccluder2D"/> serialization round-trip and the pure-math
/// contract of <see cref="LightShadowMath"/> — angular extent/wrap, ray-segment
/// depth, cone clipping and strength scaling. No GPU state involved.
/// </summary>
public class LightShadowTests
{
    private static void RoundTrip(LightOccluder2D source, LightOccluder2D target)
    {
        var exported = ComponentSerializer.ExportComponent(source);
        ComponentSerializer.ImportComponent(target, exported);
        // List<Vector2> resolves in the reference pass (the same two-pass flow
        // scene loading uses for PolygonColliderComponent.Vertices).
        ComponentSerializer.ResolveComponentReferences(target, exported, new Dictionary<System.Guid, GameObject>());
    }

    [Fact]
    public void LightOccluder2D_RoundTripsPolygonFields()
    {
        var source = new LightOccluder2D
        {
            Shape = OccluderShapeMode.Polygon,
            BoxSize = new Vector2(32f, 48f),
            Vertices = new List<Vector2>
            {
                new(0f, 0f),
                new(32f, 0f),
                new(16f, 24f)
            },
            ShadowStrength = 0.75f
        };

        var target = new LightOccluder2D();
        RoundTrip(source, target);

        Assert.Equal(OccluderShapeMode.Polygon, target.Shape);
        Assert.Equal(new Vector2(32f, 48f), target.BoxSize);
        Assert.Equal(source.Vertices, target.Vertices);
        Assert.Equal(0.75f, target.ShadowStrength);
    }

    [Fact]
    public void LightOccluder2D_RoundTripsBoxDefaults()
    {
        var source = new LightOccluder2D();

        var exported = ComponentSerializer.ExportComponent(source);
        Assert.Equal("Box", exported["Shape"]);
        Assert.True(exported.ContainsKey("BoxSize"));
        Assert.True(exported.ContainsKey("ShadowStrength"));

        var target = new LightOccluder2D();
        RoundTrip(source, target);

        Assert.Equal(OccluderShapeMode.Box, target.Shape);
        Assert.Equal(new Vector2(64f, 64f), target.BoxSize);
        Assert.Equal(1f, target.ShadowStrength);
    }

    // --- angles -------------------------------------------------------------

    [Fact]
    public void NormalizeAngle_WrapsIntoUnitRange()
    {
        Assert.Equal(0f, LightShadowMath.NormalizeAngle(0f), 5);
        Assert.Equal(LightShadowMath.TwoPi - 0.5f, LightShadowMath.NormalizeAngle(-0.5f), 5);
        Assert.Equal(0.25f, LightShadowMath.NormalizeAngle(LightShadowMath.TwoPi + 0.25f), 5);
        Assert.Equal(0f, LightShadowMath.NormalizeAngle(LightShadowMath.TwoPi), 5);
    }

    [Fact]
    public void LightLocalAngle_SubtractsTheLightRotation()
    {
        // World direction +Y (π/2) on a light rotated 90° is local angle 0.
        Assert.Equal(0f, LightShadowMath.LightLocalAngle(0f, 1f, MathF.PI / 2f), 5);
        // Unrotated light: local angle is the world angle.
        Assert.Equal(MathF.PI / 4f, LightShadowMath.LightLocalAngle(1f, 1f, 0f), 5);
    }

    // --- ray/segment depth --------------------------------------------------

    [Fact]
    public void RaySegmentDistance_HitsAtExpectedDepth()
    {
        float? hit = LightShadowMath.RaySegmentDistance(
            new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(50f, -10f), new Vector2(50f, 10f));
        Assert.NotNull(hit);
        Assert.Equal(50f, hit.Value, 4);
    }

    [Fact]
    public void RaySegmentDistance_RejectsParallelBehindAndOutside()
    {
        // Parallel to the edge.
        Assert.Null(LightShadowMath.RaySegmentDistance(
            new Vector2(0f, 0f), new Vector2(0f, 1f),
            new Vector2(50f, -10f), new Vector2(50f, 10f)));
        // Segment behind the ray origin.
        Assert.Null(LightShadowMath.RaySegmentDistance(
            new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(-50f, -10f), new Vector2(-50f, 10f)));
        // Crossing point outside the segment span.
        Assert.Null(LightShadowMath.RaySegmentDistance(
            new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(50f, 10f), new Vector2(50f, 20f)));
    }

    [Fact]
    public void DistanceToSegment_PreCheckSkipsFarOccluders()
    {
        Assert.Equal(50f, LightShadowMath.DistanceToSegment(
            new Vector2(0f, 0f), new Vector2(50f, -10f), new Vector2(50f, 10f)), 4);
        // Point projects inside the segment: distance is the perpendicular.
        Assert.Equal(50f, LightShadowMath.DistanceToSegment(
            new Vector2(0f, 0f), new Vector2(50f, -200f), new Vector2(50f, 300f)), 4);
    }

    // --- 1D shadow map ------------------------------------------------------

    /// <summary>A vertical wall at x = 50 spanning y = -100..100.</summary>
    private static LightShadowMath.Edge WallAtX50(float strength = 1f) =>
        new(new Vector2(50f, -100f), new Vector2(50f, 100f), strength);

    [Fact]
    public void BuildShadowMap_BlocksTowardTheOccluder()
    {
        var map = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), 0f, 100f, new[] { WallAtX50() }, 4);

        // Resolution 4: local angles 0 (+X, at the wall), π/2, π, 3π/2.
        Assert.Equal(0f, map[0], 5);  // Into the wall: fully dark.
        Assert.Equal(1f, map[1], 5);  // +Y: clear.
        Assert.Equal(1f, map[2], 5);  // -X: clear.
        Assert.Equal(1f, map[3], 5);  // -Y: clear.
    }

    [Fact]
    public void BuildShadowMap_ScalesByOccluderStrength()
    {
        var map = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), 0f, 100f, new[] { WallAtX50(0.3f) }, 4);

        Assert.Equal(0.7f, map[0], 5);
        Assert.Equal(1f, map[2], 5);
    }

    [Fact]
    public void BuildShadowMap_NearestOccluderWins()
    {
        // A second wall behind the first: its stronger strength must not
        // darken a ray already blocked by the nearer, lighter occluder.
        var behindWall = new LightShadowMath.Edge(new Vector2(80f, -100f), new Vector2(80f, 100f), 1f);
        var map = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), 0f, 100f, new[] { WallAtX50(0.3f), behindWall }, 4);

        Assert.Equal(0.7f, map[0], 5);
    }

    [Fact]
    public void BuildShadowMap_IgnoresOccludersBeyondRadius()
    {
        var farWall = new LightShadowMath.Edge(new Vector2(150f, -100f), new Vector2(150f, 100f), 1f);
        var map = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), 0f, 100f, new[] { farWall }, 4);

        Assert.All(map, visibility => Assert.Equal(1f, visibility, 5));
    }

    [Fact]
    public void BuildShadowMap_SampleFrameFollowsTheLightRotation()
    {
        // Light rotated 90°: local angle 0 points at world +Y, which the
        // horizontal wall at y = 50 blocks. The same wall leaves an
        // unrotated light untouched (the ray toward +X is parallel to it).
        var wall = new LightShadowMath.Edge(new Vector2(-100f, 50f), new Vector2(100f, 50f), 1f);

        var rotated = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), MathF.PI / 2f, 100f, new[] { wall }, 4);
        Assert.Equal(0f, rotated[0], 5);
        Assert.Equal(1f, rotated[1], 5);
        Assert.Equal(1f, rotated[2], 5);
        Assert.Equal(1f, rotated[3], 5);

        var unrotated = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), 0f, 100f, new[] { wall }, 4);
        // The wall at world +Y blocks the +Y ray regardless of the light's own
        // frame: unrotated, it lands on local angle π/2 instead of 0 — the
        // same occluder, a different map index.
        Assert.Equal(1f, unrotated[0], 5f);
        Assert.Equal(0f, unrotated[1], 5f);
        Assert.Equal(1f, unrotated[2], 5f);
        Assert.Equal(1f, unrotated[3], 5f);
    }

    [Fact]
    public void SampleShadowMap_BilinearAcrossTheWrapSeam()
    {
        // Resolution 2: map[0] (angle 0) dark, map[1] (angle π) lit — the map
        // is continuous across the 0/2π seam: sampling just below 2π must
        // approach map[0]'s value.
        var map = new[] { 0f, 1f };

        float nearZero = LightShadowMath.SampleShadowMap(map, 0.01f);
        float nearFullCircle = LightShadowMath.SampleShadowMap(map, LightShadowMath.TwoPi - 0.01f);

        Assert.True(nearZero < 0.05f, $"Expected ≈0 near angle 0, got {nearZero}.");
        Assert.True(nearFullCircle < 0.05f, $"Expected ≈0 just below 2π, got {nearFullCircle}.");
        Assert.Equal(0.5f, LightShadowMath.SampleShadowMap(map, MathF.PI / 2f), 3);
    }

    // --- footprint factors --------------------------------------------------

    [Fact]
    public void FootprintFactor_MatchesTheRadialFalloffWhenUnshadowed()
    {
        // falloffPower 1 at t = 0.1 → 0.9; no shadow map = fully lit.
        float value = LightShadowMath.FootprintFactor(10f, 0f, 100f, isSpot: false, 0f, 0f, 1f, null);
        Assert.Equal(0.9f, value, 4);

        // Exactly at the radius the falloff reaches zero.
        Assert.Equal(0f, LightShadowMath.FootprintFactor(100f, 0f, 100f, isSpot: false, 0f, 0f, 1f, null), 4);
    }

    [Fact]
    public void FootprintFactor_DarkensByShadowStrength()
    {
        var map = LightShadowMath.BuildShadowMap(
            new Vector2(0f, 0f), 0f, 100f, new[] { WallAtX50(0.5f) }, 128);

        // A texel straight into the wall keeps only 1 − 0.5 of its falloff.
        float value = LightShadowMath.FootprintFactor(10f, 0f, 100f, isSpot: false, 0f, 0f, 1f, map);
        Assert.Equal(0.45f, value, 4);

        // Away from the wall the footprint is untouched.
        float lit = LightShadowMath.FootprintFactor(-10f, 0f, 100f, isSpot: false, 0f, 0f, 1f, map);
        Assert.Equal(0.9f, lit, 4);
    }

    [Fact]
    public void FootprintFactor_SpotClipsOutsideTheCone()
    {
        // Half-angle 45°: a texel at +90° is outside the cone even though the
        // shadow map is fully lit there; inside the cone the falloff applies.
        const float halfAngle = MathF.PI / 4f;
        float outside = LightShadowMath.FootprintFactor(0f, 10f, 100f, isSpot: true, halfAngle, 1f, 1f, null);
        float inside = LightShadowMath.FootprintFactor(10f, 0f, 100f, isSpot: true, halfAngle, 1f, 1f, null);

        Assert.Equal(0f, outside, 4);
        Assert.Equal(0.9f, inside, 4);
    }

    [Fact]
    public void ConeFalloff_ReachesZeroAtTheHalfAngle()
    {
        const float halfAngle = MathF.PI / 4f;
        Assert.Equal(1f, LightShadowMath.ConeFalloff(0f, halfAngle, 1f), 5);
        Assert.Equal(0f, LightShadowMath.ConeFalloff(halfAngle, halfAngle, 1f), 5);
        Assert.Equal(0f, LightShadowMath.ConeFalloff(-halfAngle, halfAngle, 1f), 5);
        Assert.Equal(0f, LightShadowMath.ConeFalloff(MathF.PI, halfAngle, 1f), 5);
    }

    [Fact]
    public void ConeFalloff_FullCircleIsUniform()
    {
        // 359.5° cone → halfAngle 179.75°; matches the CreateConeGradient
        // special case, so the shadow footprint has no back-seam dark line.
        const float fullCircleHalfAngle = 179.75f * MathF.PI / 180f;
        Assert.Equal(1f, LightShadowMath.ConeFalloff(0f, fullCircleHalfAngle, 1f), 5);
        Assert.Equal(1f, LightShadowMath.ConeFalloff(MathF.PI, fullCircleHalfAngle, 1f), 5);
        Assert.Equal(1f, LightShadowMath.ConeFalloff(-2.5f, fullCircleHalfAngle, 3f), 5);
    }

    [Fact]
    public void ShadowFactor_ScalesVisibilityByStrength()
    {
        Assert.Equal(1f, LightShadowMath.ShadowFactor(1f, 1f), 5);
        Assert.Equal(0f, LightShadowMath.ShadowFactor(0f, 1f), 5);
        Assert.Equal(0.5f, LightShadowMath.ShadowFactor(0f, 0.5f), 5);
        Assert.Equal(1f, LightShadowMath.ShadowFactor(1f, 0.5f), 5);
    }

    [Fact]
    public void OccluderComponent_CollectsIndependentlyOfLights()
    {
        // An entity may carry an occluder next to a light: the two pass through
        // different collections, so this stays a shape/serialization sanity
        // check — a fresh occluder defaults to a visible box silhouette.
        var occluder = new LightOccluder2D();
        Assert.Equal(OccluderShapeMode.Box, occluder.Shape);
        Assert.Equal(1f, occluder.ShadowStrength, 5);
        Assert.Empty(occluder.Vertices);
        Assert.IsAssignableFrom<GameComponent>(occluder);
    }
}
