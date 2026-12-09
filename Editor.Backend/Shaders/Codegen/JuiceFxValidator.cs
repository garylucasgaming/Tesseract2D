using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Editor.Backend.Shaders.Codegen;

/// <summary>
/// JuiceFX graph contract validation, run before codegen and before save.
/// Enforces: exactly one <c>shader.master</c>, no cycles, supported node
/// types, structurally sound edges with compatible port types, and unique
/// valid-HLSL parameter names that never collide with
/// <c>SpriteTexture</c>/<c>SpriteTextureSampler</c>/<c>MainPS</c>, the engine
/// built-ins, generated locals, or HLSL keywords. Reuses the engine's
/// <see cref="NodeGraph.ArePortTypesCompatible"/> so the editor's drag-time
/// rule and the backend's authoritative rule cannot diverge.
/// </summary>
public static class JuiceFxValidator
{
    private const string MasterType = "shader.master";

    /// <summary>Lighting param nodes expose uniforms exactly like shader.param.* nodes.</summary>
    private static readonly HashSet<string> ParamNodeTypes = new(StringComparer.Ordinal)
    {
        "shader.lightDirection",
        "shader.lightColor",
    };

    private static readonly Regex IdentifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
    private static readonly Regex LocalNameRegex = new("^n[0-9]+$", RegexOptions.Compiled);

    public static IReadOnlyList<JuiceFxShaderDiagnostic> Validate(NodeGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var issues = new List<JuiceFxShaderDiagnostic>();

        void Error(string code, string message, string? nodeId = null, string? portId = null) =>
            issues.Add(new JuiceFxShaderDiagnostic("error", code, message, nodeId, portId));
        void Warn(string code, string message, string? nodeId = null, string? portId = null) =>
            issues.Add(new JuiceFxShaderDiagnostic("warning", code, message, nodeId, portId));

        // --- structural soundness (mirrors GraphToolService's generic checks) ---

        var idGroups = graph.Nodes
            .GroupBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1);
        foreach (var group in idGroups)
        {
            Error("duplicateNodeId", $"Node id '{group.Key}' is used by {group.Count()} nodes.", group.Key);
        }

        foreach (var node in graph.Nodes)
        {
            if (!JuiceFxNodeRegistry.IsSupported(node.TypeId))
            {
                Error("unknownNodeType", $"Node '{node.Id}' uses node type '{node.TypeId}' which the JuiceFX codegen does not support.", node.Id);
            }
        }

        foreach (var edge in graph.Edges)
        {
            var fromNode = graph.FindNode(edge.FromNode);
            if (fromNode is null)
            {
                Error("danglingEdge", $"Edge references missing node '{edge.FromNode}'.", edge.ToNode);
                continue;
            }

            var fromPort = fromNode.FindPort(NodePortDirection.Output, edge.FromPort);
            if (fromPort is null)
            {
                Error("danglingPort", $"Node '{edge.FromNode}' has no output port '{edge.FromPort}'.", edge.FromNode, edge.FromPort);
                continue;
            }

            var toNode = graph.FindNode(edge.ToNode);
            if (toNode is null)
            {
                Error("danglingEdge", $"Edge references missing node '{edge.ToNode}'.", edge.ToNode);
                continue;
            }

            var toPort = toNode.FindPort(NodePortDirection.Input, edge.ToPort);
            if (toPort is null)
            {
                Error("danglingPort", $"Node '{edge.ToNode}' has no input port '{edge.ToPort}'.", edge.ToNode, edge.ToPort);
                continue;
            }

            if (!NodeGraph.ArePortTypesCompatible(fromPort.Type, toPort.Type))
            {
                Error("typeMismatch",
                    $"Port type '{fromPort.Type}' on '{edge.FromNode}.{edge.FromPort}' cannot connect to '{toPort.Type}' on '{edge.ToNode}.{edge.ToPort}'.",
                    edge.ToNode, edge.ToPort);
            }
        }

        // --- JuiceFX contract ---

        var masters = graph.Nodes.Where(node => string.Equals(node.TypeId, MasterType, StringComparison.OrdinalIgnoreCase)).ToList();
        if (masters.Count == 0)
        {
            Error("missingMaster", "The graph has no shader.master node.");
        }
        else if (masters.Count > 1)
        {
            foreach (var extra in masters.Skip(1))
            {
                Error("extraMaster", $"The graph declares {masters.Count} shader.master nodes; exactly one is allowed.", extra.Id);
            }
        }

        // Fan-in: a single input port fed by more than one edge — codegen uses
        // the first edge (graph order) and drops the rest.
        var fanIn = graph.Edges
            .GroupBy(edge => $"{edge.ToNode}.{edge.ToPort}", StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1);
        foreach (var group in fanIn)
        {
            Warn("multipleInputs",
                $"Input '{group.Key}' is fed by {group.Count()} edges; only the first (graph order) is emitted.",
                group.First().ToNode, group.First().ToPort);
        }

        // Cycles: DFS coloring over the whole static graph, independent of
        // reachability (the same rule the generic graph editor applies).
        FindCycles(graph, Error);

        // Orphans: nodes the master can never reach are never emitted.
        if (masters.Count > 0)
        {
            var reachable = CollectReachable(graph, masters[0].Id);
            foreach (var node in graph.Nodes)
            {
                if (!reachable.Contains(node.Id))
                {
                    Warn("orphanNode", $"Node '{node.Id}' is not connected to the master; it is not emitted.", node.Id);
                }
            }
        }

        // Param nodes: valid, unique HLSL identifiers that never collide with
        // the generated shader's own names.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes.Where(node =>
                     node.TypeId.StartsWith("shader.param.", StringComparison.Ordinal) ||
                     ParamNodeTypes.Contains(node.TypeId)))
        {
            var name = (node.Properties.TryGetValue("name", out var raw) ? raw as string : null)?.Trim() ?? string.Empty;

            if (name.Length == 0)
            {
                Error("paramNameMissing", $"Parameter node '{node.Id}' has no Name.", node.Id);
                continue;
            }

            if (!IdentifierRegex.IsMatch(name) || JuiceFxShaderEmitter.ReservedNames.Contains(name) ||
                LocalNameRegex.IsMatch(name) || JuiceFxShaderEmitter.HlslKeywords.Contains(name))
            {
                Error("paramNameInvalid",
                    $"Parameter name '{name}' on '{node.Id}' is reserved or not a valid HLSL identifier.", node.Id);
                continue;
            }

            if (!seen.Add(name))
            {
                Error("paramNameDuplicate", $"Parameter name '{name}' is used by more than one param node.", node.Id);
            }
        }

        return issues;
    }

    private static void FindCycles(NodeGraph graph, Action<string, string, string?, string?> error)
    {
        var state = graph.Nodes.ToDictionary(node => node.Id, node => 0, StringComparer.OrdinalIgnoreCase);
        foreach (var node in graph.Nodes)
        {
            if (state[node.Id] == 0)
            {
                Visit(graph, node.Id, state, error);
            }
        }
    }

    private static void Visit(NodeGraph graph, string nodeId, Dictionary<string, int> state, Action<string, string, string?, string?> error)
    {
        if (state.TryGetValue(nodeId, out var known) && known == 1)
        {
            error("cycle", $"Node '{nodeId}' is part of a cycle; JuiceFX graphs must be acyclic.", nodeId, null);
            return;
        }

        if (known == 2)
        {
            return;
        }

        state[nodeId] = 1;
        foreach (var edge in graph.EdgesOutOf(nodeId))
        {
            if (state.ContainsKey(edge.ToNode))
            {
                Visit(graph, edge.ToNode, state, error);
            }
        }

        state[nodeId] = 2;
    }

    private static HashSet<string> CollectReachable(NodeGraph graph, string masterId)
    {
        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { masterId };
        var frontier = new Queue<string>();
        frontier.Enqueue(masterId);

        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var edge in graph.EdgesInto(current))
            {
                if (reachable.Add(edge.FromNode))
                {
                    frontier.Enqueue(edge.FromNode);
                }
            }
        }

        return reachable;
    }
}
