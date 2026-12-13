using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Editor.Backend.Graphs;

/// <summary>
/// Backs the graph editor tool window. All filesystem access, graph loading,
/// port stamping from node-type descriptors, and validation live here;
/// commands only validate input and serialize DTOs. Graphs are authored under
/// the project's Graphs assets folder as engine-owned <c>.graph</c> files (one
/// graph per file) and are never applied to the live scene: components pick
/// them up through asset-key fields and runtime systems evaluate them.
/// </summary>
public sealed class GraphToolService
{
    private readonly Editor.Backend.Scenes.EditorSceneSession _session;
    private readonly NodeTypeRegistry _nodeTypes;

    /// <summary>
    /// Optional consumer hook that appends per-instance output ports beyond the
    /// descriptor's static set — e.g. the dialogue tool derives a line node's
    /// per-choice flow outputs from the <c>Choices</c> list on its bound
    /// database row. Receives the graph being built (for its database binding)
    /// and the node; returning null keeps the descriptor's ports alone.
    /// </summary>
    public Func<NodeGraph, GraphNode, IEnumerable<NodePort>?>? DynamicOutputProvider { get; set; }

    public GraphToolService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _nodeTypes = new NodeTypeRegistry();

        var builtInDirectory = NodeTypeRegistry.ResolveDefaultDescriptorDirectory();
        if (builtInDirectory is not null)
        {
            _nodeTypes.RegisterDirectory(builtInDirectory);
        }
    }

    /// <summary>Registers an extra consumer node-type descriptor directory.</summary>
    public void RegisterNodeTypesDirectory(string directoryPath) => _nodeTypes.RegisterDirectory(directoryPath);

    /// <summary>Lists every <c>.graph</c> under the project's Graphs folder.</summary>
    public GraphListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var graphsRootPath = _session.RequireGraphsRootPath();
        var entries = new List<GraphSummaryDto>();

        if (Directory.Exists(graphsRootPath) && new DirectoryInfo(graphsRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(graphsRootPath, "*.graph", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                {
                    continue;
                }

                entries.Add(ToSummary(rootPath, file));
            }
        }

        return new GraphListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.graph</c> as a full editing document.</summary>
    public GraphDocumentDto Get(string relativePath)
    {
        var fullPath = ResolveGraphFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        return ToDocument(relativePath, graph);
    }

    /// <summary>
    /// Opens one project-relative <c>.graph</c> for editing: the full document
    /// plus its current validation issues, so the editor can render inline
    /// feedback in the same round trip.
    /// </summary>
    public GraphOpenDto Open(string relativePath)
    {
        var fullPath = ResolveGraphFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        return new GraphOpenDto(
            ToDocument(relativePath, graph),
            ValidateGraph(graph).Issues);
    }

    /// <summary>Exposed for tool-specific load migrations (dialogue choice-node conversion).</summary>
    internal string ResolveGraphFilePath(string relativePath) => ResolveGraphFile(relativePath, mustExist: true);

    /// <summary>
    /// Writes one <c>.graph</c>. With no <paramref name="request.RelativePath"/>
    /// the file is created under GraphsPath from the sanitized graph name with
    /// a numeric collision suffix; with a path, the existing file is
    /// overwritten. Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveGraphRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var graph = BuildGraph(request);

        var fullPath = request.RelativePath is null
            ? ResolveNewGraphFile(SanitizeFileName(graph.Name))
            : ResolveGraphFile(request.RelativePath, mustExist: true);

        GraphSerializer.Save(graph, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    /// <summary>
    /// Builds an in-memory graph from a save request: name/databaseName, typed
    /// nodes with descriptor-stamped ports, and <c>nodeId.portId</c> edge keys.
    /// Shared with the noise tool, which persists the result through
    /// <see cref="NoiseGraphSerializer"/> (same DTO, .noise extension and the
    /// single-root-output sampler contract instead of the .graph writer).
    /// </summary>
    internal NodeGraph BuildGraph(SaveGraphRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = RequireName(request.Name);
        var graph = new NodeGraph
        {
            Name = name,
            DatabaseName = request.DatabaseName?.Trim() ?? string.Empty,
        };

        var requestNodes = request.Nodes ?? new List<SaveGraphNodeRequest>();
        if (requestNodes.Count == 0)
        {
            throw new ArgumentException("A graph needs at least one node.", nameof(request));
        }

        foreach (var requestNode in requestNodes)
        {
            if (string.IsNullOrWhiteSpace(requestNode.Id))
            {
                throw new ArgumentException("Every graph node needs an id.", nameof(request));
            }

            if (float.IsNaN(requestNode.X) || float.IsInfinity(requestNode.X) ||
                float.IsNaN(requestNode.Y) || float.IsInfinity(requestNode.Y))
            {
                throw new ArgumentException($"Node '{requestNode.Id}' has a non-finite position.", nameof(request));
            }

            var node = new GraphNode
            {
                Id = requestNode.Id.Trim(),
                TypeId = RequireNodeTypeId(requestNode.Type, requestNode.Id),
                X = requestNode.X,
                Y = requestNode.Y,
                Properties = NormalizeProperties(requestNode.Properties),
            };

            StampPorts(graph, node, requestNode);
            graph.Nodes.Add(node);
        }

        foreach (var requestEdge in request.Edges ?? new List<SaveGraphEdgeRequest>())
        {
            if (!GraphEdge.TrySplitPortKey(requestEdge.From!, out var fromNode, out var fromPort) ||
                !GraphEdge.TrySplitPortKey(requestEdge.To!, out var toNode, out var toPort))
            {
                throw new ArgumentException(
                    $"Edge '{requestEdge.From}' -> '{requestEdge.To}' must use 'nodeId.portId' endpoint keys.",
                    nameof(request));
            }

            graph.Edges.Add(new GraphEdge
            {
                FromNode = fromNode,
                FromPort = fromPort,
                ToNode = toNode,
                ToPort = toPort,
            });
        }

        return graph;
    }

    /// <summary>Validates one project-relative <c>.graph</c>.</summary>
    public GraphValidateDto Validate(string relativePath)
    {
        var fullPath = ResolveGraphFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        return ValidateGraph(graph);
    }

    /// <summary>Serves the registered node-type descriptors to the editor.</summary>
    public GraphNodeTypesDto NodeTypes() => new(
        _nodeTypes.List()
            .Select(descriptor => new NodeTypeCatalogDto(
                descriptor.Id,
                descriptor.DisplayName,
                descriptor.Category,
                descriptor.Description,
                descriptor.Inputs,
                descriptor.Outputs,
                descriptor.Properties))
            .ToList());

    private GraphSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var graph = GraphSerializer.Load(file.FullName);
            return new GraphSummaryDto(
                relativePath,
                graph.Name,
                graph.Nodes.Count,
                graph.Edges.Count,
                null);
        }
        catch (Exception exception)
        {
            return new GraphSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                0,
                0,
                exception.Message);
        }
    }

    internal GraphDocumentDto ToDocument(string relativePath, NodeGraph graph) => new(
        relativePath.Replace('\\', '/'),
        graph.Name,
        graph.DatabaseName,
        graph.Nodes.Select(node => new GraphDocumentNodeDto(
            node.Id,
            node.TypeId,
            node.X,
            node.Y,
            node.Properties,
            node.Inputs.Select(ToPortDto).ToList(),
            node.Outputs.Select(ToPortDto).ToList())).ToList(),
        graph.Edges.Select(edge => new GraphEdgeKeyDto(
            $"{edge.FromNode}.{edge.FromPort}",
            $"{edge.ToNode}.{edge.ToPort}")).ToList());

    private static Engine.Core.Serialization.GraphPortDto ToPortDto(NodePort port) => new()
    {
        Id = port.Id,
        Name = port.Name,
        Type = port.Type,
        Required = port.Required,
    };

    internal GraphValidateDto ValidateGraph(NodeGraph graph)
    {
        var issues = new List<GraphIssueDto>();

        foreach (var node in graph.Nodes)
        {
            if (!_nodeTypes.TryGet(node.TypeId, out _))
            {
                issues.Add(new GraphIssueDto(
                    "error",
                    "unknownNodeType",
                    $"Node '{node.Id}' uses node type '{node.TypeId}' which has no registered descriptor.",
                    node.Id,
                    null));
            }
        }

        var idGroups = graph.Nodes
            .GroupBy(node => node.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1);
        foreach (var group in idGroups)
        {
            issues.Add(new GraphIssueDto(
                "error",
                "duplicateNodeId",
                $"Node id '{group.Key}' is used by {group.Count()} nodes.",
                group.Key,
                null));
        }

        foreach (var edge in graph.Edges)
        {
            var fromNode = graph.FindNode(edge.FromNode);
            if (fromNode is null)
            {
                issues.Add(Dangling("danglingEdge", $"Edge references missing node '{edge.FromNode}'.", edge, edge.FromNode));
                continue;
            }

            var fromPort = fromNode.FindPort(NodePortDirection.Output, edge.FromPort);
            if (fromPort is null)
            {
                issues.Add(Dangling("danglingPort", $"Node '{edge.FromNode}' has no output port '{edge.FromPort}'.", edge, edge.FromNode));
                continue;
            }

            var toNode = graph.FindNode(edge.ToNode);
            if (toNode is null)
            {
                issues.Add(Dangling("danglingEdge", $"Edge references missing node '{edge.ToNode}'.", edge, edge.ToNode));
                continue;
            }

            var toPort = toNode.FindPort(NodePortDirection.Input, edge.ToPort);
            if (toPort is null)
            {
                issues.Add(Dangling("danglingPort", $"Node '{edge.ToNode}' has no input port '{edge.ToPort}'.", edge, edge.ToNode));
                continue;
            }

            if (!NodeGraph.ArePortTypesCompatible(fromPort.Type, toPort.Type))
            {
                issues.Add(new GraphIssueDto(
                    "error",
                    "typeMismatch",
                    $"Port type '{fromPort.Type}' on '{edge.FromNode}.{edge.FromPort}' cannot connect to '{toPort.Type}' on '{edge.ToNode}.{edge.ToPort}'.",
                    edge.ToNode,
                    edge.ToPort));
            }
        }

        foreach (var node in graph.Nodes)
        {
            foreach (var port in node.Inputs.Where(port => port.Required))
            {
                var connected = graph.EdgesInto(node.Id)
                    .Any(edge => string.Equals(edge.ToPort, port.Id, StringComparison.OrdinalIgnoreCase));
                if (!connected)
                {
                    issues.Add(new GraphIssueDto(
                        "warning",
                        "requiredInput",
                        $"Required input '{port.Id}' on node '{node.Id}' is unconnected.",
                        node.Id,
                        port.Id));
                }
            }
        }

        issues.AddRange(FindFlowCycles(graph));

        return new GraphValidateDto(issues);
    }

    /// <summary>
    /// Cycle detection via DFS coloring over all edges — execution (flow)
    /// edges and data edges alike. Independent of entry points: a flow loop
    /// whose inputs are all connected never runs in the evaluator walk, and a
    /// data loop throws only if reached, so validation must find both on the
    /// static graph.
    /// </summary>
    private static IEnumerable<GraphIssueDto> FindFlowCycles(NodeGraph graph)
    {
        var issues = new List<GraphIssueDto>();
        var state = graph.Nodes.ToDictionary(
            node => node.Id,
            node => 0,
            StringComparer.OrdinalIgnoreCase); // 0 = unvisited, 1 = in stack, 2 = done
        var stack = new List<string>();

        foreach (var node in graph.Nodes)
        {
            if (state[node.Id] != 0)
            {
                continue;
            }

            Visit(graph, node.Id, state, stack, issues);
        }

        return issues;
    }

    private static void Visit(
        NodeGraph graph,
        string nodeId,
        Dictionary<string, int> state,
        List<string> stack,
        List<GraphIssueDto> issues)
    {
        state[nodeId] = 1;
        stack.Add(nodeId);

        foreach (var edge in graph.EdgesOutOf(nodeId))
        {
            var fromPort = graph.FindNode(edge.FromNode)?.FindPort(NodePortDirection.Output, edge.FromPort);
            var isFlow = fromPort?.IsFlow == true;

            if (!state.TryGetValue(edge.ToNode, out var targetState))
            {
                continue;
            }

            if (targetState == 1)
            {
                var startIndex = Math.Max(0, stack.IndexOf(edge.ToNode));
                var cycle = string.Join(" -> ", stack.Skip(startIndex).Append(edge.ToNode));
                issues.Add(new GraphIssueDto(
                    "error",
                    "cycle",
                    $"{(isFlow ? "Execution cycle" : "Data cycle")}: {cycle}.",
                    edge.ToNode,
                    null));
            }
            else if (targetState == 0)
            {
                Visit(graph, edge.ToNode, state, stack, issues);
            }
        }

        stack.RemoveAt(stack.Count - 1);
        state[nodeId] = 2;
    }

    private static GraphIssueDto Dangling(string code, string message, GraphEdge edge, string nodeId) => new(
        "error",
        code,
        message,
        nodeId,
        null);

    private void StampPorts(NodeGraph graph, GraphNode node, SaveGraphNodeRequest requestNode)
    {
        if (_nodeTypes.TryGet(node.TypeId, out var descriptor) && descriptor is not null)
        {
            foreach (var port in descriptor.Inputs)
            {
                node.Inputs.Add(new NodePort
                {
                    Id = port.Id,
                    Name = port.Name,
                    Type = port.Type,
                    Direction = NodePortDirection.Input,
                    Required = port.Required,
                });
            }

            foreach (var port in descriptor.Outputs)
            {
                node.Outputs.Add(new NodePort
                {
                    Id = port.Id,
                    Name = port.Name,
                    Type = port.Type,
                    Direction = NodePortDirection.Output,
                });
            }

            // Consumer-derived outputs (e.g. a dialogue line's per-choice flow
            // ports, one per Choices entry on the bound row) are appended after
            // the descriptor's static set. Port ids are index-stable, so row
            // text edits preserve existing edges; removing a choice leaves its
            // port (and any edge into it) dangling for validation to report.
            var extraOutputs = DynamicOutputProvider?.Invoke(graph, node);
            if (extraOutputs is not null)
            {
                foreach (var port in extraOutputs)
                {
                    node.Outputs.Add(port);
                }
            }

            return;
        }

        // Unknown node types keep client-supplied ports so graphs survive a
        // round trip while validation flags the unknown id.
        foreach (var port in requestNode.Inputs ?? new List<NodeTypePortDto>())
        {
            node.Inputs.Add(new NodePort
            {
                Id = port.Id,
                Name = port.Name,
                Type = port.Type,
                Direction = NodePortDirection.Input,
                Required = port.Required,
            });
        }

        foreach (var port in requestNode.Outputs ?? new List<NodeTypePortDto>())
        {
            node.Outputs.Add(new NodePort
            {
                Id = port.Id,
                Name = port.Name,
                Type = port.Type,
                Direction = NodePortDirection.Output,
            });
        }
    }

    /// <summary>
    /// Converts command-bridge property values (JSON elements) into plain CLR
    /// scalars/dictionaries/lists. YamlDotNet has no JsonElement converter, so
    /// saving JsonElement values directly would write object metadata instead
    /// of the authored value.
    /// </summary>
    private static Dictionary<string, object?> NormalizeProperties(Dictionary<string, object?>? properties)
    {
        var result = new Dictionary<string, object?>();
        if (properties is null)
            return result;

        foreach (var pair in properties)
            result[pair.Key] = NormalizePropertyValue(pair.Value);

        return result;
    }

    private static object? NormalizePropertyValue(object? value)
    {
        if (value is JsonElement element)
            return NormalizeJsonElement(element);

        if (value is Dictionary<string, object?> map)
            return NormalizeProperties(map);

        if (value is string)
            return value;

        if (value is IEnumerable enumerable)
        {
            var list = new List<object?>();
            foreach (var item in enumerable)
                list.Add(NormalizePropertyValue(item));
            return list;
        }

        return value;
    }

    private static object? NormalizeJsonElement(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var integer)
                ? integer
                : element.TryGetDouble(out var number) ? number : element.GetRawText(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.Object => NormalizeProperties(element.EnumerateObject()
                .ToDictionary(property => property.Name, property => (object?)property.Value)),
            JsonValueKind.Array => element.EnumerateArray()
                .Select(NormalizeJsonElement)
                .ToList(),
            _ => element.GetRawText(),
        };

    private string ResolveGraphFile(string relativePath, bool mustExist)
    {        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A graph path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".graph", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".graph";
        }

        // Two path dialects reach this service: project-relative paths from
        // graph.list ("Assets/Graphs/foo.graph"), and Graphs-folder asset keys
        // from inspector fields ("logic/example") — the same form Engine's
        // NodeGraph.ResolvePath accepts. Try the project root first, then the
        // Graphs root, and only reject when neither exists.
        var projectCandidate = CandidateUnder(_session.RequireProjectRootPath(), normalized, relativePath);
        if (File.Exists(projectCandidate))
        {
            return projectCandidate;
        }

        var graphsCandidate = CandidateUnder(_session.RequireGraphsRootPath(), normalized, relativePath);
        if (File.Exists(graphsCandidate))
        {
            return graphsCandidate;
        }

        if (!mustExist)
        {
            return projectCandidate;
        }

        throw new FileNotFoundException($"Graph file not found: '{relativePath}'.", projectCandidate);
    }

    /// <summary>
    /// Resolves <paramref name="normalized"/> under <paramref name="rootPath"/>,
    /// rejecting paths that escape the root or are reparse points.
    /// </summary>
    private static string CandidateUnder(string rootPath, string normalized, string originalPath)
    {
        var root = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Graph path '{originalPath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Graph path '{originalPath}' is a reparse point.");
        }

        return fullPath;
    }

    private string ResolveNewGraphFile(string fileName)
    {
        var graphsRootPath = _session.RequireGraphsRootPath();
        Directory.CreateDirectory(graphsRootPath);

        var candidate = Path.Combine(graphsRootPath, $"{fileName}.graph");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(graphsRootPath, $"{fileName} ({index}).graph");
            index++;
        }

        return candidate;
    }

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A graph name is required.", nameof(name));
        }

        return name.Trim();
    }

    private static string RequireNodeTypeId(string? typeId, string nodeId)
    {
        if (string.IsNullOrWhiteSpace(typeId))
        {
            throw new ArgumentException($"Node '{nodeId}' needs a node type.", nameof(typeId));
        }

        return typeId.Trim();
    }

    internal static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".graph", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".graph".Length].Trim();
        }

        return cleaned.Length == 0 ? "Graph" : cleaned;
    }
}

/// <summary>Result of <c>graph.list</c>.</summary>
public sealed record GraphListDto(string RootPath, IReadOnlyList<GraphSummaryDto> Graphs);

public sealed record GraphSummaryDto(
    string RelativePath,
    string Name,
    int NodeCount,
    int EdgeCount,
    string? Issue);

/// <summary>Full editing document served by <c>graph.get</c> and <c>graph.open</c>.</summary>
public sealed record GraphDocumentDto(
    string RelativePath,
    string Name,
    string DatabaseName,
    IReadOnlyList<GraphDocumentNodeDto> Nodes,
    IReadOnlyList<GraphEdgeKeyDto> Edges);

public sealed record GraphDocumentNodeDto(
    string Id,
    string Type,
    float X,
    float Y,
    Dictionary<string, object?>? Properties,
    IReadOnlyList<Engine.Core.Serialization.GraphPortDto> Inputs,
    IReadOnlyList<Engine.Core.Serialization.GraphPortDto> Outputs);

public sealed record GraphEdgeKeyDto(string From, string To);

/// <summary>Result of <c>graph.open</c>: document plus inline validation feedback.</summary>
public sealed record GraphOpenDto(GraphDocumentDto Graph, IReadOnlyList<GraphIssueDto> Issues);

public sealed record GraphIssueDto(
    string Severity,
    string Code,
    string Message,
    string? NodeId,
    string? PortId);

/// <summary>Result of <c>graph.validate</c>.</summary>
public sealed record GraphValidateDto(IReadOnlyList<GraphIssueDto> Issues);

/// <summary>Result of <c>graph.nodeTypes</c>.</summary>
public sealed record GraphNodeTypesDto(IReadOnlyList<NodeTypeCatalogDto> NodeTypes);

public sealed record NodeTypeCatalogDto(
    string Id,
    string DisplayName,
    string Category,
    string Description,
    IReadOnlyList<NodeTypePortDto> Inputs,
    IReadOnlyList<NodeTypePortDto> Outputs,
    IReadOnlyList<NodeTypePropertyDto> Properties);

/// <summary>Command input for <c>graph.save</c>.</summary>
public sealed class SaveGraphRequest
{
    public string? RelativePath { get; set; }
    public string? Name { get; set; }
    public string? DatabaseName { get; set; }
    public List<SaveGraphNodeRequest>? Nodes { get; set; }
    public List<SaveGraphEdgeRequest>? Edges { get; set; }
}

public sealed class SaveGraphNodeRequest
{
    public string? Id { get; set; }
    public string? Type { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public Dictionary<string, object?>? Properties { get; set; }

    /// <summary>Only used for node types without a registered descriptor.</summary>
    public List<NodeTypePortDto>? Inputs { get; set; }
    public List<NodeTypePortDto>? Outputs { get; set; }
}

public sealed class SaveGraphEdgeRequest
{
    public string? From { get; set; }
    public string? To { get; set; }
}
