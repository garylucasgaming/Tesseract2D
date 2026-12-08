using Engine.Core.Noise;
using Engine.Core.Utilities;
using System;
using System.Collections.Concurrent;
using System.Globalization;

// The class Engine.Core.Noise.Noise shares its name with the namespace, which
// shadows it during simple-name lookup from Engine.Core.Runtime (enclosing
// namespace members beat using directives), so use a distinct alias.
using NoiseFactory = Engine.Core.Noise.Noise;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Per-node fractal mode for the primitive noise source nodes
    /// (<c>noise.perlin</c> etc.). <see cref="None"/> is the plain single-octave
    /// sampler; the others apply the matching chain
    /// (<c>WithFbm</c>/<c>WithRidged</c>/<c>WithPingPong</c>) built from the
    /// node's <c>octaves</c>/<c>lacunarity</c>/<c>gain</c>/
    /// <c>weightedStrength</c>/<c>pingPongStrength</c> properties.
    /// </summary>
    internal enum NoiseFractalKind
    {
        None,
        Fbm,
        Ridged,
        PingPong,
    }

    /// <summary>
    /// Evaluators for the <c>noise.*</c> graph node types, backed by the
    /// Phase 1 <c>Engine.Core.Noise</c> sampler API. Source nodes
    /// (<c>noise.perlin</c> etc.) build a <see cref="NoiseSampler"/> from the
    /// node properties and sample it at the input coordinates through the
    /// instance path; modifier nodes are pure value transforms.
    ///
    /// Every evaluator is a pure function of node properties and resolved
    /// inputs, so a graph evaluation is deterministic by construction: same
    /// seed + parameters produce identical values across runs and platforms.
    /// Registered like every other consumer set via <see cref="RegisterInto"/>
    /// — no engine-to-editor coupling.
    ///
    /// Per-position sampling: <see cref="NoiseGraphSampler"/> re-evaluates
    /// this subgraph for every world position, so source samplers are
    /// memoized through <see cref="NoiseSamplerCache"/> instead of being
    /// rebuilt on every <see cref="INodeEvaluator.Evaluate"/> call.
    /// </summary>
    public static class NoiseNodeEvaluators
    {
        public const string PerlinType = "noise.perlin";

        public const string SimplexType = "noise.simplex";

        public const string ValueType = "noise.value";

        public const string WorleyType = "noise.worley";

        public const string WhiteType = "noise.white";

        public const string FbmType = "noise.fbm";

        public const string WarpType = "noise.warp";

        public const string RemapType = "noise.remap";

        public const string InvertType = "noise.invert";

        public const string FalloffType = "noise.falloff";

        public const string CurveType = "noise.curve";

        public static void RegisterInto(NodeEvaluatorRegistry registry)
        {
            registry.Register(new NoiseSourceEvaluator(PerlinType, NoiseType.Perlin));
            registry.Register(new NoiseSourceEvaluator(SimplexType, NoiseType.Simplex));
            registry.Register(new NoiseSourceEvaluator(ValueType, NoiseType.Value));
            registry.Register(new NoiseSourceEvaluator(WorleyType, NoiseType.Worley));
            registry.Register(new WhiteNoiseEvaluator());
            registry.Register(new FbmEvaluator());
            registry.Register(new WarpEvaluator());
            registry.Register(new RemapEvaluator());
            registry.Register(new InvertEvaluator());
            registry.Register(new FalloffEvaluator());
            registry.Register(new CurveEvaluator());
        }

        /// <summary>
        /// One evaluator per primitive noise type: properties seed/frequency
        /// build the sampler, the optional z input selects the 3D overload for
        /// z-level slices, and the normalized property switches the output
        /// flavor between raw -1..1 and 0..1.
        /// </summary>
        private sealed class NoiseSourceEvaluator : INodeEvaluator
        {
            private readonly string _nodeType;
            private readonly NoiseType _noiseType;

            public NoiseSourceEvaluator(string nodeType, NoiseType noiseType)
            {
                _nodeType = nodeType;
                _noiseType = noiseType;
            }

            public string NodeType => _nodeType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var x = NodePortValues.AsFloat(context.Inputs, "x", 0f);
                var y = NodePortValues.AsFloat(context.Inputs, "y", 0f);
                var z = NodePortValues.AsFloatOrNull(context.Inputs, "z");
                var seed = context.GetProperty("seed", 0);
                var frequency = SanitizeFrequency(context.GetProperty("frequency", 0.05f));
                var normalized = context.GetProperty("normalized", false);
                var amplitude = context.GetProperty("amplitude", 1f);

                // Per-node fractal: octaves/lacunarity/gain can live directly on
                // the source node (fractal: none|fbm|ridged|pingpong) instead of
                // requiring a separate noise.fbm node. 'none' keeps the plain
                // sampler exactly as before.
                var fractal = ParseFractal(context.GetProperty("fractal", "none"));
                var sampler = fractal == NoiseFractalKind.None
                    ? NoiseSamplerCache.GetSource(_noiseType, seed, frequency)
                    : NoiseSamplerCache.GetSourceFractal(
                        _noiseType,
                        seed,
                        frequency,
                        fractal,
                        Math.Max(1, context.GetProperty("octaves", 5)),
                        context.GetProperty("lacunarity", 2f),
                        context.GetProperty("gain", 0.5f),
                        context.GetProperty("weightedStrength", 0f),
                        context.GetProperty("pingPongStrength", 2f));
                context.Outputs["value"] = SampleFlavored(sampler, x, y, z, normalized, amplitude);
            }
        }

        /// <summary>
        /// FBM fractal combination over a selectable underlying noise type —
        /// the same first-class <c>.WithFbm</c> chain the sampler API exposes.
        /// </summary>
        private sealed class FbmEvaluator : INodeEvaluator
        {
            public string NodeType => FbmType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var x = NodePortValues.AsFloat(context.Inputs, "x", 0f);
                var y = NodePortValues.AsFloat(context.Inputs, "y", 0f);
                var z = NodePortValues.AsFloatOrNull(context.Inputs, "z");
                var seed = context.GetProperty("seed", 0);
                var frequency = SanitizeFrequency(context.GetProperty("frequency", 0.05f));
                var sourceType = ParseNoiseType(context.GetProperty("type", "perlin"), NoiseType.Perlin);
                var octaves = Math.Max(1, context.GetProperty("octaves", 5));
                var lacunarity = context.GetProperty("lacunarity", 2f);
                var gain = context.GetProperty("gain", 0.5f);
                var weightedStrength = context.GetProperty("weightedStrength", 0f);
                var normalized = context.GetProperty("normalized", false);
                var amplitude = context.GetProperty("amplitude", 1f);

                var sampler = NoiseSamplerCache.GetFbm(sourceType, seed, frequency, octaves, lacunarity, gain, weightedStrength);
                context.Outputs["value"] = SampleFlavored(sampler, x, y, z, normalized, amplitude);
            }
        }

        /// <summary>
        /// Domain-warped noise: the sampler applies the warp to the input
        /// coordinates before sampling, mirroring FastNoiseLite's two-instance
        /// parameter model via <c>.WithDomainWarp</c>.
        /// </summary>
        private sealed class WarpEvaluator : INodeEvaluator
        {
            public string NodeType => WarpType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var x = NodePortValues.AsFloat(context.Inputs, "x", 0f);
                var y = NodePortValues.AsFloat(context.Inputs, "y", 0f);
                var z = NodePortValues.AsFloatOrNull(context.Inputs, "z");
                var seed = context.GetProperty("seed", 0);
                var frequency = SanitizeFrequency(context.GetProperty("frequency", 0.05f));
                var sourceType = ParseNoiseType(context.GetProperty("type", "perlin"), NoiseType.Perlin);
                var warpType = ParseEnum(
                    context.GetProperty("warpType", "opensimplex2"),
                    NoiseDomainWarpType.OpenSimplex2);
                var amplitude = context.GetProperty("amplitude", 1f);
                var warpOctaves = Math.Max(1, context.GetProperty("warpOctaves", 3));
                var warpLacunarity = context.GetProperty("warpLacunarity", 2f);
                var warpGain = context.GetProperty("warpGain", 0.5f);
                var normalized = context.GetProperty("normalized", false);

                var sampler = NoiseSamplerCache.GetWarp(
                    sourceType, seed, frequency, warpType, amplitude, warpOctaves, warpLacunarity, warpGain);
                // noise.warp has no output-amplitude property (its 'amplitude'
                // is the warp displacement), so the flavor transform uses 1.
                context.Outputs["value"] = SampleFlavored(sampler, x, y, z, normalized, 1f);
            }
        }

        /// <summary>
        /// FastNoiseLite 1.1.1 ships no white noise type, so white noise is
        /// implemented here as a deterministic integer cell hash (see
        /// <see cref="WhiteSample"/>) with the same property surface as the
        /// other source nodes. Internal so the <see cref="NoiseGraphSampler"/>
        /// fast path can hash identically without duplicating the mixing.
        /// </summary>
        internal sealed class WhiteNoiseEvaluator : INodeEvaluator
        {
            public string NodeType => WhiteType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var x = NodePortValues.AsFloat(context.Inputs, "x", 0f);
                var y = NodePortValues.AsFloat(context.Inputs, "y", 0f);
                var z = NodePortValues.AsFloatOrNull(context.Inputs, "z");
                var seed = context.GetProperty("seed", 0);
                var normalized = context.GetProperty("normalized", false);
                var amplitude = context.GetProperty("amplitude", 1f);

                var value = WhiteSample(seed, x, y, z) * amplitude;
                context.Outputs["value"] = normalized ? value * 0.5f + 0.5f : value;
            }

            /// <summary>
            /// Deterministic white noise: the floor of each coordinate picks an
            /// integer cell and the seed salts a pure-integer hash (same mixing
            /// constants as the engine's seed offsets). Identical inputs give
            /// identical values across runs and platforms; the output spans
            /// raw -1..1.
            /// </summary>
            internal static float WhiteSample(int seed, float x, float y, float? z)
            {
                var ix = (int)MathF.Floor(x);
                var iy = (int)MathF.Floor(y);
                var iz = z is null ? 0 : (int)MathF.Floor(z.Value);

                unchecked
                {
                    uint h = (uint)seed;
                    h = Mix(h ^ ((uint)ix * 0x9E3779B1u));
                    h = Mix(h ^ ((uint)iy * 0x85EBCA6Bu));
                    h = Mix(h ^ ((uint)iz * 0xC2B2AE35u));
                    return h / (float)uint.MaxValue * 2f - 1f;
                }
            }

            private static uint Mix(uint h)
            {
                unchecked
                {
                    h ^= h >> 16;
                    h *= 0x85EBCA6Bu;
                    h ^= h >> 13;
                    h *= 0xC2B2AE35u;
                    h ^= h >> 16;
                    return h;
                }
            }
        }

        /// <summary>Range remap over the input value; a degenerate input range clamps to outMin.</summary>
        private sealed class RemapEvaluator : INodeEvaluator
        {
            public string NodeType => RemapType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var value = NodePortValues.AsFloat(context.Inputs, "value", 0f);
                var inMin = context.GetProperty("inMin", -1f);
                var inMax = context.GetProperty("inMax", 1f);
                var outMin = context.GetProperty("outMin", 0f);
                var outMax = context.GetProperty("outMax", 1f);

                var span = inMax - inMin;
                var output = MathF.Abs(span) < 1e-6f
                    ? outMin
                    : outMin + (value - inMin) / span * (outMax - outMin);
                context.Outputs["value"] = output;
            }
        }

        /// <summary>Negates the input value (raw -1..1 samples invert directly).</summary>
        private sealed class InvertEvaluator : INodeEvaluator
        {
            public string NodeType => InvertType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var value = NodePortValues.AsFloat(context.Inputs, "value", 0f);
                context.Outputs["value"] = -value;
            }
        }

        /// <summary>
        /// Blends the input value toward the edge value by distance from a
        /// center, with the same elliptical shape math the sampler's falloff
        /// uses — mirrors <c>NoiseSampler.FalloffFactor</c>.
        /// </summary>
        private sealed class FalloffEvaluator : INodeEvaluator
        {
            public string NodeType => FalloffType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var value = NodePortValues.AsFloat(context.Inputs, "value", 0f);
                var x = NodePortValues.AsFloat(context.Inputs, "x", 0f);
                var y = NodePortValues.AsFloat(context.Inputs, "y", 0f);
                var shape = ParseEnum(context.GetProperty("shape", "linear"), FalloffShape.Linear);
                var centerX = context.GetProperty("centerX", 0f);
                var centerY = context.GetProperty("centerY", 0f);
                var extentX = context.GetProperty("extentX", 64f);
                var extentY = context.GetProperty("extentY", 64f);
                var edge = context.GetProperty("edge", 0f);

                var factor = shape == FalloffShape.None
                    ? 1f
                    : FalloffFactor(shape, x, y, centerX, centerY, extentX, extentY);
                context.Outputs["value"] = edge + (value - edge) * factor;
            }

            private static float FalloffFactor(
                FalloffShape shape, float x, float y, float centerX, float centerY, float extentX, float extentY)
            {
                if (extentX <= 0f || extentY <= 0f)
                    return 1f;

                var dx = (x - centerX) / extentX;
                var dy = (y - centerY) / extentY;
                var t = MathF.Sqrt(dx * dx + dy * dy);
                if (t >= 1f)
                    return 0f;
                if (t <= 0f)
                    return 1f;

                return shape switch
                {
                    FalloffShape.Linear => 1f - t,
                    FalloffShape.Smooth => (1f - t) * (1f - t) * (3f - 2f * (1f - t)),
                    FalloffShape.Quadratic => (1f - t) * (1f - t),
                    FalloffShape.Circle => MathF.Sqrt(1f - t * t),
                    _ => 1f,
                };
            }
        }

        /// <summary>
        /// Evaluates a <c>.curve</c> asset at the input value so a curve can
        /// transfer the noise signal. Follows the CurveComponent asset-key
        /// pattern: a missing or empty key passes the input through instead of
        /// failing the evaluation.
        /// </summary>
        private sealed class CurveEvaluator : INodeEvaluator
        {
            public string NodeType => CurveType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var value = NodePortValues.AsFloat(context.Inputs, "value", 0f);
                var assetKey = context.GetProperty("curve", string.Empty);

                var curve = Curve.TryLoad(assetKey, context.EngineContext);
                context.Outputs["value"] = curve is null ? value : curve.Evaluate(value);
            }
        }

        /// <summary>
        /// Frequency must be positive (cycles per tile); an unset or zero value
        /// falls back to the default instead of throwing mid-evaluation.
        /// Internal: the <see cref="NoiseGraphSampler"/> fast path must coerce
        /// properties with exactly these semantics.
        /// </summary>
        internal static float SanitizeFrequency(float frequency) => frequency > 0f ? frequency : 0.05f;

        internal static NoiseType ParseNoiseType(string text, NoiseType fallback)
            => ParseEnum(text, fallback);

        /// <summary>
        /// Shared output transform for the sampler-producing evaluators
        /// (source, fbm, warp): scales the raw FastNoiseLite sample by the
        /// node's <c>amplitude</c>, then applies the flavor — raw -1..1, or
        /// clamped 0..1 when <c>normalized</c> is on. Amplitude 1 (the
        /// default) is bit-identical to sampling without it, and this formula
        /// matches <see cref="NoiseSampler.Sample01(float, float)"/> exactly
        /// so the graph path and the sampler API cannot drift.
        /// </summary>
        internal static float SampleFlavored(NoiseSampler sampler, float x, float y, float? z, bool normalized, float amplitude)
        {
            var raw = (z is null ? sampler.Sample(x, y) : sampler.Sample(x, y, z.Value)) * amplitude;
            return normalized ? Clamp01((raw + 1f) * 0.5f) : raw;
        }

        internal static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

        /// <summary>
        /// Parses the source nodes' <c>fractal</c> property. There is no
        /// FractalType wrapper enum — the sampler chains
        /// <c>WithFbm</c>/<c>WithRidged</c>/<c>WithPingPong</c> instead — so the
        /// mapping is a plain switch. Unknown values fall back to a plain
        /// sampler (matching <see cref="ParseEnum{T}"/>'s warn-and-fallback).
        /// </summary>
        internal static NoiseFractalKind ParseFractal(string text)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "":
                case "none":
                    return NoiseFractalKind.None;
                case "fbm":
                    return NoiseFractalKind.Fbm;
                case "ridged":
                    return NoiseFractalKind.Ridged;
                case "pingpong":
                    return NoiseFractalKind.PingPong;
                default:
                    WarnOnce.Warn($"fractal|{text}", $"[NodeGraph] Unrecognized fractal '{text}'; using 'none'.");
                    return NoiseFractalKind.None;
            }
        }

        internal static T ParseEnum<T>(string text, T fallback) where T : struct, Enum
        {
            if (Enum.TryParse<T>(text, ignoreCase: true, out var parsed))
                return parsed;

            WarnOnce.Warn($"enum|{typeof(T).Name}|{text}", $"[NodeGraph] Unrecognized value '{text}' for property; using '{fallback}'.");
            return fallback;
        }
    }

    /// <summary>
    /// Memoizes the <see cref="NoiseSampler"/> instances the noise evaluators
    /// build per Evaluate call. Without it, <see cref="NoiseGraphSampler"/>'s
    /// per-position graph evaluation would reconstruct a FastNoiseLite
    /// generator for every source node at every world position. Samplers are
    /// stateless under sampling (<c>Sample</c>/<c>DomainWarp</c> mutate only
    /// the local coordinate copies), so sharing an instance preserves the
    /// determinism contract: same parameters → same values, every call and
    /// every run. The cache is bounded by the distinct parameter sets the
    /// loaded graphs actually use.
    /// </summary>
    internal static class NoiseSamplerCache
    {
        private static readonly ConcurrentDictionary<(NoiseType Type, int Seed, float Frequency), NoiseSampler> Source = new();

        private static readonly ConcurrentDictionary<
            (NoiseType Type, int Seed, float Frequency, NoiseFractalKind Fractal, int Octaves,
             float Lacunarity, float Gain, float WeightedStrength, float PingPongStrength), NoiseSampler> SourceFractal = new();

        private static readonly ConcurrentDictionary<
            (NoiseType Type, int Seed, float Frequency, int Octaves, float Lacunarity, float Gain, float WeightedStrength),
            NoiseSampler> Fbm = new();

        private static readonly ConcurrentDictionary<
            (NoiseType Type, int Seed, float Frequency, NoiseDomainWarpType WarpType, float Amplitude, int WarpOctaves, float WarpLacunarity, float WarpGain),
            NoiseSampler> Warp = new();

        public static NoiseSampler GetSource(NoiseType type, int seed, float frequency) =>
            Source.GetOrAdd(
                (type, seed, frequency),
                static key => NoiseFactory.Create(key.Type, key.Seed, key.Frequency));

        /// <summary>
        /// Source sampler with a per-node fractal chain applied
        /// (<see cref="NoiseFractalKind"/>). Separate cache entry from
        /// <see cref="GetSource"/> so plain sources keep the compact key.
        /// </summary>
        public static NoiseSampler GetSourceFractal(
            NoiseType type,
            int seed,
            float frequency,
            NoiseFractalKind fractal,
            int octaves,
            float lacunarity,
            float gain,
            float weightedStrength,
            float pingPongStrength) =>
            SourceFractal.GetOrAdd(
                (type, seed, frequency, fractal, octaves, lacunarity, gain, weightedStrength, pingPongStrength),
                static key => key.Fractal switch
                {
                    NoiseFractalKind.Fbm => NoiseFactory
                        .Create(key.Type, key.Seed, key.Frequency)
                        .WithFbm(key.Octaves, key.Lacunarity, key.Gain, key.WeightedStrength),
                    NoiseFractalKind.Ridged => NoiseFactory
                        .Create(key.Type, key.Seed, key.Frequency)
                        .WithRidged(key.Octaves, key.Lacunarity, key.Gain, key.WeightedStrength),
                    _ => NoiseFactory
                        .Create(key.Type, key.Seed, key.Frequency)
                        .WithPingPong(key.Octaves, key.Lacunarity, key.Gain, key.WeightedStrength, key.PingPongStrength),
                });

        public static NoiseSampler GetFbm(
            NoiseType type, int seed, float frequency, int octaves, float lacunarity, float gain, float weightedStrength) =>
            Fbm.GetOrAdd(
                (type, seed, frequency, octaves, lacunarity, gain, weightedStrength),
                static key => NoiseFactory
                    .Create(key.Type, key.Seed, key.Frequency)
                    .WithFbm(key.Octaves, key.Lacunarity, key.Gain, key.WeightedStrength));

        public static NoiseSampler GetWarp(
            NoiseType type, int seed, float frequency, NoiseDomainWarpType warpType, float amplitude,
            int warpOctaves, float warpLacunarity, float warpGain) =>
            Warp.GetOrAdd(
                (type, seed, frequency, warpType, amplitude, warpOctaves, warpLacunarity, warpGain),
                static key => NoiseFactory
                    .Create(key.Type, key.Seed, key.Frequency)
                    .WithDomainWarp(key.WarpType, key.Amplitude, key.WarpOctaves, key.WarpLacunarity, key.WarpGain));
    }
}
