using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.IO;
using System.Linq;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Stepped dialogue runner. Bind a <c>.graph</c> asset key whose nodes use
    /// the <c>dialogue.line</c> / <c>dialogue.choice</c> / <c>dialogue.end</c>
    /// node types and whose <c>DatabaseName</c> points at a
    /// <see cref="DataComponent"/> database. Nothing ticks this component: the
    /// game calls <see cref="Start"/>, reads <see cref="CurrentLine"/> /
    /// <see cref="CurrentRow"/>, then calls <see cref="Advance"/> or
    /// <see cref="Choose"/> from its own UI. <see cref="OnNodeEntered"/> fires
    /// after every node transition, following the inspector GameEvent triple.
    /// </summary>
    public class DialogueRunnerComponent : GameComponent
    {
        private DialogueSession? _session;

        [Graph]
        [HelpBox(".graph asset key relative to the project's Graphs folder, e.g. \"dialogue/intro\".")]
        public string GraphPath { get; set; } = string.Empty;

        /// <summary>Fired after each node is entered; read the accessors below from the target method.</summary>
        public GameEvent OnNodeEntered { get; set; } = new GameEvent();

        [HideInInspector]
        public DataComponent? CurrentRow => _session?.CurrentRow;

        [HideInInspector]
        public string CurrentNodeId => _session?.CurrentNode?.Id ?? string.Empty;

        [HideInInspector]
        public string CurrentNodeType => _session?.CurrentNode?.TypeId ?? string.Empty;

        [HideInInspector]
        public bool IsRunning => _session?.IsRunning ?? false;

        [HideInInspector]
        public bool IsWaitingForChoice => _session?.IsWaitingForChoice ?? false;

        [HideInInspector]
        public int ChoiceCount => _session?.ChoiceCount ?? 0;

        [HideInInspector]
        public string LastError => _session?.LastError ?? string.Empty;

        /// <summary>Convenience accessor for the default <see cref="DialogueLineDataComponent"/> row type.</summary>
        [HideInInspector]
        public string CurrentLine => (CurrentRow as DialogueLineDataComponent)?.Text ?? string.Empty;

        [HideInInspector]
        public string CurrentSpeaker => (CurrentRow as DialogueLineDataComponent)?.SpeakerName ?? string.Empty;

        [HideInInspector]
        public float CurrentDisplayDuration => (CurrentRow as DialogueLineDataComponent)?.DisplayDuration ?? 0f;

        /// <summary>Loads the bound graph and enters its first node.</summary>
        public bool Start()
        {
            _session = BuildSession();
            if (_session is null)
                return false;

            return _session.Start();
        }

        /// <summary>Starts at an explicit node id instead of the graph's entry node.</summary>
        public bool StartAt(string nodeId)
        {
            _session = BuildSession();
            if (_session is null)
                return false;

            return _session.Start(nodeId);
        }

        /// <summary>Moves the current line node through its flow output.</summary>
        public bool Advance() => _session?.Advance() ?? false;

        /// <summary>Picks branch <paramref name="index"/> of a waiting choice node.</summary>
        public bool Choose(int index) => _session?.Choose(index) ?? false;

        public void Stop() => _session?.Stop();

        private DialogueSession? BuildSession()
        {
            var scene = gameObject?.ContextScene;
            if (!TryGetGraph(out var graph, scene?.Context) || graph is null)
            {
                Log.Warning($"[Dialogue] No runnable graph for '{GraphPath}'.");
                return null;
            }

            var database = ResolveDatabase(scene, graph.DatabaseName);
            if (database is null && !string.IsNullOrWhiteSpace(graph.DatabaseName))
            {
                Log.Warning($"[Dialogue] Database '{graph.DatabaseName}' was not found; rows will be unresolved.");
            }

            return new DialogueSession(
                graph,
                rowResolver: assetId => database?.GetComponent(assetId),
                targetResolver: targetId => scene?.Entities?.Find(targetId),
                nodeEntered: (_, _) => OnNodeEntered?.Invoke());
        }

        private bool TryGetGraph(out NodeGraph? graph, IEngineContext? context)
        {
            graph = string.IsNullOrWhiteSpace(GraphPath)
                ? null
                : NodeGraph.TryLoad(GraphPath, context);
            return graph is not null;
        }

        private static Engine.Core.Collections.Database? ResolveDatabase(GameScene? scene, string databaseName)
        {
            if (scene?.Database?.Databases is null || string.IsNullOrWhiteSpace(databaseName))
                return null;

            var cleanName = Path.GetFileNameWithoutExtension(databaseName.Trim());
            return scene.Database.Databases.FirstOrDefault(database =>
                       string.Equals(database.Name.Trim(), cleanName, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(database.Name.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }
}
