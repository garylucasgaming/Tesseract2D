using Engine.Core.Runtime;
using System;
using System.IO;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One <c>.noise</c> asset: a serialized node graph in the shared graph DTO
    /// shape (see <see cref="GraphSerializer"/>) whose single root output node
    /// defines the final sampler. The <c>.noise</c> extension is what marks the
    /// graph as a sampler, so the on-disk format stays the versioned graph DTO
    /// (<see cref="SerializationVersion"/>) and every graph tool keeps working
    /// on it unchanged.
    /// </summary>
    public static class NoiseGraphSerializer
    {
        /// <summary>
        /// Pinned noise-asset schema version (BF36 pattern). A .noise file is a
        /// serialized node graph whose format authority is GraphSerializer, so
        /// this alias must stay equal to the graph format version; it exists so
        /// the noise tooling can name its format version without reaching into
        /// the graph serializer's internals.
        /// </summary>
        public const int FormatVersion = GraphSerializer.FormatVersion;

        /// <summary>
        /// Writes one <c>.noise</c> sampler asset. The graph is validated to
        /// have exactly one root output node before anything touches the disk.
        /// </summary>
        public static void Save(NodeGraph graph, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(graph);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A noise file path is required.", nameof(absoluteFilePath));

            RequireNoiseExtension(absoluteFilePath);
            NoiseGraph.ValidateRootOutput(graph, absoluteFilePath);

            // Format authority stays the graph serializer: a .noise asset is a
            // serialized node graph, so it must round-trip through the exact
            // same DTO/versioning path as a .graph file. The DTO's Version
            // member defaults to the pinned GraphSerializer.FormatVersion.
            GraphSerializer.Save(graph, absoluteFilePath);
        }

        /// <summary>
        /// Reads one <c>.noise</c> sampler asset and validates its root output
        /// node. Throws when the file is missing, malformed, versioned ahead of
        /// this build, or lacks exactly one root output.
        /// </summary>
        public static NodeGraph Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A noise file path is required.", nameof(absoluteFilePath));

            RequireNoiseExtension(absoluteFilePath);

            // BF42: assert the version guard on this load path too, so a legacy
            // .noise file without a Version member reads as the oldest format
            // version and anything versioned ahead of this build fails here
            // rather than only inside the graph loader.
            var graph = GraphSerializer.Load(absoluteFilePath, out var version);
            SerializationVersion.Validate(version, "NoiseGraph", absoluteFilePath);
            NoiseGraph.ValidateRootOutput(graph, absoluteFilePath);
            return graph;
        }

        private static void RequireNoiseExtension(string absoluteFilePath)
        {
            if (!string.Equals(Path.GetExtension(absoluteFilePath), ".noise", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"A .noise asset path must use the .noise extension: '{absoluteFilePath}'.",
                    nameof(absoluteFilePath));
            }
        }
    }
}
