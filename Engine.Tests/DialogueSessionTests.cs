using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

public class DialogueSessionTests
{
    private sealed class DialogueRow : DataComponent
    {
        public override string DisplayName { get; set; } = string.Empty;

        public string Text { get; set; } = string.Empty;

        public string SpeakerName { get; set; } = string.Empty;
    }

    private static NodePort Port(string id, string type, NodePortDirection direction) => new()
    {
        Id = id,
        Name = id,
        Type = type,
        Direction = direction,
    };

    private static GraphNode Line(string id, Guid rowId)
    {
        var node = new GraphNode { Id = id, TypeId = DialogueSession.LineNodeType };
        node.Inputs.Add(Port("exec", "flow", NodePortDirection.Input));
        node.Outputs.Add(Port("exec", "flow", NodePortDirection.Output));
        node.Outputs.Add(Port("row", "data:string", NodePortDirection.Output));
        node.Properties[DialogueNodeProperties.DataIdKey] = rowId.ToString("D");
        return node;
    }

    private static GraphNode Choice(string id, int count)
    {
        var node = new GraphNode { Id = id, TypeId = DialogueSession.ChoiceNodeType };
        node.Inputs.Add(Port("exec", "flow", NodePortDirection.Input));
        node.Properties[DialogueNodeProperties.ChoiceCountKey] = count;
        for (var index = 0; index < count; index++)
            node.Outputs.Add(Port($"out{index}", "flow", NodePortDirection.Output));
        return node;
    }

    private static GraphNode End(string id)
    {
        var node = new GraphNode { Id = id, TypeId = DialogueSession.EndNodeType };
        node.Inputs.Add(Port("exec", "flow", NodePortDirection.Input));
        return node;
    }

    private static GraphEdge Edge(string fromKey, string toKey)
    {
        Assert.True(GraphEdge.TrySplitPortKey(fromKey, out var fromNode, out var fromPort));
        Assert.True(GraphEdge.TrySplitPortKey(toKey, out var toNode, out var toPort));
        return new GraphEdge { FromNode = fromNode, FromPort = fromPort, ToNode = toNode, ToPort = toPort };
    }

    [Fact]
    public void SessionStepsLineThenWaitsForChoice()
    {
        var rowId = Guid.NewGuid();
        var row = new DialogueRow { AssetID = rowId, DisplayName = "greeting", Text = "Hello", SpeakerName = "Guide" };
        var rows = new Dictionary<Guid, DataComponent> { [rowId] = row };

        var graph = new NodeGraph
        {
            Name = "Intro",
            DatabaseName = "DialogueLines",
            Nodes =
            {
                Line("line", rowId),
                Choice("choice", 2),
                End("left"),
                End("right"),
            },
            Edges =
            {
                Edge("line.exec", "choice.exec"),
                Edge("choice.out0", "left.exec"),
                Edge("choice.out1", "right.exec"),
            },
        };

        var session = new DialogueSession(graph, assetId => rows.TryGetValue(assetId, out var found) ? found : null);

        Assert.True(session.Start());
        Assert.Equal("line", session.CurrentNode!.Id);
        Assert.Same(row, session.CurrentRow);
        Assert.True(session.IsRunning);
        Assert.False(session.IsWaitingForChoice);

        // Choosing while a line is current is a no-op; a line cannot skip ahead.
        Assert.False(session.Choose(0));

        Assert.True(session.Advance());
        Assert.Equal("choice", session.CurrentNode!.Id);
        Assert.True(session.IsWaitingForChoice);
        Assert.Equal(2, session.ChoiceCount);

        Assert.True(session.Choose(1));
        Assert.Equal("right", session.CurrentNode!.Id);
        Assert.False(session.IsRunning);
        Assert.False(session.IsWaitingForChoice);
    }

    [Fact]
    public void ChoiceRejectsOutOfRangeIndex()
    {
        var graph = new NodeGraph
        {
            Name = "Choices",
            Nodes = { Choice("choice", 2), End("a"), End("b") },
            Edges = { Edge("choice.out0", "a.exec"), Edge("choice.out1", "b.exec") },
        };

        var session = new DialogueSession(graph);
        Assert.True(session.Start());
        Assert.True(session.IsWaitingForChoice);

        Assert.False(session.Choose(-1));
        Assert.False(session.Choose(2));
        Assert.Equal("choice", session.CurrentNode!.Id);

        Assert.True(session.Choose(0));
        Assert.Equal("a", session.CurrentNode!.Id);
    }

    [Fact]
    public void LineNodeWithChoicePortsWaitsForChoose()
    {
        // Choices live on the line node now: one flow output per row choice,
        // ports choice0..choiceN-1 (stamped by the editor from the row data).
        var line = Line("line", Guid.NewGuid());
        for (var index = 0; index < 2; index++)
        {
            line.Outputs.Add(Port(DialogueSession.ChoicePortId(index), "flow", NodePortDirection.Output));
        }

        var graph = new NodeGraph
        {
            Name = "Branching",
            Nodes = { line, End("a"), End("b") },
            Edges =
            {
                Edge("line.choice0", "a.exec"),
                Edge("line.choice1", "b.exec"),
            },
        };

        var session = new DialogueSession(graph);
        Assert.True(session.Start());
        Assert.True(session.IsRunning);
        Assert.True(session.IsWaitingForChoice);
        Assert.Equal(2, session.ChoiceCount);

        // A waiting line must not advance past its choices.
        Assert.False(session.Advance());
        Assert.Equal("line", session.CurrentNode!.Id);

        Assert.True(session.Choose(1));
        Assert.Equal("b", session.CurrentNode!.Id);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public void PlainLineNodeStillAdvancesThroughExec()
    {
        var graph = new NodeGraph
        {
            Name = "Plain",
            Nodes = { Line("line", Guid.NewGuid()), End("end") },
            Edges = { Edge("line.exec", "end.exec") },
        };

        var session = new DialogueSession(graph);
        Assert.True(session.Start());
        Assert.False(session.IsWaitingForChoice);
        Assert.Equal(0, session.ChoiceCount);

        Assert.True(session.Advance());
        Assert.Equal("end", session.CurrentNode!.Id);
    }

    [Fact]
    public void DialogueEvaluatorsRunThroughGraphEvaluator()
    {
        var graph = new NodeGraph
        {
            Name = "Evaluated",
            Nodes = { Line("line", Guid.NewGuid()), End("end") },
            Edges = { Edge("line.exec", "end.exec") },
        };

        var result = GraphEvaluator.Evaluate(graph);

        Assert.Contains("line", result.ExecutedNodes);
        Assert.Contains("end", result.ExecutedNodes);
        Assert.True(result.TryGetOutput("line", "row", out var rowToken));
        Assert.False(string.IsNullOrWhiteSpace(Convert.ToString(rowToken)));
    }

    [Fact]
    public void OnEnterTripleIsReadFromJsonLikeProperties()
    {
        var properties = new Dictionary<string, object?>
        {
            [DialogueNodeProperties.OnEnterKey] = new Dictionary<string, object?>
            {
                ["targetGameObjectId"] = Guid.NewGuid().ToString("D"),
                ["targetComponentTypeName"] = "DialogueUI",
                ["methodName"] = "Refresh",
            },
        };

        Assert.True(DialogueNodeProperties.TryReadOnEnter(properties, out var binding));
        Assert.Equal("DialogueUI", binding.TargetComponentTypeName);
        Assert.Equal("Refresh", binding.MethodName);
        Assert.NotEqual(Guid.Empty, binding.TargetGameObjectId);
    }
}
