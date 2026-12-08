using Engine.Core.Utilities;
using System;
using System.Collections.Generic;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Runtime behavior for one node type, keyed by the same node-type id the
    /// editor descriptor uses. The framework owns graph traversal and cycle
    /// detection; consumers implement the per-node logic here. This is the
    /// seam that keeps the graph reusable without coupling
    /// <c>Engine.Core</c> to any editor or consumer.
    /// </summary>
    public interface INodeEvaluator
    {
        string NodeType { get; }

        void Evaluate(NodeEvaluationContext context);
    }

    /// <summary>
    /// Per-node evaluation call: resolved input values, an output bag the
    /// evaluator writes into, declared node properties, and a way to request
    /// that execution continue through one or more flow outputs.
    /// </summary>
    public sealed class NodeEvaluationContext
    {
        private readonly List<string> _continuations = new();

        internal NodeEvaluationContext(
            NodeGraph graph,
            GraphNode node,
            IReadOnlyDictionary<string, object?> inputs,
            Dictionary<string, object?> outputs,
            IEngineContext? engineContext)
        {
            Graph = graph;
            Node = node;
            Inputs = inputs;
            Outputs = outputs;
            EngineContext = engineContext;
        }

        public NodeGraph Graph { get; }

        public GraphNode Node { get; }

        /// <summary>Values pulled from connected output ports; unconnected inputs read as null.</summary>
        public IReadOnlyDictionary<string, object?> Inputs { get; }

        public IDictionary<string, object?> Outputs { get; }

        public IEngineContext? EngineContext { get; }

        /// <summary>Flow outputs execution should continue through once Evaluate returns.</summary>
        public void ContinueThrough(string outputPortId) => _continuations.Add(outputPortId);

        internal IReadOnlyList<string> Continuations => _continuations;

        /// <summary>
        /// Reads a declared node property with coercion, falling back on
        /// missing or unconvertible values.
        /// </summary>
        public T GetProperty<T>(string name, T fallback)
        {
            if (!Node.Properties.TryGetValue(name, out var raw) || raw is null)
                return fallback;

            if (raw is T typed)
                return typed;

            try
            {
                if (raw is string text && typeof(T) == typeof(bool))
                    return (T)(object)bool.Parse(text);

                return (T)Convert.ChangeType(raw, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception exception)
            {
                // Per-position evaluation calls this thousands of times per
                // preview render; dedupe so a bad value warns once, not per
                // pixel (the log sink does synchronous file I/O per entry).
                WarnOnce.Warn(
                    $"{Node.Id}|{name}",
                    $"[NodeGraph] Property '{name}' on node '{Node.Id}' could not be read as {typeof(T).Name}: {exception.Message}");
                return fallback;
            }
        }
    }

    /// <summary>
    /// Resolves node-type ids to evaluators. Consumers register their
    /// evaluators here; <see cref="Default"/> carries the framework samples.
    /// </summary>
    public sealed class NodeEvaluatorRegistry
    {
        private readonly Dictionary<string, INodeEvaluator> _evaluators = new(StringComparer.OrdinalIgnoreCase);

        public static NodeEvaluatorRegistry Default { get; } = CreateDefault();

        public void Register(INodeEvaluator evaluator)
        {
            ArgumentNullException.ThrowIfNull(evaluator);

            if (string.IsNullOrWhiteSpace(evaluator.NodeType))
                throw new ArgumentException("An evaluator NodeType id is required.", nameof(evaluator));

            _evaluators[evaluator.NodeType] = evaluator;
        }

        public bool TryGet(string nodeTypeId, out INodeEvaluator? evaluator) =>
            _evaluators.TryGetValue(nodeTypeId, out evaluator);

        public IEnumerable<string> RegisteredNodeTypes => _evaluators.Keys;

        private static NodeEvaluatorRegistry CreateDefault()
        {
            var registry = new NodeEvaluatorRegistry();
            SampleNodeEvaluators.RegisterInto(registry);
            DialogueNodeEvaluators.RegisterInto(registry);
            NoiseNodeEvaluators.RegisterInto(registry);
            MathNodeEvaluators.RegisterInto(registry);
            return registry;
        }
    }

    /// <summary>
    /// Outcome of one <see cref="GraphEvaluator.Evaluate"/> run: the nodes that
    /// executed, in order, plus every produced port value keyed as
    /// <c>"nodeId.portId"</c>.
    /// </summary>
    public sealed class GraphEvaluationResult
    {
        public List<string> ExecutedNodes { get; } = new();

        public Dictionary<string, object?> PortValues { get; } = new();

        public bool TryGetOutput(string nodeId, string portId, out object? value) =>
            PortValues.TryGetValue($"{nodeId}.{portId}", out value);
    }

    /// <summary>
    /// Executes a graph: entry nodes (flow inputs with no incoming execution
    /// edge) run in declaration order, evaluators pull data inputs from
    /// upstream nodes on demand, and execution follows the flow outputs each
    /// evaluator requests. Data pulled mid-walk and diamond branches evaluate
    /// once per run and reuse their cached outputs. Cycles throw when reached
    /// from an entry; a loop whose flow inputs are all connected has no entry,
    /// never executes, and is left for the editor validator to flag.
    /// </summary>
    public static class GraphEvaluator
    {
        private const int MaxNodeExecutions = 10000;

        public static GraphEvaluationResult Evaluate(
            NodeGraph graph,
            NodeEvaluatorRegistry? registry = null,
            IEngineContext? context = null)
        {
            ArgumentNullException.ThrowIfNull(graph);

            var state = new EvaluationState(
                graph,
                registry ?? NodeEvaluatorRegistry.Default,
                context ?? EngineContext.Current);

            foreach (var node in graph.Nodes)
            {
                if (state.IsEntryNode(node))
                    state.Execute(node);
            }

            return state.Result;
        }

        /// <summary>
        /// Data-rooted evaluation: executes <paramref name="root"/> directly and
        /// pulls its inputs (and the whole upstream subgraph) on demand. Pure
        /// data graphs — noise samplers whose nodes carry only data:number
        /// ports — have no flow-driven entry node, so a flow-only walk would
        /// never start; this evaluates from the sampler root instead. Only the
        /// subgraph the root pulls from runs; cycles throw when reached, like
        /// <see cref="Evaluate"/>.
        ///
        /// <paramref name="unconnectedInputFallback"/> injects values into
        /// unconnected data inputs (keyed by port id, applied to every node in
        /// the walk) — how runtime consumers feed world coordinates into a
        /// noise sampler graph whose source nodes hang their x/y/z inputs
        /// unconnected. Connected inputs and flow ports are never overridden;
        /// a null provider keeps the plain pull-from-upstream behavior.
        /// </summary>
        public static GraphEvaluationResult EvaluateNode(
            NodeGraph graph,
            GraphNode root,
            NodeEvaluatorRegistry? registry = null,
            IEngineContext? context = null,
            Func<string, object?>? unconnectedInputFallback = null)
        {
            ArgumentNullException.ThrowIfNull(graph);
            ArgumentNullException.ThrowIfNull(root);

            var state = new EvaluationState(
                graph,
                registry ?? NodeEvaluatorRegistry.Default,
                context ?? EngineContext.Current,
                unconnectedInputFallback);

            state.Execute(root);
            return state.Result;
        }

        private sealed class EvaluationState
        {
            private readonly NodeGraph _graph;
            private readonly NodeEvaluatorRegistry _registry;
            private readonly IEngineContext? _context;
            private readonly Func<string, object?>? _unconnectedInputFallback;
            private readonly HashSet<string> _evaluated = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _inProgress = new(StringComparer.OrdinalIgnoreCase);
            private int _executions;

            public EvaluationState(
                NodeGraph graph,
                NodeEvaluatorRegistry registry,
                IEngineContext? context,
                Func<string, object?>? unconnectedInputFallback = null)
            {
                _graph = graph;
                _registry = registry;
                _context = context;
                _unconnectedInputFallback = unconnectedInputFallback;
                Result = new GraphEvaluationResult();
            }

            public GraphEvaluationResult Result { get; }

            /// <summary>
            /// Entry nodes are the ones whose flow input hangs unconnected —
            /// nodes reached by an execution edge start when that edge fires,
            /// and nodes with no flow input are pure data sources pulled on
            /// demand.
            /// </summary>
            public bool IsEntryNode(GraphNode node)
            {
                foreach (var port in node.Inputs)
                {
                    if (!port.IsFlow)
                        continue;

                    var connected = false;
                    foreach (var edge in _graph.EdgesInto(node.Id))
                    {
                        if (string.Equals(edge.ToPort, port.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            connected = true;
                            break;
                        }
                    }

                    if (!connected)
                        return true;
                }

                return false;
            }

            public void Execute(GraphNode node)
            {
                // A node still on the current execution stack can only be
                // reached again through a cycle — this must be checked before
                // the evaluated cache, which diamonds rely on to run once.
                if (_inProgress.Contains(node.Id))
                    throw new InvalidOperationException(
                        $"[NodeGraph] Execution cycle detected at node '{node.Id}' in graph '{_graph.Name}'.");

                if (_evaluated.Contains(node.Id))
                    return;

                if (++_executions > MaxNodeExecutions)
                    throw new InvalidOperationException(
                        $"[NodeGraph] Graph '{_graph.Name}' exceeded {MaxNodeExecutions} node executions; aborting.");

                if (!_registry.TryGet(node.TypeId, out var evaluator) || evaluator is null)
                {
                    Log.Warning($"[NodeGraph] No evaluator registered for node type '{node.TypeId}' (node '{node.Id}'); skipping.");
                    _evaluated.Add(node.Id);
                    return;
                }

                _inProgress.Add(node.Id);
                try
                {
                    var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    var evaluationContext = new NodeEvaluationContext(_graph, node, ResolveInputs(node), outputs, _context);
                    evaluator.Evaluate(evaluationContext);

                    foreach (var port in node.Outputs)
                    {
                        Result.PortValues[$"{node.Id}.{port.Id}"] =
                            outputs.TryGetValue(port.Id, out var value) ? value : null;
                    }

                    Result.ExecutedNodes.Add(node.Id);
                    _evaluated.Add(node.Id);

                    // Continuations are followed inside the same walk so a
                    // back-edge re-enters this node while it is in-progress.
                    foreach (var continuation in evaluationContext.Continuations)
                        FollowFlow(node, continuation);
                }
                finally
                {
                    _inProgress.Remove(node.Id);
                }
            }

            private IReadOnlyDictionary<string, object?> ResolveInputs(GraphNode node)
            {
                var inputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

                foreach (var port in node.Inputs)
                {
                    if (port.IsFlow)
                        continue;

                    object? value = null;
                    var connected = false;
                    foreach (var edge in _graph.EdgesInto(node.Id))
                    {
                        if (!string.Equals(edge.ToPort, port.Id, StringComparison.OrdinalIgnoreCase))
                            continue;

                        connected = true;
                        var source = _graph.FindNode(edge.FromNode);
                        if (source is null)
                        {
                            Log.Warning($"[NodeGraph] Input '{port.Id}' on node '{node.Id}' references missing node '{edge.FromNode}'.");
                            continue;
                        }

                        Execute(source);
                        if (Result.TryGetOutput(edge.FromNode, edge.FromPort, out var pulled))
                            value = pulled;
                        break;
                    }

                    // Unconnected inputs read as null unless the caller injects
                    // values (noise samplers feed coordinates through this); a
                    // connected-but-broken edge stays null without injection.
                    if (!connected && _unconnectedInputFallback is not null)
                        value ??= _unconnectedInputFallback(port.Id);

                    inputs[port.Id] = value;
                }

                return inputs;
            }

            private void FollowFlow(GraphNode node, string outputPortId)
            {
                foreach (var edge in _graph.EdgesOutOf(node.Id, outputPortId))
                {
                    var target = _graph.FindNode(edge.ToNode);
                    if (target is null)
                    {
                        Log.Warning($"[NodeGraph] Flow edge from '{node.Id}.{outputPortId}' references missing node '{edge.ToNode}'.");
                        continue;
                    }

                    Execute(target);
                }
            }
        }
    }
}
