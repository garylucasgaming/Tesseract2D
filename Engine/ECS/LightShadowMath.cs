using Microsoft.Xna.Framework;
using System;

namespace Engine.Core.ECS
{
    /// <summary>
    /// Pure math for the Phase 4 shadow pass (LIGHTING_PLAN.md "Render pass"
    /// step 4): per-light 1D radial shadow maps rasterized on the CPU from
    /// LightOccluder2D geometry. No GPU state, so everything here is
    /// unit-testable (Engine.Tests LightShadowMathTests).
    ///
    /// Angles use the engine's Y-down convention everywhere: 0 = +X, positive
    /// = clockwise on screen (atan2(dy, dx)) — the same convention
    /// TransformComponent.Rotation and the Tier 1 cone gradients use.
    ///
    /// A shadow map is sampled by LIGHT-LOCAL angle: the angle a ray makes
    /// with the light's own axis, so spot cones (axis at local angle 0) and
    /// rotated point lights consume the same map unrotated; the SpriteBatch
    /// draw rotation re-aligns the texture with the world.
    /// </summary>
    public static class LightShadowMath
    {
        public const float TwoPi = MathF.PI * 2f;

        /// <summary>Angular samples in a 1D shadow map (the Tier 1 gradient textures use the same order of magnitude).</summary>
        public const int DefaultMapResolution = 128;

        /// <summary>One world-space occluder edge: the segment A→B darkens rays it blocks by <see cref="Strength"/> (0..1).</summary>
        public readonly record struct Edge(Vector2 A, Vector2 B, float Strength);

        /// <summary>Normalizes any angle into [0, 2π).</summary>
        public static float NormalizeAngle(float angle)
        {
            angle %= TwoPi;
            if(angle < 0f)
                angle += TwoPi;
            return angle;
        }

        /// <summary>
        /// Light-local angle of a world-space offset for a light whose axis is
        /// rotated by <paramref name="lightRotation"/>: local = world − rotation.
        /// </summary>
        public static float LightLocalAngle(float dx, float dy, float lightRotation)
        {
            return NormalizeAngle(MathF.Atan2(dy, dx) - lightRotation);
        }

        /// <summary>Closest distance from a point to a segment — the cheap pre-check that skips occluder edges beyond the light's radius (a segment farther than the radius can never be hit within it).</summary>
        public static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float lengthSquared = ab.LengthSquared();
            if(lengthSquared <= 1e-12f)
                return Vector2.Distance(point, a);

            float t = MathHelper.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0f, 1f);
            return Vector2.Distance(point, a + ab * t);
        }

        /// <summary>
        /// Distance along a normalized ray where it crosses segment a→b, or
        /// null when it does not (parallel, behind the origin, or outside the
        /// segment). Crossover products, no per-edge allocations.
        /// </summary>
        public static float? RaySegmentDistance(Vector2 origin, Vector2 direction, Vector2 a, Vector2 b)
        {
            var edge = b - a;
            float denom = direction.X * edge.Y - direction.Y * edge.X;
            if(MathF.Abs(denom) < 1e-9f)
                return null; // Parallel to the edge: no single crossing point.

            var toA = a - origin;
            float t = (toA.X * edge.Y - toA.Y * edge.X) / denom;
            float s = (toA.X * direction.Y - toA.Y * direction.X) / denom;
            const float epsilon = 1e-4f;
            if(t <= epsilon || s < 0f || s > 1f)
                return null;

            return t;
        }

        /// <summary>
        /// Rasterizes the 1D radial shadow map: <c>map[i]</c> is the visibility
        /// factor (1 = fully lit, lower = shadowed) for the ray at light-local
        /// angle <c>i / resolution · 2π</c>. The nearest blocking edge within
        /// the light's radius wins; hits beyond the radius do not shadow (the
        /// falloff is zero out there anyway). Occluder <see cref="Edge.Strength"/>
        /// scales how dark the nearest hit is, so overlapping occluders with
        /// different strengths compose by depth, not by product.
        /// </summary>
        public static float[] BuildShadowMap(Vector2 lightPosition, float lightRotation, float radius, ReadOnlySpan<Edge> edges, int resolution)
        {
            resolution = Math.Max(4, resolution);
            var map = new float[resolution];

            for(int i = 0; i < resolution; i++)
            {
                float localAngle = i * TwoPi / resolution;
                float worldAngle = localAngle + lightRotation;
                var direction = new Vector2(MathF.Cos(worldAngle), MathF.Sin(worldAngle));

                float nearest = float.MaxValue;
                float strength = 0f;
                for(int e = 0; e < edges.Length; e++)
                {
                    var edge = edges[e];
                    // Beyond-radius pre-check: a segment whose closest point is
                    // farther than the radius cannot be hit within it.
                    if(DistanceToSegment(lightPosition, edge.A, edge.B) >= radius)
                        continue;

                    if(RaySegmentDistance(lightPosition, direction, edge.A, edge.B) is { } hit && hit < nearest)
                    {
                        nearest = hit;
                        strength = MathHelper.Clamp(edge.Strength, 0f, 1f);
                    }
                }

                map[i] = nearest < radius ? 1f - strength : 1f;
            }

            return map;
        }

        /// <summary>
        /// Bilinear sample of a shadow map by light-local angle, wrapping
        /// across the 0/2π seam (smooths the angular stair-stepping between
        /// samples). Missing/empty map = fully lit.
        /// </summary>
        public static float SampleShadowMap(float[]? map, float localAngle)
        {
            if(map == null || map.Length == 0)
                return 1f;

            float position = NormalizeAngle(localAngle) / TwoPi * map.Length;
            int index0 = (int)position % map.Length;
            int index1 = (index0 + 1) % map.Length;
            float fraction = position - MathF.Floor(position);
            return map[index0] + (map[index1] - map[index0]) * fraction;
        }

        /// <summary>How much light survives a shadow of the given strength: visibility 1 stays 1, visibility 0 drops to 1 − strength.</summary>
        public static float ShadowFactor(float visibility, float strength)
        {
            return 1f - MathHelper.Clamp(strength, 0f, 1f) * (1f - MathHelper.Clamp(visibility, 0f, 1f));
        }

        /// <summary>
        /// Radial falloff mirroring the Tier 1 gradient textures
        /// (pow(saturate(1 − t), power), t = 0 at the light center → 1 at the
        /// radius edge) so a shadowed light's lit regions match its unshadowed
        /// contribution exactly.
        /// </summary>
        public static float RadialFalloff(float radialT, float falloffPower)
        {
            return MathF.Pow(MathF.Max(0f, 1f - radialT), falloffPower);
        }

        /// <summary>
        /// Angular cone factor mirroring the Tier 1 cone gradient (0 outside
        /// the half-angle, pow(1 − t, falloff) toward the edge) — the
        /// consumption-side cone clip for spot shadows. Angles beyond ±π are
        /// impossible in texture space and the gradient clamps the half-angle
        /// to ≤ 180°, so the raw Atan2 range suffices.
        /// </summary>
        public static float ConeFalloff(float localAngle, float halfAngleRadians, float coneFalloff)
        {
            if(halfAngleRadians <= 0f)
                return 0f;

            // Full-circle cone (ConeAngle >= 359.5°, halfAngle >= ~179.75°
            // ≈ 3.1372 rad): the footprint has no angular shaping at all —
            // the raw Atan2 range would otherwise fade toward the 0/2π seam
            // exactly like the bug the Tier 1 cone-gradient special case
            // fixes.
            if(halfAngleRadians >= 3.1372f)
                return 1f;

            float angularT = MathF.Abs(localAngle) / halfAngleRadians;
            if(angularT >= 1f)
                return 0f;

            return MathF.Pow(1f - angularT, coneFalloff);
        }

        /// <summary>
        /// Lit factor for one footprint texel: the light's offset (dx, dy) in
        /// world units from the light center, in the LIGHT-LOCAL frame (the
        /// texture's own axes before the draw rotation). Combines the Tier 1
        /// falloff with the 1D shadow map sampled at the texel's angle, so the
        /// occlusion multiplies the light's contribution before it accumulates.
        /// </summary>
        public static float FootprintFactor(
            float dx,
            float dy,
            float radius,
            bool isSpot,
            float halfAngleRadians,
            float coneFalloff,
            float falloffPower,
            float[]? shadowMap)
        {
            float distance = MathF.Sqrt(dx * dx + dy * dy);
            float value = RadialFalloff(distance / MathF.Max(radius, 1e-4f), falloffPower);
            if(isSpot)
            {
                float angle = MathF.Atan2(dy, dx);
                value *= ConeFalloff(angle, halfAngleRadians, coneFalloff);
                value *= SampleShadowMap(shadowMap, angle);
            }
            else
            {
                value *= SampleShadowMap(shadowMap, MathF.Atan2(dy, dx));
            }

            return MathHelper.Clamp(value, 0f, 1f);
        }
    }
}
