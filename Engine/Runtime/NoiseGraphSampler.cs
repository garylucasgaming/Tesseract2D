using Engine.Core.Noise;
using Engine.Core.Utilities;
using System;
using System.Globalization;
using System.Linq;
using NoiseFactory = Engine.Core.Noise.Noise;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Runtime sampler over a loaded <c>.noise</c> graph — the Phase 5 bridge
    /// that lets gameplay/world-gen code treat a node graph like a primitive
    /// <see cref="NoiseSampler"/>, with the same hot-loop shape:
    /// <c>map[x, y, z] = sampler.Sample01(x, y, z)</c>.
    ///
    /// Compiled once per instance (the constructor validates the one-root
    /// output contract and decides the evaluation strategy):
    /// <list type="bullet">
    /// <item><b>Fast path</b> — when the root output node is a primitive noise
    /// source (<c>noise.perlin/simplex/value/worley/fbm/warp/white</c>) whose
    /// x/y inputs (and, for 3D sampling, its z input) hang unconnected, the
    /// compiled sampler <i>is</i> a direct <see cref="NoiseSampler"/> (white
    /// noise uses the shared cell hash). Per position there is no graph walk
    /// at all, and the sampler is memoized via <see cref="NoiseSamplerCache"/>
    /// so repeated compilations reuse the same generator.</item>
    /// <item><b>Graph path</b> — otherwise each call evaluates the root's
    /// upstream subgraph through <see cref="GraphEvaluator.EvaluateNode"/> with
    /// the requested coordinates injected into every unconnected x/y/z input
    /// (the same pattern the Phase 4 preview uses). Per-position work is the
    /// walk itself; the source evaluators rebuild no generators because of the
    /// shared <see cref="NoiseSamplerCache"/>.</item>
    /// </list>
    ///
    /// Flavor semantics follow the graph's authoring: <see cref="Sample"/>
    /// returns the value the root node authors (its <c>normalized</c> property
    /// decides raw -1..1 vs 0..1), while <see cref="Sample01"/> guarantees a
    /// 0..1 result — a root authored as raw -1..1 is normalized on the way out,
    /// an already-normalized root passes through unchanged.
    ///
    /// Determinism: every path is a pure function of (graph content, seed
    /// parameters, coordinates). Cached samplers are immutable under sampling,
    /// so identical inputs produce identical values across calls, runs and
    /// threads.
    /// </summary>
    public sealed class NoiseGraphSampler
    {
        private readonly NodeGraph _graph;
        private readonly GraphNode _root;
        private readonly IEngineContext? _context;

        private readonly bool _fastPath;
        private readonly bool _fastPath3D;
        private readonly bool _rootNormalized;
        private readonly float _amplitude;
        private readonly bool _whiteRoot;
        private readonly int _whiteSeed;
        private readonly NoiseSampler? _sampler;

        /// <summary>
        /// Compiles the sampler from an already-loaded graph. Throws when the
        /// graph breaks the one-root-output contract; callers that must not
        /// break gameplay (components) should catch and fall back, mirroring
        /// the forgiving <see cref="NoiseGraph.TryLoad"/> semantics.
        /// </summary>
        public NoiseGraphSampler(NodeGraph graph, IEngineContext? context = null)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _context = context;
            _root = NoiseGraph.ValidateRootOutput(graph, graph.Name);

            _rootNormalized = ReadProperty(_root, "normalized", false);
            _amplitude = ReadProperty(_root, "amplitude", 1f);

            if (!TryCompilePrimitiveRoot(out var sampler, out var whiteSeed, out var hasOpenZ))
                return;

            _fastPath = true;
            _fastPath3D = hasOpenZ;
            _whiteRoot = sampler is null;
            _whiteSeed = whiteSeed;
            _sampler = sampler;
        }

        /// <summary>Raw flavor: returns the value the graph's root node authors (raw -1..1 unless the root sets <c>normalized</c>).</summary>
        public float Sample(float x, float y) => SampleCore(x, y, null);

        /// <summary>Raw flavor (3D, for z-level slices).</summary>
        public float Sample(float x, float y, float z) => SampleCore(x, y, z);

        /// <summary>Sample normalized to 0..1 (what tile thresholds want).</summary>
        public float Sample01(float x, float y) => SampleCore(x, y, null, want01: true);

        /// <summary>Sample normalized to 0..1 (3D, for z-level slices).</summary>
        public float Sample01(float x, float y, float z) => SampleCore(x, y, z, want01: true);

        private float SampleCore(float x, float y, float? z, bool want01 = false)
        {
            if (_fastPath && (z is null || _fastPath3D))
                return FastSample(x, y, z, want01);

            return EvaluateGraph(x, y, z, want01);
        }

        // ------------------------------------------------------------------
        // Fast path: primitive source roots
        // ------------------------------------------------------------------

        private float FastSample(float x, float y, float? z, bool want01)
        {
            if (_whiteRoot)
            {
                // Same op order as WhiteNoiseEvaluator.Evaluate so the fast and
                // graph paths stay bit-identical (amplitude before flavor).
                var hash = NoiseNodeEvaluators.WhiteNoiseEvaluator.WhiteSample(_whiteSeed, x, y, z) * _amplitude;
                var value = _rootNormalized ? hash * 0.5f + 0.5f : hash;
                return want01 && !_rootNormalized ? Clamp01((value + 1f) * 0.5f) : value;
            }

            var sampler = _sampler!;
            var raw = (z is null ? sampler.Sample(x, y) : sampler.Sample(x, y, z.Value)) * _amplitude;
            var authored = _rootNormalized ? Clamp01((raw + 1f) * 0.5f) : raw;
            return want01 && !_rootNormalized ? Clamp01((authored + 1f) * 0.5f) : authored;
        }

        /// <summary>
        /// Fast-path gate: the root must be a primitive noise source whose
        /// coordinate inputs hang unconnected. Requires existing, unconnected
        /// x and y ports (a missing port would pin the source at (0,0) no
        /// matter what coordinates the caller passes); an unconnected z port
        /// enables the 3D overload, a connected one defeats the fast path.
        /// Property mapping mirrors <c>NoiseSourceEvaluator</c>,
        /// <c>FbmEvaluator</c> and <c>WarpEvaluator</c> — property names and
        /// coercion helpers are shared so the two paths cannot drift.
        /// </summary>
        private bool TryCompilePrimitiveRoot(out NoiseSampler? sampler, out int whiteSeed, out bool hasOpenZ)
        {
            sampler = null;
            whiteSeed = 0;
            hasOpenZ = false;

            if (!IsOpenCoordinateInput("x") || !IsOpenCoordinateInput("y"))
                return false;

            var zPort = FindInputPort("z");
            if (zPort is null)
            {
                // No z port: the graph can only ever sample 2D, so the fast
                // path serves the 2D overloads and 3D calls fall through to
                // the graph path (which samples 2D the same way).
                hasOpenZ = false;
            }
            else if (HasIncomingEdge("z"))
            {
                return false;
            }
            else
            {
                hasOpenZ = true;
            }

            var seed = ReadProperty(_root, "seed", 0);
            var frequency = NoiseNodeEvaluators.SanitizeFrequency(ReadProperty(_root, "frequency", 0.05f));
            var typeId = _root.TypeId;

            if (string.Equals(typeId, NoiseNodeEvaluators.PerlinType, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(typeId, NoiseNodeEvaluators.SimplexType, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(typeId, NoiseNodeEvaluators.ValueType, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(typeId, NoiseNodeEvaluators.WorleyType, StringComparison.OrdinalIgnoreCase))
            {
                var noiseType = string.Equals(typeId, NoiseNodeEvaluators.PerlinType, StringComparison.OrdinalIgnoreCase) ? NoiseType.Perlin
                    : string.Equals(typeId, NoiseNodeEvaluators.SimplexType, StringComparison.OrdinalIgnoreCase) ? NoiseType.Simplex
                    : string.Equals(typeId, NoiseNodeEvaluators.ValueType, StringComparison.OrdinalIgnoreCase) ? NoiseType.Value
                    : NoiseType.Worley;
                // Per-node fractal: route through the same cache the evaluator
                // uses, with the same property names/defaults, so the fast path
                // and the graph path cannot drift.
                var fractal = NoiseNodeEvaluators.ParseFractal(ReadProperty(_root, "fractal", "none"));
                sampler = fractal == NoiseFractalKind.None
                    ? NoiseSamplerCache.GetSource(noiseType, seed, frequency)
                    : NoiseSamplerCache.GetSourceFractal(
                        noiseType,
                        seed,
                        frequency,
                        fractal,
                        Math.Max(1, ReadProperty(_root, "octaves", 5)),
                        ReadProperty(_root, "lacunarity", 2f),
                        ReadProperty(_root, "gain", 0.5f),
                        ReadProperty(_root, "weightedStrength", 0f),
                        ReadProperty(_root, "pingPongStrength", 2f));
                return true;
            }

            if (string.Equals(typeId, NoiseNodeEvaluators.FbmType, StringComparison.OrdinalIgnoreCase))
            {
                var sourceType = NoiseNodeEvaluators.ParseNoiseType(ReadProperty(_root, "type", "perlin"), NoiseType.Perlin);
                sampler = NoiseSamplerCache.GetFbm(
                    sourceType,
                    seed,
                    frequency,
                    Math.Max(1, ReadProperty(_root, "octaves", 5)),
                    ReadProperty(_root, "lacunarity", 2f),
                    ReadProperty(_root, "gain", 0.5f),
                    ReadProperty(_root, "weightedStrength", 0f));
                return true;
            }

            if (string.Equals(typeId, NoiseNodeEvaluators.WarpType, StringComparison.OrdinalIgnoreCase))
            {
                var sourceType = NoiseNodeEvaluators.ParseNoiseType(ReadProperty(_root, "type", "perlin"), NoiseType.Perlin);
                var warpType = NoiseNodeEvaluators.ParseEnum(
                    ReadProperty(_root, "warpType", "opensimplex2"), NoiseDomainWarpType.OpenSimplex2);
                sampler = NoiseSamplerCache.GetWarp(
                    sourceType,
                    seed,
                    frequency,
                    warpType,
                    ReadProperty(_root, "amplitude", 1f),
                    Math.Max(1, ReadProperty(_root, "warpOctaves", 3)),
                    ReadProperty(_root, "warpLacunarity", 2f),
                    ReadProperty(_root, "warpGain", 0.5f));
                return true;
            }

            if (string.Equals(typeId, NoiseNodeEvaluators.WhiteType, StringComparison.OrdinalIgnoreCase))
            {
                // No sampler object: white noise is the shared integer cell
                // hash (stateless, no construction cost to memoize).
                whiteSeed = seed;
                return true;
            }

            return false;
        }

        private bool IsOpenCoordinateInput(string portId)
        {
            var port = FindInputPort(portId);
            return port is not null && !HasIncomingEdge(portId);
        }

        private NodePort? FindInputPort(string portId) =>
            _root.Inputs.FirstOrDefault(port => string.Equals(port.Id, portId, StringComparison.OrdinalIgnoreCase));

        private bool HasIncomingEdge(string portId) =>
            _graph.EdgesInto(_root.Id).Any(edge => string.Equals(edge.ToPort, portId, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------
        // Graph path: evaluate the upstream subgraph per position
        // ------------------------------------------------------------------

        private float EvaluateGraph(float x, float y, float? z, bool want01)
        {
            // Coordinate injection: every unconnected x/y/z input across the
            // upstream subgraph receives the requested position; z stays null
            // on 2D calls so unconnected sources keep their 2D flavor.
            var result = GraphEvaluator.EvaluateNode(
                _graph,
                _root,
                registry: null,
                _context,
                portId => portId switch
                {
                    "x" => x,
                    "y" => y,
                    "z" => z,
                    _ => null,
                });

            if (!result.TryGetOutput(_root.Id, "value", out var raw) || raw is null)
            {
                Log.Warning($"[NoiseGraphSampler] Root node '{_root.Id}' in graph '{_graph.Name}' produced no 'value' output; returning 0.");
                return 0f;
            }

            float value = raw is float f ? f : Convert.ToSingle(raw, CultureInfo.InvariantCulture);
            return want01 && !_rootNormalized ? Clamp01((value + 1f) * 0.5f) : value;
        }

        /// <summary>
        /// Property coercion mirroring <see cref="NodeEvaluationContext.GetProperty{T}"/>
        /// (bool string-parse, invariant-culture conversion, warning + fallback).
        /// </summary>
        private static T ReadProperty<T>(GraphNode node, string name, T fallback)
        {
            if (!node.Properties.TryGetValue(name, out var raw) || raw is null)
                return fallback;

            if (raw is T typed)
                return typed;

            try
            {
                if (raw is string text && typeof(T) == typeof(bool))
                    return (T)(object)bool.Parse(text);

                return (T)Convert.ChangeType(raw, typeof(T), CultureInfo.InvariantCulture);
            }
            catch (Exception exception)
            {
                Log.Warning($"[NoiseGraphSampler] Property '{name}' on node '{node.Id}' could not be read as {typeof(T).Name}: {exception.Message}");
                return fallback;
            }
        }

        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
