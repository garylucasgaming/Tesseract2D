namespace Engine.Core.Noise;

/// <summary>
/// Noise algorithms exposed by the engine sampler. Wraps the vendored
/// <see cref="FastNoiseLite"/> types with engine-friendly aliases:
/// <see cref="Simplex"/> maps to FastNoiseLite's OpenSimplex2 and
/// <see cref="Worley"/> maps to FastNoiseLite's Cellular.
/// </summary>
public enum NoiseType
{
    /// <summary>Classic gradient (Perlin) noise.</summary>
    Perlin,

    /// <summary>OpenSimplex2 gradient noise (alias for FastNoiseLite's OpenSimplex2).</summary>
    Simplex,

    /// <summary>FastNoiseLite OpenSimplex2, identical to <see cref="Simplex"/>.</summary>
    OpenSimplex2,

    /// <summary>Smooth, zero-first-derivative OpenSimplex2.</summary>
    OpenSimplex2S,

    /// <summary>Cellular (Worley) noise (alias for FastNoiseLite's Cellular).</summary>
    Worley,

    /// <summary>Value noise interpolated through a cubic curve.</summary>
    ValueCubic,

    /// <summary>Plain value noise.</summary>
    Value,
}

/// <summary>
/// Domain warp algorithms (FastNoiseLite parameter model).
/// </summary>
public enum NoiseDomainWarpType
{
    /// <summary>OpenSimplex2-based warp.</summary>
    OpenSimplex2,

    /// <summary>Reduced-cost OpenSimplex2 warp.</summary>
    OpenSimplex2Reduced,

    /// <summary>Basic grid-based warp.</summary>
    BasicGrid,
}

/// <summary>
/// Falloff profiles applied to the sampled value as a function of distance from a center
/// (elliptical in x/y). FastNoiseLite has no falloff of its own — this is applied by the
/// wrapper after remap/invert, in 0..1 space.
/// </summary>
public enum FalloffShape
{
    /// <summary>No falloff; the sample value is returned unchanged.</summary>
    None,

    /// <summary>Linear ramp from 1 at the center to 0 at the extent boundary.</summary>
    Linear,

    /// <summary>Smooth (smoothstep) ramp from 1 at the center to 0 at the extent boundary.</summary>
    Smooth,

    /// <summary>Quadratic ramp from 1 at the center to 0 at the extent boundary.</summary>
    Quadratic,

    /// <summary>Circular falloff <c>sqrt(1 - t*t)</c>: 1 at the center, 0 at the extent boundary.</summary>
    Circle,
}
