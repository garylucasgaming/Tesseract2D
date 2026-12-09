using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Direction of a node port on the graph canvas: inputs sit on the left of
    /// a node, outputs on the right.
    /// </summary>
    public enum NodePortDirection
    {
        Input,
        Output,
    }

    /// <summary>
    /// One typed port on a <see cref="GraphNode"/>. Ports are typed with string
    /// type ids so the framework needs no per-consumer codegen:
    /// <c>flow</c> is the execution port type (an alias, <c>exec</c>, is
    /// accepted), <c>data:*</c> ids carry values, and <c>any</c> (or the
    /// literal <c>data:*</c>) is a wildcard. Consumers extend the set with
    /// their own ids; the editor and the runtime compare ids verbatim.
    /// </summary>
    public sealed class NodePort
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Type { get; set; } = "any";

        public NodePortDirection Direction { get; set; }

        /// <summary>Editor hint: unconnected required inputs fail validation.</summary>
        public bool Required { get; set; }

        public bool IsFlow => string.Equals(Type, "flow", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(Type, "exec", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One node instance on the graph canvas.</summary>
    public sealed class GraphNode
    {
        public string Id { get; set; } = string.Empty;

        /// <summary>Node-type id shared with the editor descriptor and the runtime evaluator.</summary>
        public string TypeId { get; set; } = string.Empty;

        public float X { get; set; }

        public float Y { get; set; }

        public List<NodePort> Inputs { get; set; } = new();

        public List<NodePort> Outputs { get; set; } = new();

        public Dictionary<string, object?> Properties { get; set; } = new();

        public NodePort? FindPort(NodePortDirection direction, string portId)
        {
            if (string.IsNullOrEmpty(portId))
                return null;

            var ports = direction == NodePortDirection.Input ? Inputs : Outputs;
            return ports.FirstOrDefault(port => string.Equals(port.Id, portId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// One connection between two ports. Endpoints are stored as separate
    /// node/port ids; the YAML DTO uses combined <c>"nodeId.portId"</c> keys.
    /// </summary>
    public sealed class GraphEdge
    {
        public string FromNode { get; set; } = string.Empty;

        public string FromPort { get; set; } = string.Empty;

        public string ToNode { get; set; } = string.Empty;

        public string ToPort { get; set; } = string.Empty;

        public static bool TrySplitPortKey(string key, out string nodeId, out string portId)
        {
            nodeId = string.Empty;
            portId = string.Empty;

            if (string.IsNullOrWhiteSpace(key))
                return false;

            var separator = key.IndexOf('.');
            if (separator <= 0 || separator == key.Length - 1)
                return false;

            nodeId = key[..separator];
            portId = key[(separator + 1)..];
            return true;
        }
    }

    /// <summary>
    /// One <c>.graph</c> asset: a set of typed nodes connected by edges.
    /// Engine-owned and project-shared; the graph editor tool writes these and
    /// runtime systems evaluate them through <see cref="GraphEvaluator"/>.
    /// The model carries no behavior — node behavior lives in
    /// <see cref="INodeEvaluator"/> implementations keyed by node-type id.
    /// </summary>
    public sealed class NodeGraph
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Optional database asset this graph resolves its data rows from
        /// (for example a dialogue graph bound to a <c>DialogueLineDataComponent</c>
        /// database). Empty for graphs that carry no database binding.
        /// </summary>
        public string DatabaseName { get; set; } = string.Empty;

        public List<GraphNode> Nodes { get; set; } = new();

        public List<GraphEdge> Edges { get; set; } = new();

        public GraphNode? FindNode(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId))
                return null;

            return Nodes.FirstOrDefault(node => string.Equals(node.Id, nodeId, StringComparison.OrdinalIgnoreCase));
        }

        public IEnumerable<GraphEdge> EdgesInto(string nodeId) =>
            Edges.Where(edge => string.Equals(edge.ToNode, nodeId, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<GraphEdge> EdgesOutOf(string nodeId, string? portId = null) =>
            Edges.Where(edge =>
                string.Equals(edge.FromNode, nodeId, StringComparison.OrdinalIgnoreCase) &&
                (portId is null || string.Equals(edge.FromPort, portId, StringComparison.OrdinalIgnoreCase)));

        /// <summary>
        /// True when two port type ids may connect. Exact ids match, <c>any</c>
        /// matches everything, and the literal <c>data:*</c> matches any
        /// <c>data:</c>-prefixed id. The numeric family (<c>data:number</c>,
        /// <c>data:float</c>, <c>data:float2/3/4</c>) is mutually compatible —
        /// consumers convert at their boundary (scalar→vector broadcast,
        /// vector→scalar <c>.x</c>, float4→float3 <c>.rgb</c>, float3→float4
        /// append 1, float2→float3 append 0). <c>data:texture2d</c> only
        /// connects to itself.
        /// </summary>
        public static bool ArePortTypesCompatible(string fromType, string toType)
        {
            if (string.Equals(fromType, toType, StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(fromType, "any", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(toType, "any", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(fromType, "data:*", StringComparison.OrdinalIgnoreCase) &&
                toType.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(toType, "data:*", StringComparison.OrdinalIgnoreCase) &&
                fromType.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return true;

            if (IsNumericPortType(fromType) && IsNumericPortType(toType))
                return true;

            return false;
        }

        /// <summary>True for the mutually-convertible numeric family of data port ids.</summary>
        public static bool IsNumericPortType(string type) => type?.ToUpperInvariant() switch
        {
            "DATA:NUMBER" or "DATA:FLOAT" or "DATA:FLOAT2" or "DATA:FLOAT3" or "DATA:FLOAT4" => true,
            _ => false,
        };

        /// <summary>
        /// Resolves a <c>.graph</c> asset key relative to the project's Graphs
        /// folder. Returns null when no project is mounted or the key is empty —
        /// graphs are editor-authored data assets, so there is no content-root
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
            if (cleanKey.EndsWith(".graph", StringComparison.OrdinalIgnoreCase))
                cleanKey = cleanKey[..^".graph".Length];

            return Path.Combine(effectiveContext.GraphsPath, cleanKey + ".graph");
        }

        /// <summary>
        /// Loads the <c>.graph</c> file for an asset key. Returns null with a
        /// warning instead of throwing so a stale graph reference cannot break
        /// a gameplay update.
        /// </summary>
        public static NodeGraph? TryLoad(string assetKey, IEngineContext? context = null)
        {
            var path = ResolvePath(assetKey, context);
            if (path is null || !File.Exists(path))
            {
                Log.Warning($"[NodeGraph] No .graph file for key '{assetKey}' (looked at '{path ?? "unresolvable"}').");
                return null;
            }

            try
            {
                return Serialization.GraphSerializer.Load(path);
            }
            catch (Exception exception)
            {
                Log.Error($"[NodeGraph] Failed to load '{path}': {exception.Message}");
                return null;
            }
        }
    }
}
