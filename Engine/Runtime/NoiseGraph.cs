using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.IO;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Runtime face of a <c>.noise</c> sampler asset. The asset content is a
    /// serialized node graph (identical DTO shape to a <c>.graph</c> file); the
    /// <c>.noise</c> extension marks it as a sampler whose single root output
    /// node defines the final sampler. Engine-owned and project-shared: disk
    /// loading resolves the asset key through the host context's Noises folder
    /// and happens when a GameHost-hosted consumer (component or system)
    /// evaluates its bound key at activation/evaluation time — never through
    /// <c>SceneManager</c>, which stays a pure in-memory scene registry.
    /// </summary>
    public static class NoiseGraph
    {
        /// <summary>
        /// Resolves a <c>.noise</c> asset key relative to the project's Noises
        /// folder. Returns null when no project is mounted or the key is empty —
        /// noise assets are editor-authored data, so there is no content-root
        /// fallback.
        /// </summary>
        public static string? ResolvePath(string assetKey, IEngineContext? context = null)
        {
            if (string.IsNullOrWhiteSpace(assetKey))
                return null;

            var effectiveContext = context ?? EngineContext.Current;
            if (!effectiveContext.IsProjectLoaded)
                return null;

            var cleanKey = assetKey.Replace('\\', '/').Trim().TrimStart('/');
            if (cleanKey.EndsWith(".noise", StringComparison.OrdinalIgnoreCase))
                cleanKey = cleanKey[..^".noise".Length];

            return Path.Combine(effectiveContext.NoisesPath, cleanKey + ".noise");
        }

        /// <summary>
        /// Loads the <c>.noise</c> file for an asset key. Returns null with a
        /// warning instead of throwing so a stale noise reference cannot break
        /// a gameplay update; a file that fails the one-root-output contract is
        /// reported and rejected the same way.
        /// </summary>
        public static NodeGraph? TryLoad(string assetKey, IEngineContext? context = null)
        {
            var path = ResolvePath(assetKey, context);
            if (path is null || !File.Exists(path))
            {
                Log.Warning($"[NoiseGraph] No .noise file for key '{assetKey}' (looked at '{path ?? "unresolvable"}').");
                return null;
            }

            try
            {
                return NoiseGraphSerializer.Load(path);
            }
            catch (Exception exception)
            {
                Log.Error($"[NoiseGraph] Failed to load '{path}': {exception.Message}");
                return null;
            }
        }

        /// <summary>
        /// Finds the graph's sampler output: the one node that has output ports
        /// but no outgoing edges. Null when the graph has no root output.
        /// </summary>
        public static GraphNode? FindRootOutput(NodeGraph graph)
        {
            ArgumentNullException.ThrowIfNull(graph);

            return graph.Nodes
                .Where(node => node.Outputs.Count > 0)
                .FirstOrDefault(node => !graph.EdgesOutOf(node.Id).Any());
        }

        /// <summary>
        /// Validates the <c>.noise</c> asset contract: exactly one root output
        /// node — the single unconnected output that defines the final sampler.
        /// Returns the root so callers can evaluate from it; throws with a
        /// listing of every offending root when the contract is broken.
        /// </summary>
        public static GraphNode ValidateRootOutput(NodeGraph graph, string filePath)
        {
            ArgumentNullException.ThrowIfNull(graph);

            var roots = graph.Nodes
                .Where(node => node.Outputs.Count > 0)
                .Where(node => !graph.EdgesOutOf(node.Id).Any())
                .ToList();

            if (roots.Count == 0)
            {
                throw new InvalidOperationException(
                    $"'{filePath}' has no root output node: a .noise asset needs exactly one node whose output is unconnected (that node's output is the sampler).");
            }

            if (roots.Count > 1)
            {
                var rootIds = string.Join(", ", roots.Select(node => $"'{node.Id}'"));
                throw new InvalidOperationException(
                    $"'{filePath}' has {roots.Count} root output nodes ({rootIds}): a .noise asset needs exactly one node whose output is unconnected.");
            }

            return roots[0];
        }
    }
}
