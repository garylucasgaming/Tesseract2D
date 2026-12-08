using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Binds one <c>.noise</c> asset key to the entity so any consumer
    /// (world-gen script, tilemap filler, another system, debug code) can
    /// evaluate the noise graph per position — e.g. a heightmap or ore-density
    /// field, including 3D <c>Sample01(x, y, z)</c> for z-level slices. No
    /// system acts on this component: it is pure data plus an evaluation
    /// helper, mirroring <see cref="CurveComponent"/>. Frequent callers should
    /// resolve the sampler once (via <see cref="TryGetSampler"/>) and reuse the
    /// returned <see cref="NoiseGraphSampler"/> for the whole loop; the helper
    /// reloads the graph per call so edits show up live.
    /// </summary>
    public class NoiseComponent : GameComponent
    {
        private string _noisePath = string.Empty;

        /// <summary>Asset key of the .noise (relative to the project's Noises folder).</summary>
        [NoiseGraph]
        [HelpBox(".noise asset key relative to the project's Noises folder, e.g. \"worldgen/heightmap\".")]
        public string NoisePath
        {
            get => _noisePath;
            set => _noisePath = value ?? string.Empty;
        }

        /// <summary>
        /// Loads the bound noise graph and compiles it into a sampler. Returns
        /// false when the path is empty or the file is missing/broken/breaks
        /// the one-root-output contract; like <see cref="CurveComponent"/>, a
        /// stale key logs instead of throwing so it cannot break a gameplay
        /// update.
        /// </summary>
        public bool TryGetSampler(out NoiseGraphSampler? sampler, IEngineContext? context = null)
        {
            sampler = null;
            if (string.IsNullOrWhiteSpace(_noisePath))
                return false;

            var graph = NoiseGraph.TryLoad(_noisePath, context);
            if (graph is null)
                return false;

            try
            {
                sampler = new NoiseGraphSampler(graph, context);
                return true;
            }
            catch (Exception exception)
            {
                Log.Error($"[NoiseComponent] Bound noise '{_noisePath}' is not a valid sampler: {exception.Message}");
                return false;
            }
        }

        /// <summary>
        /// Samples the bound graph normalized to 0..1, returning
        /// <paramref name="fallback"/> when no noise is bound or loadable.
        /// </summary>
        public float Sample01(float x, float y, float fallback = 0f, IEngineContext? context = null)
        {
            return TryGetSampler(out var sampler, context) ? sampler!.Sample01(x, y) : fallback;
        }

        /// <summary>
        /// Samples the bound graph normalized to 0..1 (3D, for z-level
        /// slices), returning <paramref name="fallback"/> when no noise is
        /// bound or loadable.
        /// </summary>
        public float Sample01(float x, float y, float z, float fallback = 0f, IEngineContext? context = null)
        {
            return TryGetSampler(out var sampler, context) ? sampler!.Sample01(x, y, z) : fallback;
        }
    }
}
