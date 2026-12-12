using System;
using System.Collections.Generic;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Central list of the raw data-asset extensions the runtime loads by
    /// folder-scan or direct file reads (BF20). <c>DynamicBuilder</c> emits one
    /// <c>IncludeCopy</c> wildcard rule per entry so a built game's content root
    /// (<c>Content/Bin/Content</c>) carries the same files the project's
    /// <c>Content/Assets</c> tree does. Raw copy only — none of these assets are
    /// ever compiled to XNB.
    /// <para>
    /// Add a new extension here once; the content builder picks it up on the
    /// next build. Deliberately excluded: editor-only authoring sources the
    /// runtime never reads (for example <c>.shaderfx</c>, compiled to a
    /// generated <c>.fx</c> and then to XNB), engine-internal config outside
    /// the Assets tree (<c>GameplayInput.inputactions</c> beside the manifest),
    /// and pipeline-compiled media (textures, audio, fonts, <c>.fx</c>).
    /// </para>
    /// </summary>
    public static class RawAssetExtensions
    {
        /// <summary>
        /// Raw extensions including the leading dot. Compound extensions list
        /// the full suffix (for example <c>.tilerules.yaml</c>).
        /// </summary>
        public static readonly IReadOnlyList<string> Extensions = new[]
        {
            ".database",       // DatabaseManager.LoadAllDatabasesFromFolder (GameScene database mounting)
            ".sprsheet",       // Spritesheet.ResolvePath
            ".scene",          // scene files read from disk (GameHost.LoadScene / scene serializers)
            ".prefab",         // PrefabRuntime / PrefabInstanceComponent
            ".graph",          // NodeGraph.ResolvePath
            ".curve",          // Curve.ResolvePath
            ".noise",          // NoiseGraph.ResolvePath
            ".timeline",       // Timeline.ResolvePath
            ".animtree",       // AnimTree.ResolvePath
            ".tilerules.yaml", // TileRulesetSerializer via TileMapRenderSystem
            ".yml",            // legacy YAML data assets
            ".data",           // legacy data assets
        };

        /// <summary>
        /// Wildcard patterns (the content builder's <c>Like</c> syntax) for the
        /// extension list, one per entry: <c>*.ext</c>.
        /// </summary>
        public static IEnumerable<string> GetIncludeCopyPatterns()
        {
            foreach (var extension in Extensions)
                yield return $"*{extension}";
        }
    }
}
