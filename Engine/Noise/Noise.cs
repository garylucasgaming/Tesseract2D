using System;
using System.Collections.Concurrent;

namespace Engine.Core.Noise;

/// <summary>
/// Entry point for the engine noise API.
///
/// Rule of thumb: use <see cref="Get(NoiseType, float, float, int, float)"/> /
/// <see cref="Get01(NoiseType, float, float, int, float)"/> for one-off or component code, and
/// <see cref="Create(NoiseType, int, float)"/> samplers for hot loops and the .noise graph
/// runtime. Both paths are deterministic: same seed + parameters → identical values.
/// </summary>
public static class Noise
{
    /// <summary>
    /// Creates a reusable sampler. Callers pass tile coordinates; frequency is cycles-per-tile.
    /// Chain <c>WithFbm</c>/<c>WithDomainWarp</c>/<c>WithRemap</c>/<c>WithInvert</c>/
    /// <c>WithFalloff</c> for first-class parameters, then call <c>Sample</c>/<c>Sample01</c>.
    /// </summary>
    public static NoiseSampler Create(NoiseType type, int seed = 0, float frequency = 0.01f)
        => new NoiseSampler(type, seed, frequency);

    /// <summary>
    /// One-off raw sample in -1..1 using a pooled generator. Thread-safe; no hidden global
    /// state affects the result (every parameter is set per call).
    /// </summary>
    public static float Get(NoiseType type, float x, float y, int seed = 0, float frequency = 0.01f)
    {
        float checkedFrequency = ValidateFrequency(frequency);
        NoiseOffsets.Derive(seed, out float offsetX, out float offsetY, out _);
        var fastNoiseType = NoiseMapping.ToFastNoise(type);
        var configure = new Action<FastNoiseLite>(fnl =>
        {
            fnl.SetSeed(seed);
            fnl.SetFrequency(checkedFrequency);
            fnl.SetNoiseType(fastNoiseType);
            fnl.SetFractalType(FastNoiseLite.FractalType.None);
        });
        return NoiseGeneratorPool.Use(fnl => fnl.GetNoise(x + offsetX, y + offsetY), configure);
    }

    /// <summary>
    /// One-off raw sample in -1..1 (3D, for z-level slices) using a pooled generator.
    /// </summary>
    public static float Get(NoiseType type, float x, float y, float z, int seed = 0, float frequency = 0.01f)
    {
        float checkedFrequency = ValidateFrequency(frequency);
        NoiseOffsets.Derive(seed, out float offsetX, out float offsetY, out float offsetZ);
        var fastNoiseType = NoiseMapping.ToFastNoise(type);
        var configure = new Action<FastNoiseLite>(fnl =>
        {
            fnl.SetSeed(seed);
            fnl.SetFrequency(checkedFrequency);
            fnl.SetNoiseType(fastNoiseType);
            fnl.SetFractalType(FastNoiseLite.FractalType.None);
        });
        return NoiseGeneratorPool.Use(fnl => fnl.GetNoise(x + offsetX, y + offsetY, z + offsetZ), configure);
    }

    /// <summary>
    /// One-off sample normalized to 0..1 using a pooled generator.
    /// </summary>
    public static float Get01(NoiseType type, float x, float y, int seed = 0, float frequency = 0.01f)
        => (Get(type, x, y, seed, frequency) + 1f) * 0.5f;

    /// <summary>
    /// One-off sample normalized to 0..1 (3D, for z-level slices) using a pooled generator.
    /// </summary>
    public static float Get01(NoiseType type, float x, float y, float z, int seed = 0, float frequency = 0.01f)
        => (Get(type, x, y, z, seed, frequency) + 1f) * 0.5f;

    internal static float ValidateFrequency(float frequency)
    {
        if (frequency <= 0f)
            throw new ArgumentOutOfRangeException(nameof(frequency), "Frequency must be positive (cycles per tile).");
        return frequency;
    }
}

/// <summary>
/// Internal thread-safe pool of <see cref="FastNoiseLite"/> generators for the static one-off
/// path. Instances are fully reconfigured on every use, so results depend only on the call's
/// parameters — the pool adds no hidden global mutable state.
/// </summary>
internal static class NoiseGeneratorPool
{
    private static readonly ConcurrentBag<FastNoiseLite> Pool = new();

    public static float Use(Func<FastNoiseLite, float> sample, Action<FastNoiseLite> configure)
    {
        if (!Pool.TryTake(out FastNoiseLite? fnl) || fnl is null)
            fnl = new FastNoiseLite();
        try
        {
            configure(fnl);
            return sample(fnl);
        }
        finally
        {
            Pool.Add(fnl);
        }
    }
}

/// <summary>
/// Seed-derived fractional coordinate offsets applied internally so callers can pass integer
/// tile coordinates without lattice-anchored types (e.g. Perlin) collapsing to 0 at exact
/// lattice points. Pure integer math → identical across runs and platforms.
/// </summary>
internal static class NoiseOffsets
{
    public static void Derive(int seed, out float x, out float y, out float z)
    {
        x = Offset(Hash(seed, unchecked((int)0x51ED270B)));
        y = Offset(Hash(seed, unchecked((int)0x2545F491)));
        z = Offset(Hash(seed, unchecked((int)0x9E3779B9)));
    }

    private static int Hash(int seed, int salt)
    {
        unchecked
        {
            uint h = (uint)seed ^ ((uint)salt * 0x9E3779B1u);
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return (int)h;
        }
    }

    private static float Offset(int h)
    {
        // Integer part in 0..8191 plus a half-step fraction in 1/512..1: never an exact integer,
        // magnitude keeps float precision well within range for typical tile coordinates.
        int integerPart = h & 0x1FFF;
        float fraction = (((h >> 13) & 0xFF) + 0.5f) / 256f;
        return integerPart + fraction;
    }
}

/// <summary>
/// Maps wrapper enums onto the vendored FastNoiseLite enums.
/// </summary>
internal static class NoiseMapping
{
    public static FastNoiseLite.NoiseType ToFastNoise(NoiseType type) => type switch
    {
        NoiseType.Perlin => FastNoiseLite.NoiseType.Perlin,
        NoiseType.Simplex => FastNoiseLite.NoiseType.OpenSimplex2,
        NoiseType.OpenSimplex2 => FastNoiseLite.NoiseType.OpenSimplex2,
        NoiseType.OpenSimplex2S => FastNoiseLite.NoiseType.OpenSimplex2S,
        NoiseType.Worley => FastNoiseLite.NoiseType.Cellular,
        NoiseType.ValueCubic => FastNoiseLite.NoiseType.ValueCubic,
        NoiseType.Value => FastNoiseLite.NoiseType.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown noise type."),
    };

    public static FastNoiseLite.DomainWarpType ToFastNoise(NoiseDomainWarpType type) => type switch
    {
        NoiseDomainWarpType.OpenSimplex2 => FastNoiseLite.DomainWarpType.OpenSimplex2,
        NoiseDomainWarpType.OpenSimplex2Reduced => FastNoiseLite.DomainWarpType.OpenSimplex2Reduced,
        NoiseDomainWarpType.BasicGrid => FastNoiseLite.DomainWarpType.BasicGrid,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown domain warp type."),
    };
}
