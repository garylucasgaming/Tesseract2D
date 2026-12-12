using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One <c>.graph</c> asset: a set of typed nodes connected by edges.
    /// Engine-owned and project-shared; the graph editor tool writes these and
    /// runtime systems load them by asset key.
    /// </summary>
    public sealed class GraphDataDto
    {
        public int Version { get; set; } = GraphSerializer.FormatVersion;

        public string Name { get; set; } = string.Empty;

        /// <summary>Optional database asset key this graph's rows resolve against.</summary>
        public string DatabaseName { get; set; } = string.Empty;

        public List<GraphNodeDto> Nodes { get; set; } = new();

        public List<GraphEdgeDto> Edges { get; set; } = new();
    }

    public sealed class GraphNodeDto
    {
        public string Id { get; set; } = string.Empty;

        /// <summary>Node-type id shared with the editor descriptor and the runtime evaluator.</summary>
        public string Type { get; set; } = string.Empty;

        public float X { get; set; }

        public float Y { get; set; }

        public List<GraphPortDto> Inputs { get; set; } = new();

        public List<GraphPortDto> Outputs { get; set; } = new();

        public Dictionary<string, object?> Properties { get; set; } = new();
    }

    public sealed class GraphPortDto
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Type { get; set; } = "any";

        public bool Required { get; set; }
    }

    /// <summary>Endpoints are combined <c>"nodeId.portId"</c> keys.</summary>
    public sealed class GraphEdgeDto
    {
        public string From { get; set; } = string.Empty;

        public string To { get; set; } = string.Empty;
    }

    public static class GraphSerializer
    {
        /// <summary>Pinned Graph schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(NodeGraph graph, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(graph);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A graph file path is required.", nameof(absoluteFilePath));

            var dto = new GraphDataDto { Name = graph.Name, DatabaseName = graph.DatabaseName };

            foreach (var node in graph.Nodes)
            {
                var nodeDto = new GraphNodeDto
                {
                    Id = node.Id,
                    Type = node.TypeId,
                    X = node.X,
                    Y = node.Y,
                    Properties = new Dictionary<string, object?>(node.Properties),
                };

                foreach (var port in node.Inputs)
                {
                    nodeDto.Inputs.Add(ToPortDto(port));
                }

                foreach (var port in node.Outputs)
                {
                    nodeDto.Outputs.Add(ToPortDto(port));
                }

                dto.Nodes.Add(nodeDto);
            }

            foreach (var edge in graph.Edges)
            {
                dto.Edges.Add(new GraphEdgeDto
                {
                    From = $"{edge.FromNode}.{edge.FromPort}",
                    To = $"{edge.ToNode}.{edge.ToPort}",
                });
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[GraphSerializer] Saved graph '{dto.Name}' to {absoluteFilePath}");
        }

        public static NodeGraph Load(string absoluteFilePath)
        {
            return Load(absoluteFilePath, out _);
        }

        /// <summary>
        /// Loads a graph and reports the on-disk format version it declared
        /// (already validated against this build). NoiseGraphSerializer
        /// re-asserts the guard on the .noise load path.
        /// </summary>
        public static NodeGraph Load(string absoluteFilePath, out int version)
        {
            version = GraphSerializer.FormatVersion;

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A graph file path is required.", nameof(absoluteFilePath));

            if (!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Graph file not found: {absoluteFilePath}", absoluteFilePath);

            GraphDataDto? dto;
            using (var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<GraphDataDto>(reader);
            }

            if (dto is null)
                throw new InvalidOperationException($"[GraphSerializer] '{absoluteFilePath}' did not contain a graph.");

            SerializationVersion.Validate(dto.Version, "Graph", absoluteFilePath);
            version = dto.Version;

            var graph = new NodeGraph { Name = dto.Name, DatabaseName = dto.DatabaseName ?? string.Empty };

            foreach (var nodeDto in dto.Nodes ?? new List<GraphNodeDto>())
            {
                var node = new GraphNode
                {
                    Id = nodeDto.Id,
                    TypeId = nodeDto.Type,
                    X = nodeDto.X,
                    Y = nodeDto.Y,
                    Properties = nodeDto.Properties is null
                        ? new Dictionary<string, object?>()
                        : new Dictionary<string, object?>(nodeDto.Properties),
                };

                foreach (var port in nodeDto.Inputs ?? new List<GraphPortDto>())
                {
                    node.Inputs.Add(ToPort(port, NodePortDirection.Input));
                }

                foreach (var port in nodeDto.Outputs ?? new List<GraphPortDto>())
                {
                    node.Outputs.Add(ToPort(port, NodePortDirection.Output));
                }

                graph.Nodes.Add(node);
            }

            foreach (var edgeDto in dto.Edges ?? new List<GraphEdgeDto>())
            {
                if (!GraphEdge.TrySplitPortKey(edgeDto.From, out var fromNode, out var fromPort) ||
                    !GraphEdge.TrySplitPortKey(edgeDto.To, out var toNode, out var toPort))
                {
                    Log.Warning($"[GraphSerializer] '{absoluteFilePath}' has a malformed edge '{edgeDto.From}' -> '{edgeDto.To}'; skipping.");
                    continue;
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

        private static GraphPortDto ToPortDto(NodePort port) => new()
        {
            Id = port.Id,
            Name = port.Name,
            Type = port.Type,
            Required = port.Required,
        };

        private static NodePort ToPort(GraphPortDto dto, NodePortDirection direction) => new()
        {
            Id = dto.Id,
            Name = dto.Name,
            Type = dto.Type,
            Direction = direction,
            Required = dto.Required,
        };
    }
}
