using System;

namespace Engine.Core.Noise;

/// <summary>
/// Deterministic, seedable noise sampler built over the vendored <see cref="FastNoiseLite"/>.
/// Created via <see cref="Noise.Create"/>; parameters are chained (<c>.WithFbm(...)</c>,
/// <c>.WithDomainWarp(...)</c>, ...) and the sampler is then evaluated per position.
///
/// Callers pass <b>tile coordinates</b> (typically integers). Frequency is interpreted as
/// cycles-per-tile and seed-derived fractional offsets are applied internally, so sampling a
/// lattice-based type such as <see cref="NoiseType.Perlin"/> at exact integer coordinates does
/// not collapse to 0. Identical seed + parameters produce identical values across runs.
/// </summary>
public sealed class NoiseSampler
{
    private readonly FastNoiseLite _noise;
    private FastNoiseLite? _warpNoise;
    private readonly int _seed;
    private readonly float _frequency;
    private readonly float _offsetX;
    private readonly float _offsetY;
    private readonly float _offsetZ;

    private bool _hasRemap;
    private float _remapInMin = -1f;
    private float _remapInMax = 1f;
    private float _remapOutMin = -1f;
    private float _remapOutMax = 1f;
    private bool _invert;
    private FalloffShape _falloffShape = FalloffShape.None;
    private float _falloffCenterX;
    private float _falloffCenterY;
    private float _falloffExtentX;
    private float _falloffExtentY;
    private float _falloffEdge01;

    internal NoiseSampler(NoiseType type, int seed, float frequency)
    {
        _seed = seed;
        _frequency = Noise.ValidateFrequency(frequency);
        _noise = new FastNoiseLite(seed);
        _noise.SetFrequency(_frequency);
        _noise.SetNoiseType(NoiseMapping.ToFastNoise(type));
        NoiseOffsets.Derive(seed, out _offsetX, out _offsetY, out _offsetZ);
    }

    // ------------------------------------------------------------------
    // Chainable parameters
    // ------------------------------------------------------------------

    /// <summary>
    /// Enables first-class FBM fractal combination (FastNoiseLite's FBm type).
    /// </summary>
    public NoiseSampler WithFbm(int octaves, float lacunarity = 2f, float gain = 0.5f, float weightedStrength = 0f)
    {
        _noise.SetFractalType(FastNoiseLite.FractalType.FBm);
        ApplyFractal(_noise, octaves, lacunarity, gain, weightedStrength);
        return this;
    }

    /// <summary>
    /// Enables ridged fractal combination (FastNoiseLite's Ridged type).
    /// </summary>
    public NoiseSampler WithRidged(int octaves, float lacunarity = 2f, float gain = 0.5f, float weightedStrength = 0f)
    {
        _noise.SetFractalType(FastNoiseLite.FractalType.Ridged);
        ApplyFractal(_noise, octaves, lacunarity, gain, weightedStrength);
        return this;
    }

    /// <summary>
    /// Enables ping-pong fractal combination (FastNoiseLite's PingPong type).
    /// </summary>
    public NoiseSampler WithPingPong(int octaves, float lacunarity = 2f, float gain = 0.5f, float weightedStrength = 0f, float pingPongStrength = 2f)
    {
        _noise.SetFractalType(FastNoiseLite.FractalType.PingPong);
        ApplyFractal(_noise, octaves, lacunarity, gain, weightedStrength);
        _noise.SetFractalPingPongStrength(pingPongStrength);
        return this;
    }

    /// <summary>
    /// Enables domain warp applied before sampling. Uses a dedicated warp generator so warp
    /// fractal settings and noise fractal settings (e.g. FBM) do not conflict — this mirrors
    /// FastNoiseLite's documented two-instance pattern.
    /// </summary>
    /// <param name="type">Warp algorithm.</param>
    /// <param name="amplitude">Maximum warp displacement in noise-frequency units.</param>
    /// <param name="octaves">Warp fractal octaves (progressive warp).</param>
    /// <param name="lacunarity">Warp fractal lacunarity.</param>
    /// <param name="gain">Warp fractal gain.</param>
    /// <param name="frequency">Warp frequency; 0 uses the sampler frequency.</param>
    public NoiseSampler WithDomainWarp(
        NoiseDomainWarpType type,
        float amplitude,
        int octaves = 3,
        float lacunarity = 2f,
        float gain = 0.5f,
        float frequency = 0f)
    {
        if (octaves < 1) throw new ArgumentOutOfRangeException(nameof(octaves), "Octaves must be at least 1.");

        var warp = new FastNoiseLite(_seed);
        warp.SetDomainWarpType(NoiseMapping.ToFastNoise(type));
        warp.SetFractalType(FastNoiseLite.FractalType.DomainWarpProgressive);
        warp.SetFractalOctaves(octaves);
        warp.SetFractalLacunarity(lacunarity);
        warp.SetFractalGain(gain);
        warp.SetFrequency(frequency > 0f ? frequency : _frequency);
        warp.SetDomainWarpAmp(amplitude);
        _warpNoise = warp;
        return this;
    }

    /// <summary>
    /// Remaps the raw -1..1 sample range before invert/falloff. Defaults are identity.
    /// </summary>
    public NoiseSampler WithRemap(float inMin, float inMax, float outMin, float outMax)
    {
        if (MathF.Abs(inMax - inMin) < 1e-6f) throw new ArgumentException("Remap input range must not be degenerate.");
        _hasRemap = true;
        _remapInMin = inMin;
        _remapInMax = inMax;
        _remapOutMin = outMin;
        _remapOutMax = outMax;
        return this;
    }

    /// <summary>
    /// Inverts the value: raw <c>-v</c>, 0..1 flavor <c>1 - v</c>.
    /// </summary>
    public NoiseSampler WithInvert()
    {
        _invert = true;
        return this;
    }

    /// <summary>
    /// Applies an elliptical falloff around <paramref name="centerX"/>/<paramref name="centerY"/>,
    /// blending the sample toward <paramref name="edge01"/> at and beyond the extents.
    /// Falloff is 2D (z-independent) so 3D z-slices share the same per-layer edge fade.
    /// </summary>
    public NoiseSampler WithFalloff(FalloffShape shape, float centerX, float centerY, float extentX, float extentY, float edge01 = 0f)
    {
        if (shape != FalloffShape.None && (extentX <= 0f || extentY <= 0f))
            throw new ArgumentOutOfRangeException(nameof(shape), "Falloff extents must be positive when falloff is enabled.");

        _falloffShape = shape;
        _falloffCenterX = centerX;
        _falloffCenterY = centerY;
        _falloffExtentX = extentX;
        _falloffExtentY = extentY;
        _falloffEdge01 = edge01;
        return this;
    }

    // ------------------------------------------------------------------
    // Sampling (raw -1..1)
    // ------------------------------------------------------------------

    /// <summary>Raw FastNoiseLite-native sample in -1..1.</summary>
    public float Sample(float x, float y)
    {
        float v = Raw(x, y);
        if (_hasRemap) v = RemapRaw(v);
        if (_invert) v = -v;
        if (_falloffShape == FalloffShape.None) return v;
        float v01 = Clamp01((v + 1f) * 0.5f);
        return Clamp11(Lerp(_falloffEdge01, v01, FalloffFactor(x, y)) * 2f - 1f);
    }

    /// <summary>Raw FastNoiseLite-native sample in -1..1 (3D, for z-level slices).</summary>
    public float Sample(float x, float y, float z)
    {
        float v = Raw(x, y, z);
        if (_hasRemap) v = RemapRaw(v);
        if (_invert) v = -v;
        if (_falloffShape == FalloffShape.None) return v;
        float v01 = Clamp01((v + 1f) * 0.5f);
        return Clamp11(Lerp(_falloffEdge01, v01, FalloffFactor(x, y)) * 2f - 1f);
    }

    // ------------------------------------------------------------------
    // Sampling (0..1)
    // ------------------------------------------------------------------

    /// <summary>Sample normalized to 0..1 (what tile thresholds want).</summary>
    public float Sample01(float x, float y)
    {
        float v = Raw(x, y);
        if (_hasRemap) v = RemapRaw(v);
        if (_invert) v = -v;
        float v01 = Clamp01((v + 1f) * 0.5f);
        if (_falloffShape != FalloffShape.None) v01 = Clamp01(Lerp(_falloffEdge01, v01, FalloffFactor(x, y)));
        return v01;
    }

    /// <summary>Sample normalized to 0..1 (3D, for z-level slices).</summary>
    public float Sample01(float x, float y, float z)
    {
        float v = Raw(x, y, z);
        if (_hasRemap) v = RemapRaw(v);
        if (_invert) v = -v;
        float v01 = Clamp01((v + 1f) * 0.5f);
        if (_falloffShape != FalloffShape.None) v01 = Clamp01(Lerp(_falloffEdge01, v01, FalloffFactor(x, y)));
        return v01;
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    private float Raw(float x, float y)
    {
        float wx = x + _offsetX;
        float wy = y + _offsetY;
        if (_warpNoise != null) _warpNoise.DomainWarp(ref wx, ref wy);
        return _noise.GetNoise(wx, wy);
    }

    private float Raw(float x, float y, float z)
    {
        float wx = x + _offsetX;
        float wy = y + _offsetY;
        float wz = z + _offsetZ;
        if (_warpNoise != null) _warpNoise.DomainWarp(ref wx, ref wy, ref wz);
        return _noise.GetNoise(wx, wy, wz);
    }

    private static void ApplyFractal(FastNoiseLite target, int octaves, float lacunarity, float gain, float weightedStrength)
    {
        if (octaves < 1) throw new ArgumentOutOfRangeException(nameof(octaves), "Octaves must be at least 1.");
        target.SetFractalOctaves(octaves);
        target.SetFractalLacunarity(lacunarity);
        target.SetFractalGain(gain);
        target.SetFractalWeightedStrength(weightedStrength);
    }

    private float RemapRaw(float v)
    {
        float t = (v - _remapInMin) / (_remapInMax - _remapInMin);
        return _remapOutMin + t * (_remapOutMax - _remapOutMin);
    }

    private float FalloffFactor(float x, float y)
    {
        float dx = (x - _falloffCenterX) / _falloffExtentX;
        float dy = (y - _falloffCenterY) / _falloffExtentY;
        float t = MathF.Sqrt(dx * dx + dy * dy);
        if (t >= 1f) return 0f;
        if (t <= 0f) return 1f;
        return _falloffShape switch
        {
            FalloffShape.Linear => 1f - t,
            FalloffShape.Smooth => SmoothRamp(1f - t),
            FalloffShape.Quadratic => (1f - t) * (1f - t),
            FalloffShape.Circle => MathF.Sqrt(1f - t * t),
            _ => 1f,
        };
    }

    private static float SmoothRamp(float e) => e * e * (3f - 2f * e);

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

    private static float Clamp11(float v) => v < -1f ? -1f : v > 1f ? 1f : v;
}
