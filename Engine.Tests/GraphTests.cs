using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Xunit;

namespace Engine.Tests;

public class GraphTests
{
    private sealed class GraphSchemaSampleComponent : GameComponent
    {
        [Graph]
        public string GraphPath = "";
    }
    private static NodePort Port(string id, string type, NodePortDirection direction, bool required = false) => new()
    {
        Id = id,
        Name = id,
        Type = type,
        Direction = direction,
        Required = required,
    };

    private static GraphNode Node(string id, string typeId, float x = 0f, float y = 0f) => new()
    {
        Id = id,
        TypeId = typeId,
        X = x,
        Y = y,
    };

    private static GraphEdge Edge(string fromKey, string toKey)
    {
        Assert.True(GraphEdge.TrySplitPortKey(fromKey, out var fromNode, out var fromPort));
        Assert.True(GraphEdge.TrySplitPortKey(toKey, out var toNode, out var toPort));
        return new GraphEdge { FromNode = fromNode, FromPort = fromPort, ToNode = toNode, ToPort = toPort };
    }

    /// <summary>source.number --value--> echo (unconnected exec input = entry).</summary>
    private static NodeGraph BuildEchoGraph(string message, float number)
    {
        var source = NumberNode("src", number);
        var echo = EchoNode("echo");
        echo.Properties["message"] = message;

        return new NodeGraph
        {
            Name = "EchoGraph",
            Nodes = { source, echo },
            Edges = { Edge("src.value", "echo.value") },
        };
    }

    private static GraphNode EchoNode(string id, float x = 0f, float y = 0f)
    {
        var node = Node(id, SampleNodeEvaluators.EchoType, x, y);
        node.Inputs.Add(Port("exec", "flow", NodePortDirection.Input));
        node.Inputs.Add(Port("value", "data:number", NodePortDirection.Input));
        node.Outputs.Add(Port("exec", "flow", NodePortDirection.Output));
        node.Outputs.Add(Port("out", "data:number", NodePortDirection.Output));
        return node;
    }

    private static GraphNode NumberNode(string id, float value)
    {
        var node = Node(id, SampleNodeEvaluators.NumberType);
        node.Outputs.Add(Port("value", "data:number", NodePortDirection.Output));
        node.Properties["value"] = value;
        return node;
    }

    // --- evaluation ---------------------------------------------------------

    [Fact]
    public void EvaluatorRunsEntryNodesInOrder()
    {
        var graph = new NodeGraph
        {
            Name = "Order",
            Nodes = { EchoNode("a"), EchoNode("b") },
        };

        var result = GraphEvaluator.Evaluate(graph);

        Assert.Equal(new[] { "a", "b" }, result.ExecutedNodes);
    }

    [Fact]
    public void EvaluatorPullsDataInputsFromUpstreamNodes()
    {
        var result = GraphEvaluator.Evaluate(BuildEchoGraph("Pulled", 7f));

        Assert.Contains("echo", result.ExecutedNodes);
        Assert.True(result.TryGetOutput("echo", "out", out var echoed));
        Assert.Equal(7f, Convert.ToSingle(echoed));
    }

    [Fact]
    public void EvaluatorFollowsFlowContinuations()
    {
        var graph = new NodeGraph
        {
            Name = "Flow",
            Nodes = { EchoNode("first"), EchoNode("second", x: 100f) },
            Edges = { Edge("first.exec", "second.exec") },
        };

        var result = GraphEvaluator.Evaluate(graph);

        Assert.Equal(new[] { "first", "second" }, result.ExecutedNodes);
    }

    [Fact]
    public void EvaluatorThrowsOnExecutionCycle()
    {
        // An entry feeds the a<->b loop; the back-edge from b re-enters a
        // while a is still on the execution stack. (A loop with no entry is
        // unreachable — the editor validator flags that case instead.)
        var entry = EchoNode("entry");
        var graph = new NodeGraph
        {
            Name = "Cycle",
            Nodes = { entry, EchoNode("a", x: 100f), EchoNode("b", x: 200f) },
            Edges =
            {
                Edge("entry.exec", "a.exec"),
                Edge("a.exec", "b.exec"),
                Edge("b.exec", "a.exec"),
            },
        };

        Assert.Throws<InvalidOperationException>(() => GraphEvaluator.Evaluate(graph));
    }

    [Fact]
    public void EvaluatorSkipsUnknownNodeTypesWithoutThrowing()
    {
        var graph = new NodeGraph { Name = "Unknown", Nodes = { Node("a", "consumer.notRegistered") } };

        var result = GraphEvaluator.Evaluate(graph);

        Assert.Empty(result.ExecutedNodes);
    }

    [Fact]
    public void PortTypesFollowCompatibilityRules()
    {
        Assert.True(NodeGraph.ArePortTypesCompatible("data:number", "data:number"));
        Assert.False(NodeGraph.ArePortTypesCompatible("data:number", "data:string"));
        Assert.True(NodeGraph.ArePortTypesCompatible("any", "data:string"));
        Assert.True(NodeGraph.ArePortTypesCompatible("data:*", "data:number"));
        Assert.False(NodeGraph.ArePortTypesCompatible("flow", "data:number"));
    }

    [Fact]
    public void SchemaBuilderMapsGraphAttributeToGraphWidgetAndReference()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(GraphSchemaSampleComponent));
        var field = Assert.Single(schema.Fields, candidate => candidate.Name == "GraphPath");

        Assert.Equal("graph", field.Widget);
        Assert.NotNull(field.References);
        Assert.Equal(typeof(NodeGraph).FullName, field.References!.AssetType);
    }

    // --- serialization ------------------------------------------------------

    [Fact]
    public void SerializerRoundTripsGraph()
    {
        var graph = BuildEchoGraph("RoundTrip", 2.5f);
        graph.DatabaseName = "DialogueLines";
        graph.Nodes[0].X = 40f;
        graph.Nodes[0].Y = -12f;
        graph.Nodes[1].Inputs[1].Required = true;

        var path = Path.Combine(Path.GetTempPath(), $"graph-test-{Guid.NewGuid():N}.graph");
        try
        {
            GraphSerializer.Save(graph, path);
            var loaded = GraphSerializer.Load(path);

            Assert.Equal("EchoGraph", loaded.Name);
            Assert.Equal("DialogueLines", loaded.DatabaseName);
            Assert.Equal(2, loaded.Nodes.Count);
            Assert.Equal(SampleNodeEvaluators.EchoType, loaded.Nodes[1].TypeId);
            Assert.Equal(40f, loaded.Nodes[0].X);
            Assert.Equal(-12f, loaded.Nodes[0].Y);
            Assert.True(loaded.Nodes[1].Inputs[1].Required);
            Assert.Equal("src.value", $"{loaded.Edges[0].FromNode}.{loaded.Edges[0].FromPort}");
            Assert.Equal("echo.value", $"{loaded.Edges[0].ToNode}.{loaded.Edges[0].ToPort}");

            // The round-tripped graph still evaluates through the samples.
            var result = GraphEvaluator.Evaluate(loaded);
            Assert.True(result.TryGetOutput("echo", "out", out var echoed));
            Assert.Equal(2.5f, Convert.ToSingle(echoed));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRejectsNewerVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"graph-test-{Guid.NewGuid():N}.graph");
        try
        {
            File.WriteAllText(path, "Version: 999\nName: future\n");

            Assert.ThrowsAny<Exception>(() => GraphSerializer.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerSkipsMalformedEdges()
    {
        var path = Path.Combine(Path.GetTempPath(), $"graph-test-{Guid.NewGuid():N}.graph");
        try
        {
            File.WriteAllText(path, """
                Version: 1
                Name: BrokenEdges
                Nodes:
                  - Id: a
                    Type: sample.echo
                    Inputs:
                      - Id: exec
                        Name: exec
                        Type: flow
                Edges:
                  - From: a.exec
                    To: noDot
                """);

            var graph = GraphSerializer.Load(path);

            Assert.Single(graph.Nodes);
            Assert.Empty(graph.Edges);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
