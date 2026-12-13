using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Reads the dialogue node property contract: <c>dataId</c> (a database row
    /// Guid), <c>choiceCount</c> (int) and <c>onEnter</c> (GameEvent triple).
    /// Values may arrive as plain .NET objects from YAML or as
    /// <see cref="JsonElement"/> values from the editor command bridge, so the
    /// helpers coerce both shapes.
    /// </summary>
    public static class DialogueNodeProperties
    {
        public const string DataIdKey = "dataId";

        public const string ChoiceCountKey = "choiceCount";

        public const string OnEnterKey = "onEnter";

        public static bool TryGetDataId(IReadOnlyDictionary<string, object?> properties, out Guid assetId)
        {
            assetId = Guid.Empty;
            return TryGetProperty(properties, DataIdKey, out var raw) && TryConvertGuid(raw, out assetId);
        }

        public static int ReadChoiceCount(IReadOnlyDictionary<string, object?> properties, int fallback = 2)
        {
            if (!TryReadChoiceCount(properties, out var count))
                return ClampChoiceCount(fallback);

            return count;
        }

        public static bool TryReadChoiceCount(IReadOnlyDictionary<string, object?> properties, out int count)
        {
            count = 0;
            if (!TryGetProperty(properties, ChoiceCountKey, out var raw))
                return false;

            count = ClampChoiceCount(ReadInt(raw, 2));
            return true;
        }

        public static int ClampChoiceCount(int value) => Math.Clamp(value, 1, 16);

        public static bool TryReadOnEnter(
            IReadOnlyDictionary<string, object?> properties,
            out DialogueEventBinding binding)
        {
            binding = default!;
            if (!TryGetProperty(properties, OnEnterKey, out var raw))
                return false;

            var fields = ReadObject(raw);
            if (fields is null)
                return false;

            var method = ReadString(Find(fields, "methodName"), string.Empty);
            if (string.IsNullOrWhiteSpace(method))
                return false;

            binding = new DialogueEventBinding
            {
                TargetGameObjectId = TryConvertGuid(Find(fields, "targetGameObjectId"), out var targetId)
                    ? targetId
                    : Guid.Empty,
                TargetComponentTypeName = ReadString(Find(fields, "targetComponentTypeName"), string.Empty),
                MethodName = method,
            };
            return true;
        }

        public static bool TryConvertGuid(object? raw, out Guid value)
        {
            value = Guid.Empty;

            if (raw is null)
                return false;

            if (raw is Guid guid)
            {
                value = guid;
                return true;
            }

            if (raw is JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.String)
                    return Guid.TryParse(element.GetString(), out value);
                return false;
            }

            if (raw is string text)
                return Guid.TryParse(text, out value);

            return false;
        }

        public static int ReadInt(object? raw, int fallback)
        {
            if (raw is null)
                return fallback;

            if (raw is JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
                    return number;
                if (element.ValueKind == JsonValueKind.String &&
                    int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
                return fallback;
            }

            try
            {
                return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        public static string ReadString(object? raw, string fallback)
        {
            if (raw is null)
                return fallback;

            if (raw is JsonElement element)
            {
                return element.ValueKind switch
                {
                    JsonValueKind.String => element.GetString() ?? fallback,
                    JsonValueKind.Number => element.GetRawText(),
                    JsonValueKind.True => bool.TrueString,
                    JsonValueKind.False => bool.FalseString,
                    _ => fallback,
                };
            }

            return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? fallback;
        }

        private static bool TryGetProperty(
            IReadOnlyDictionary<string, object?> properties,
            string key,
            out object? value)
        {
            value = null;
            if (properties is null)
                return false;

            if (properties.TryGetValue(key, out value))
                return true;

            foreach (var pair in properties)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }

            return false;
        }

        private static Dictionary<string, object?>? ReadObject(object? raw)
        {
            if (raw is JsonElement element && element.ValueKind == JsonValueKind.Object)
            {
                var jsonFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in element.EnumerateObject())
                    jsonFields[property.Name] = property.Value;
                return jsonFields;
            }

            if (raw is IDictionary dictionary)
            {
                var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (entry.Key is string key)
                        fields[key] = entry.Value;
                }
                return fields;
            }

            if (raw is IEnumerable<KeyValuePair<string, object?>> pairs)
                return pairs.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

            return null;
        }

        private static object? Find(IReadOnlyDictionary<string, object?> fields, string key)
        {
            if (fields.TryGetValue(key, out var value))
                return value;

            foreach (var pair in fields)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            }

            return null;
        }
    }

    /// <summary>A serialized GameEvent triple read from a dialogue node property.</summary>
    public sealed class DialogueEventBinding
    {
        public Guid TargetGameObjectId { get; set; } = Guid.Empty;

        public string TargetComponentTypeName { get; set; } = string.Empty;

        public string MethodName { get; set; } = string.Empty;
    }

    /// <summary>
    /// Stepped dialogue walk over a <see cref="NodeGraph"/>. This is the runtime
    /// engine behind <see cref="ECS.Components.DialogueRunnerComponent"/>: it
    /// enters one node at a time, exposes the referenced database row, and only
    /// moves when the caller asks (<see cref="Advance"/> or
    /// <see cref="Choose"/>) — never per frame. Node types follow the
    /// <c>dialogue.line</c> / <c>dialogue.end</c> contract — choices live on the
    /// line's row and surface as per-choice flow outputs; the separate
    /// <c>dialogue.choice</c> node type was removed from the editor palette and
    /// is supported here only as a legacy reader for un-migrated graphs. Rows
    /// resolve through the supplied database lookup.
    /// </summary>
    public sealed class DialogueSession
    {
        public const string LineNodeType = "dialogue.line";

        public const string ChoiceNodeType = "dialogue.choice";

        public const string EndNodeType = "dialogue.end";

        /// <summary>
        /// Id prefix of a line node's per-choice flow outputs. The editor stamps
        /// one <c>choice{i}</c> port per <c>Choices</c> entry on the bound row;
        /// ids are index-stable so editing choice text never rewrites edges.
        /// </summary>
        public const string ChoicePortPrefix = "choice";

        public static string ChoicePortId(int index) => $"{ChoicePortPrefix}{index}";

        private readonly NodeGraph _graph;
        private readonly Func<Guid, DataComponent?>? _rowResolver;
        private readonly Func<Guid, GameObject?>? _targetResolver;
        private readonly Action<GraphNode, DataComponent?>? _nodeEntered;
        private readonly Dictionary<string, GameEvent> _boundEvents = new(StringComparer.OrdinalIgnoreCase);

        public DialogueSession(
            NodeGraph graph,
            Func<Guid, DataComponent?>? rowResolver = null,
            Func<Guid, GameObject?>? targetResolver = null,
            Action<GraphNode, DataComponent?>? nodeEntered = null)
        {
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            _rowResolver = rowResolver;
            _targetResolver = targetResolver;
            _nodeEntered = nodeEntered;
        }

        public NodeGraph Graph => _graph;

        public GraphNode? CurrentNode { get; private set; }

        public DataComponent? CurrentRow { get; private set; }

        public bool IsRunning { get; private set; }

        public bool IsWaitingForChoice { get; private set; }

        public int ChoiceCount { get; private set; }

        public string LastError { get; private set; } = string.Empty;

        /// <summary>
        /// Enters the graph's entry node (or <paramref name="startNodeId"/> when
        /// supplied). Returns false when the graph has no runnable node.
        /// </summary>
        public bool Start(string? startNodeId = null)
        {
            LastError = string.Empty;

            var node = string.IsNullOrWhiteSpace(startNodeId)
                ? FindEntryNode()
                : _graph.FindNode(startNodeId);

            if (node is null)
            {
                LastError = string.IsNullOrWhiteSpace(startNodeId)
                    ? $"Graph '{_graph.Name}' has no start node."
                    : $"Graph '{_graph.Name}' has no node '{startNodeId}'.";
                Log.Warning($"[Dialogue] {LastError}");
                Stop();
                return false;
            }

            Enter(node);
            return true;
        }

        /// <summary>Moves a line node through its flow output. No-op while a choice waits.</summary>
        public bool Advance()
        {
            if (!IsRunning || IsWaitingForChoice || CurrentNode is null)
                return false;

            if (string.Equals(CurrentNode.TypeId, EndNodeType, StringComparison.OrdinalIgnoreCase))
            {
                IsRunning = false;
                return false;
            }

            var flowOutput = CurrentNode.Outputs.FirstOrDefault(port => port.IsFlow);
            return MoveThrough(flowOutput?.Id ?? "exec");
        }

        /// <summary>
        /// Picks one branch of a waiting node: a legacy <c>dialogue.choice</c>
        /// node (ports <c>out{i}</c>) or a line node with per-choice flow
        /// outputs (ports <c>choice{i}</c>).
        /// </summary>
        public bool Choose(int index)
        {
            if (!IsRunning || !IsWaitingForChoice || CurrentNode is null)
                return false;

            if (index < 0 || index >= ChoiceCount)
            {
                Log.Warning($"[Dialogue] Choice {index} is out of range (0..{ChoiceCount - 1}) on node '{CurrentNode.Id}'.");
                return false;
            }

            var isLegacyChoice = string.Equals(CurrentNode.TypeId, ChoiceNodeType, StringComparison.OrdinalIgnoreCase);
            var portId = isLegacyChoice ? $"out{index}" : ChoicePortId(index);
            if (CurrentNode.FindPort(NodePortDirection.Output, portId) is null)
            {
                LastError = $"Node '{CurrentNode.Id}' has no choice output '{portId}'.";
                Log.Warning($"[Dialogue] {LastError}");
                return false;
            }

            IsWaitingForChoice = false;
            return MoveThrough(portId);
        }

        public void Stop()
        {
            IsRunning = false;
            IsWaitingForChoice = false;
        }

        private void Enter(GraphNode node)
        {
            CurrentNode = node;
            CurrentRow = null;
            ChoiceCount = 0;
            IsWaitingForChoice = false;
            LastError = string.Empty;

            if (DialogueNodeProperties.TryGetDataId(node.Properties, out var assetId))
                CurrentRow = _rowResolver?.Invoke(assetId);

            InvokeOnEnter(node);
            _nodeEntered?.Invoke(node, CurrentRow);

            if (string.Equals(node.TypeId, EndNodeType, StringComparison.OrdinalIgnoreCase))
            {
                IsRunning = false;
            }
            else if (string.Equals(node.TypeId, LineNodeType, StringComparison.OrdinalIgnoreCase))
            {
                // A line node whose row carries Choices carries one flow output
                // per choice (choice0..choiceN-1, stamped by the editor from the
                // row data); the runner then waits for Choose(index) instead of
                // continuing through exec. Ports on the node are the runtime
                // authority — they were derived from the row at save time.
                ChoiceCount = node.Outputs.Count(port =>
                    port.IsFlow &&
                    port.Id.StartsWith(ChoicePortPrefix, StringComparison.OrdinalIgnoreCase));
                IsRunning = true;
                IsWaitingForChoice = ChoiceCount > 0;
            }
            else if (string.Equals(node.TypeId, ChoiceNodeType, StringComparison.OrdinalIgnoreCase))
            {
                ChoiceCount = ResolveChoiceCount(node);
                IsRunning = true;
                IsWaitingForChoice = true;
            }
            else
            {
                IsRunning = false;
                LastError = $"Unsupported dialogue node type '{node.TypeId}' on node '{node.Id}'.";
                Log.Warning($"[Dialogue] {LastError}");
            }
        }

        private bool MoveThrough(string outputPortId)
        {
            if (CurrentNode is null)
                return false;

            var edge = _graph.EdgesOutOf(CurrentNode.Id, outputPortId).FirstOrDefault();
            if (edge is null)
            {
                IsRunning = false;
                return false;
            }

            var target = _graph.FindNode(edge.ToNode);
            if (target is null)
            {
                LastError = $"Edge from '{CurrentNode.Id}.{outputPortId}' references missing node '{edge.ToNode}'.";
                Log.Warning($"[Dialogue] {LastError}");
                IsRunning = false;
                return false;
            }

            Enter(target);
            return true;
        }

        private GraphNode? FindEntryNode()
        {
            foreach (var node in _graph.Nodes)
            {
                foreach (var port in node.Inputs)
                {
                    if (!port.IsFlow)
                        continue;

                    var connected = _graph.EdgesInto(node.Id)
                        .Any(edge => string.Equals(edge.ToPort, port.Id, StringComparison.OrdinalIgnoreCase));
                    if (!connected)
                        return node;
                }
            }

            return _graph.Nodes.FirstOrDefault();
        }

        private int ResolveChoiceCount(GraphNode node)
        {
            var propertyCount = DialogueNodeProperties.TryReadChoiceCount(node.Properties, out var declared)
                ? declared
                : 0;
            var portCount = node.Outputs.Count(port =>
                port.Id.StartsWith("out", StringComparison.OrdinalIgnoreCase));
            var count = propertyCount > 0 ? propertyCount : portCount;
            return DialogueNodeProperties.ClampChoiceCount(count > 0 ? count : 2);
        }

        private void InvokeOnEnter(GraphNode node)
        {
            if (!DialogueNodeProperties.TryReadOnEnter(node.Properties, out var binding))
                return;

            if (!_boundEvents.TryGetValue(node.Id, out var gameEvent))
            {
                gameEvent = new GameEvent
                {
                    TargetGameObject = _targetResolver?.Invoke(binding.TargetGameObjectId),
                    TargetComponentTypeName = binding.TargetComponentTypeName,
                    MethodName = binding.MethodName,
                };
                _boundEvents[node.Id] = gameEvent;
            }

            gameEvent.Invoke();
        }
    }

    /// <summary>
    /// Registers the dialogue node evaluators so the same node types also run
    /// through <see cref="GraphEvaluator"/> for one-shot graph evaluation. The
    /// stepped <see cref="DialogueSession"/> remains the interactive path:
    /// <c>dialogue.say</c> continues through its exec output, while
    /// <c>dialogue.choice</c> takes its first branch.
    /// </summary>
    public static class DialogueNodeEvaluators
    {
        public static void RegisterInto(NodeEvaluatorRegistry registry)
        {
            ArgumentNullException.ThrowIfNull(registry);
            registry.Register(new LineEvaluator());
            registry.Register(new ChoiceEvaluator());
            registry.Register(new EndEvaluator());
        }

        private sealed class LineEvaluator : INodeEvaluator
        {
            public string NodeType => DialogueSession.LineNodeType;

            public void Evaluate(NodeEvaluationContext context)
            {
                context.Outputs["row"] = ReadRowToken(context.Node.Properties);
                // One-shot evaluation takes the first choice branch when the
                // line carries per-choice outputs; the stepped DialogueSession
                // is the interactive path that waits for Choose(index).
                var choicePort = context.Node.Outputs.FirstOrDefault(port =>
                    port.IsFlow &&
                    port.Id.StartsWith(DialogueSession.ChoicePortPrefix, StringComparison.OrdinalIgnoreCase));
                context.ContinueThrough(choicePort?.Id ?? "exec");
            }
        }

        private sealed class ChoiceEvaluator : INodeEvaluator
        {
            public string NodeType => DialogueSession.ChoiceNodeType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var count = DialogueNodeProperties.ClampChoiceCount(
                    DialogueNodeProperties.ReadChoiceCount(context.Node.Properties));
                context.Outputs["choiceCount"] = count;
                context.Outputs["row"] = ReadRowToken(context.Node.Properties);
                if (count > 0)
                    context.ContinueThrough("out0");
            }
        }

        private sealed class EndEvaluator : INodeEvaluator
        {
            public string NodeType => DialogueSession.EndNodeType;

            public void Evaluate(NodeEvaluationContext context)
            {
                // Terminal node: nothing to produce or continue through.
            }
        }

        private static string ReadRowToken(IReadOnlyDictionary<string, object?> properties)
            => DialogueNodeProperties.TryGetDataId(properties, out var assetId)
                ? assetId.ToString("D")
                : string.Empty;
    }
}
