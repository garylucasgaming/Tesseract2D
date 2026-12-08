using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Binds one <c>.graph</c> asset key to the entity so any consumer
    /// (gameplay script, another system, debug code) can evaluate it — e.g. a
    /// dialogue fragment or a noise hookup. No system acts on this component
    /// beyond <see cref="GraphSystem"/>'s play-state trigger: it is data plus
    /// an evaluation helper. Frequent callers should resolve the graph once
    /// (via <see cref="TryGetGraph"/>) and cache the instance; the helper
    /// reloads the YAML file per call so edits show up live.
    /// </summary>
    public class GraphComponent : GameComponent
    {
        private string _graphPath = string.Empty;

        /// <summary>Asset key of the .graph (relative to the project's Graphs folder).</summary>
        [Graph]
        [HelpBox(".graph asset key relative to the project's Graphs folder, e.g. \"logic/example\".")]
        public string GraphPath
        {
            get => _graphPath;
            set => _graphPath = value ?? string.Empty;
        }

        /// <summary>
        /// Loads the bound graph. Returns false when the path is empty or the
        /// file is missing/broken.
        /// </summary>
        public bool TryGetGraph(out NodeGraph? graph, IEngineContext? context = null)
        {
            graph = string.IsNullOrWhiteSpace(_graphPath) ? null : NodeGraph.TryLoad(_graphPath, context);
            return graph is not null;
        }

        /// <summary>
        /// Evaluates the bound graph once through the default evaluator
        /// registry, returning false when no graph is bound or loadable.
        /// </summary>
        public bool Run(IEngineContext? context = null, NodeEvaluatorRegistry? registry = null)
        {
            if (!TryGetGraph(out var graph, context) || graph is null)
                return false;

            GraphEvaluator.Evaluate(graph, registry, context);
            return true;
        }
    }
}
