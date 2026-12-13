using Editor.Backend.Databases;
using Editor.Backend.Graphs;
using Editor.Backend.Properties;
using Editor.Backend.Scenes;
using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Editor.Backend.Dialogue;

/// <summary>
/// Backs the dialogue tool: reuses <see cref="GraphToolService"/> for graph
/// asset I/O/validation (deriving a line node's per-choice flow ports from the
/// <c>Choices</c> list on its bound row), migrates legacy
/// <c>dialogue.choice</c> nodes into row choices on open, and adds database
/// binding, row listings and the row schema read/write path shared with the
/// database tool.
/// </summary>
public sealed class DialogueToolService
{
    private const string SampleDatabaseFileName = "DialogueLines.database";

    private const string LegacyChoiceNodeType = "dialogue.choice";

    private const string LineNodeType = "dialogue.line";

    private static readonly Regex LegacyChoicePortPattern = new("^out\\d+$", RegexOptions.Compiled);

    private static readonly Regex ChoicePortPattern = new("^choice\\d+$", RegexOptions.Compiled);

    private readonly EditorSceneSession _session;
    private readonly GraphToolService _graphs;
    private readonly PropertySchemaService _properties;

    public DialogueToolService(EditorSceneSession session, PropertySchemaService? properties = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _properties = properties ?? new PropertySchemaService();
        _graphs = new GraphToolService(session)
        {
            // Line nodes carry one flow output per Choices entry on the row
            // their dataId binds to; ports are derived from the row, never
            // stored as node properties.
            DynamicOutputProvider = DeriveLineChoicePorts,
        };
    }

    public DialogueListDto List()
    {
        var list = _graphs.List();
        var graphs = new List<DialogueGraphSummaryDto>();

        foreach (var summary in list.Graphs)
        {
            GraphDocumentDto document;
            try
            {
                document = _graphs.Get(summary.RelativePath);
            }
            catch (Exception)
            {
                continue;
            }

            if (!document.Nodes.Any(node =>
                    node.Type.StartsWith("dialogue.", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            graphs.Add(new DialogueGraphSummaryDto(
                summary.RelativePath,
                summary.Name,
                summary.NodeCount,
                summary.EdgeCount,
                document.DatabaseName,
                summary.Issue));
        }

        return new DialogueListDto(list.RootPath, graphs);
    }

    public DialogueOpenDto Open(string relativePath)
    {
        var fullPath = _graphs.ResolveGraphFilePath(relativePath);
        var graph = GraphSerializer.Load(fullPath);

        // Legacy dialogue.choice nodes convert into Choices on the connected
        // line's row and per-choice flow ports on the line node. The migrated
        // graph and database are persisted here so the DB append happens
        // exactly once; a second open finds no choice nodes and changes
        // nothing (idempotent).
        var migrationIssues = MigrateLegacyChoiceNodes(graph);
        if (migrationIssues.Count > 0)
        {
            GraphSerializer.Save(graph, fullPath);
            foreach (var issue in migrationIssues)
            {
                Log.Warning($"[DialogueTool] Migration on '{relativePath}': {issue.Message}", source: "DialogueTool", category: "Dialogue");
            }
        }

        var issues = _graphs.ValidateGraph(graph).Issues.ToList();
        issues.AddRange(migrationIssues);
        return new DialogueOpenDto(_graphs.ToDocument(relativePath, graph), issues);
    }

    /// <summary>
    /// Converts legacy <c>dialogue.choice</c> nodes into choices on the
    /// connected line's row: the choice's branch count is appended to that
    /// row's <c>Choices</c> list, the choice's outgoing <c>out{i}</c> edges are
    /// rewired to the line's per-choice <c>choice{i}</c> ports, and the node is
    /// deleted. Legacy choice nodes stored no per-branch text, so appended
    /// entries start empty and the report says so; the choice node's own
    /// <c>dataId</c> (prompt row) and <c>onEnter</c> properties are dropped.
    /// Nodes that cannot map cleanly (no single line predecessor, no bound
    /// database, or an unresolvable row) are left in place with a warning, so
    /// an already-migrated graph re-opens with no changes — the migration is
    /// idempotent.
    /// </summary>
    private List<GraphIssueDto> MigrateLegacyChoiceNodes(NodeGraph graph)
    {
        var issues = new List<GraphIssueDto>();
        var database = string.IsNullOrWhiteSpace(graph.DatabaseName)
            ? null
            : TryGetDatabase(graph.DatabaseName);
        var dirtyDatabases = new HashSet<Database>();

        var pending = graph.Nodes
            .Where(node => string.Equals(node.TypeId, LegacyChoiceNodeType, StringComparison.OrdinalIgnoreCase))
            .ToList();
        while (pending.Count > 0)
        {
            var remaining = new List<GraphNode>();
            foreach (var choice in pending)
            {
                if (TryMigrateChoiceNode(graph, choice, database, dirtyDatabases, out var issue))
                {
                    issues.Add(issue);
                    continue;
                }

                remaining.Add(choice);
                issues.Add(issue);
            }

            // A pass that converted nothing cannot make progress: the leftover
            // choice nodes are unmappable (reported above) and must not loop.
            if (remaining.Count == pending.Count)
            {
                break;
            }

            pending = remaining;
        }

        foreach (var dirty in dirtyDatabases)
        {
            SaveVerified(dirty);
        }

        return issues;
    }

    private bool TryMigrateChoiceNode(
        NodeGraph graph,
        GraphNode choice,
        Database? database,
        HashSet<Database> dirtyDatabases,
        out GraphIssueDto issue)
    {
        issue = MigrationIssue(string.Empty, choice.Id);

        var predecessor = SingleLinePredecessor(graph, choice);
        if (predecessor is null)
        {
            issue = MigrationIssue(
                $"Choice node '{choice.Id}' could not be migrated: it needs exactly one incoming edge from a dialogue.line node. Rewire it to a line and re-open, or delete it.",
                choice.Id);
            return false;
        }

        if (!DialogueNodeProperties.TryGetDataId(predecessor.Properties, out var rowId) || rowId == Guid.Empty)
        {
            issue = MigrationIssue(
                $"Choice node '{choice.Id}' could not be migrated: line '{predecessor.Id}' has no bound row (dataId).",
                choice.Id);
            return false;
        }

        var row = database?.GetComponent(rowId);
        if (row is null)
        {
            issue = MigrationIssue(
                $"Choice node '{choice.Id}' could not be migrated: row '{rowId.ToString("D")}' was not found in database '{graph.DatabaseName}'.",
                choice.Id);
            return false;
        }

        var count = DialogueNodeProperties.TryReadChoiceCount(choice.Properties, out var declared)
            ? declared
            : Math.Max(1, choice.Outputs.Count(port => LegacyChoicePortPattern.IsMatch(port.Id)));

        var existingChoices = ReadRowChoices(row) ?? new List<string>();
        if (!TryAppendRowChoices(row, count))
        {
            issue = MigrationIssue(
                $"Choice node '{choice.Id}' could not be migrated: row type '{row.GetType().Name}' has no writable Choices list.",
                choice.Id);
            return false;
        }

        dirtyDatabases.Add(database!);

        // Branches keep their target by index: choice.out{i} → line.choice{i}.
        var rewired = new List<GraphEdge>();
        var droppedEdges = new List<GraphEdge>();
        foreach (var edge in graph.Edges.Where(candidate =>
                     string.Equals(candidate.FromNode, choice.Id, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            graph.Edges.Remove(edge);
            var match = Regex.Match(edge.FromPort, "^out(\\d+)$", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                droppedEdges.Add(edge);
                continue;
            }

            rewired.Add(new GraphEdge
            {
                FromNode = predecessor.Id,
                FromPort = DialogueSession.ChoicePortId(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)),
                ToNode = edge.ToNode,
                ToPort = edge.ToPort,
            });
        }

        graph.Edges.AddRange(rewired);

        var incoming = graph.Edges.Where(candidate =>
            string.Equals(candidate.ToNode, choice.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var edge in incoming)
        {
            graph.Edges.Remove(edge);
        }

        graph.Nodes.Remove(choice);
        StampLineChoicePorts(predecessor, ReadRowChoices(row) ?? existingChoices);

        var notes = new List<string>();
        if (droppedEdges.Count > 0)
        {
            notes.Add($"{droppedEdges.Count} outgoing edge(s) with non-branch source ports");
        }

        if (choice.Properties.ContainsKey(DialogueNodeProperties.DataIdKey) ||
            choice.Properties.ContainsKey(DialogueNodeProperties.OnEnterKey))
        {
            notes.Add("the choice node's dataId (prompt row) and onEnter properties");
        }

        var dropped = notes.Count > 0 ? $" Dropped: {string.Join("; ", notes)}." : string.Empty;
        issue = MigrationIssue(
            $"Migrated choice node '{choice.Id}' into {count} choice(s) on row '{row.DisplayName ?? rowId.ToString("D")}' of '{predecessor.Id}'. Legacy choice nodes stored no per-branch text, so the new choices are blank — label them in the database.{dropped}",
            predecessor.Id);
        return true;
    }

    private static GraphNode? SingleLinePredecessor(NodeGraph graph, GraphNode choice)
    {
        var incoming = graph.EdgesInto(choice.Id).ToList();
        if (incoming.Count != 1)
        {
            return null;
        }

        var predecessor = graph.FindNode(incoming[0].FromNode);
        return predecessor is not null &&
               string.Equals(predecessor.TypeId, LineNodeType, StringComparison.OrdinalIgnoreCase)
            ? predecessor
            : null;
    }

    /// <summary>Refreshes a line node's per-choice flow ports from row data.</summary>
    private static void StampLineChoicePorts(GraphNode line, IReadOnlyList<string> choices)
    {
        line.Outputs.RemoveAll(port => ChoicePortPattern.IsMatch(port.Id));
        for (var index = 0; index < choices.Count; index++)
        {
            var text = choices[index];
            line.Outputs.Add(new NodePort
            {
                Id = DialogueSession.ChoicePortId(index),
                Name = string.IsNullOrWhiteSpace(text) ? $"Choice {index + 1}" : text,
                Type = "flow",
                Direction = NodePortDirection.Output,
            });
        }
    }

    /// <summary>
    /// DynamicOutputProvider hook: a line node bound to a row renders one flow
    /// output per entry on that row's <c>Choices</c> list. Port ids are index
    /// stable (<c>choice0..choiceN-1</c>), so editing choice text in the
    /// database only renames the ports; removing entries leaves stale edges
    /// for validation to report.
    /// </summary>
    private IEnumerable<NodePort>? DeriveLineChoicePorts(NodeGraph graph, GraphNode node)
    {
        if (!string.Equals(node.TypeId, LineNodeType, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(graph.DatabaseName) ||
            !DialogueNodeProperties.TryGetDataId(node.Properties, out var rowId) ||
            rowId == Guid.Empty)
        {
            return null;
        }

        var row = TryGetDatabase(graph.DatabaseName)?.GetComponent(rowId);
        if (row is null)
        {
            return null;
        }

        var choices = ReadRowChoices(row);
        if (choices is null || choices.Count == 0)
        {
            return null;
        }

        return choices.Select((text, index) => new NodePort
        {
            Id = DialogueSession.ChoicePortId(index),
            Name = string.IsNullOrWhiteSpace(text) ? $"Choice {index + 1}" : text,
            Type = "flow",
            Direction = NodePortDirection.Output,
        });
    }

    /// <summary>Reads a row's <c>Choices</c> string list; null when the row type has none.</summary>
    private static IReadOnlyList<string>? ReadRowChoices(DataComponent row)
    {
        if (row is DialogueLineDataComponent line)
        {
            return line.Choices;
        }

        var property = row.GetType().GetProperty("Choices", BindingFlags.Public | BindingFlags.Instance);
        if (property?.GetValue(row) is not IList list)
        {
            return null;
        }

        var texts = new List<string>(list.Count);
        foreach (var item in list)
        {
            texts.Add(item as string ?? Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return texts;
    }

    private static bool TryAppendRowChoices(DataComponent row, int count)
    {
        if (row is DialogueLineDataComponent line)
        {
            for (var index = 0; index < count; index++)
            {
                line.Choices.Add(string.Empty);
            }

            return true;
        }

        var property = row.GetType().GetProperty("Choices", BindingFlags.Public | BindingFlags.Instance);
        if (property is null || !property.CanWrite || property.GetValue(row) is not IList list)
        {
            return false;
        }

        for (var index = 0; index < count; index++)
        {
            list.Add(string.Empty);
        }

        return true;
    }

    private static GraphIssueDto MigrationIssue(string message, string nodeId) => new(
        "warning",
        "choiceMigration",
        message,
        nodeId,
        null);

    public string Save(SaveGraphRequest request) => _graphs.Save(request);

    public GraphValidateDto Validate(string relativePath) => _graphs.Validate(relativePath);

    public DialogueNodeTypesDto NodeTypes()
        => new(_graphs.NodeTypes().NodeTypes
            .Where(nodeType => nodeType.Id.StartsWith("dialogue.", StringComparison.OrdinalIgnoreCase))
            .ToArray());

    public DialogueDatabasesDto Databases()
    {
        var databases = _session.RequireDatabaseManager().Databases
            .Where(database => DataComponentTypeDiscovery.FindType(database.DatabaseType) is not null)
            .OrderBy(database => database.Name, StringComparer.OrdinalIgnoreCase)
            .Select(database => new DialogueDatabaseDto(
                database.Name,
                database.DatabaseType,
                database.ComponentDatabase.Count))
            .ToArray();

        return new DialogueDatabasesDto(databases);
    }

    public DialogueRowsDto Rows(string databaseName)
    {
        var database = RequireDatabase(databaseName);
        return new DialogueRowsDto(database.Name, ToRows(database));
    }

    public DialogueRowSchemaDto RowSchema(string databaseName, string assetId)
    {
        var database = RequireDatabase(databaseName);
        var row = RequireRow(database, assetId);
        return ToRowSchema(database, row);
    }

    public DialogueRowSchemaDto SetField(string databaseName, string assetId, string fieldName, string rawValue)
    {
        var database = RequireDatabase(databaseName);
        var row = RequireRow(database, assetId);

        if (string.Equals(fieldName, nameof(DataComponent.AssetID), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("AssetID is an identity field and cannot be edited.");
        }

        var field = DescribeFields(database).FirstOrDefault(candidate =>
            string.Equals(candidate.Name, fieldName, StringComparison.OrdinalIgnoreCase));
        if (field is null)
        {
            throw new InvalidOperationException(
                $"Field '{fieldName}' is not exposed on '{database.DatabaseType}'.");
        }

        var identity = row.AssetID;
        if (!_properties.TrySetValue(row, fieldName, rawValue, out var error))
        {
            throw new InvalidOperationException(error);
        }

        if (row.AssetID != identity)
        {
            row.AssetID = identity;
            throw new InvalidOperationException("AssetID cannot be changed by a field edit.");
        }

        SaveVerified(database);
        return ToRowSchema(database, row);
    }

    /// <summary>
    /// Copies the tool's shipped <c>DialogueLines.database</c> sample into the
    /// project's Databases folder (when absent) and registers it with the live
    /// database manager. Explicit command, never automatic.
    /// </summary>
    public DialogueSampleDatabaseDto CreateSampleDatabase()
    {
        const string databaseName = "DialogueLines";
        var manager = _session.RequireDatabaseManager();
        var fullPath = Path.Combine(_session.RequireDatabasesRootPath(), SampleDatabaseFileName);

        var existing = manager.Databases.FirstOrDefault(database =>
            string.Equals(database.Name, databaseName, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            if (!File.Exists(fullPath))
            {
                var sample = ResolveSampleDatabasePath()
                    ?? throw new InvalidOperationException(
                        "The shipped dialogue sample database could not be found.");
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.Copy(sample, fullPath);
            }

            var before = manager.RecoveryReports.Count;
            existing = manager.LoadDatabase(fullPath)
                ?? throw new InvalidOperationException(
                    $"Sample database '{SampleDatabaseFileName}' could not be loaded.");
            var newReports = manager.RecoveryReports.Skip(before).ToList();
            if (newReports.Count > 0)
            {
                _session.RecoveredLoads.Retain(newReports);
                foreach (var report in newReports)
                {
                    Log.Warning(
                        $"[DialogueTool] '{report.SourcePath}' loaded with {report.Notes.Count} recovery note(s); the original file will be backed up as '<file>.bak' before its next save.",
                        source: "DialogueTool",
                        category: "Database");
                }
            }
        }

        var relativePath = Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath)
            .Replace('\\', '/');
        return new DialogueSampleDatabaseDto(
            existing.Name,
            existing.ComponentDatabase.Count,
            relativePath);
    }

    private static IReadOnlyList<DialogueRowDto> ToRows(Database database)
        => database.ComponentDatabase.Values
            .OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.AssetID.ToString("D"), StringComparer.Ordinal)
            .Select(row => new DialogueRowDto(row.AssetID.ToString("D"), row.DisplayName ?? string.Empty))
            .ToArray();

    private DialogueRowSchemaDto ToRowSchema(Database database, DataComponent row)
    {
        var fields = DescribeFields(database)
            .Select(field =>
            {
                var value = _properties.GetValue(row, field.Name);
                var token = value?.Value ?? string.Empty;
                // String list collections (e.g. Choices) round-trip as
                // comma-separated text: show the items, not the count token
                // GetValue emits for collections, so the schema panel edits
                // what the author typed.
                if (value is not null &&
                    string.Equals(value.Kind, PropertySchemaKinds.Collection, StringComparison.Ordinal) &&
                    value.Items is { Count: > 0 } items)
                {
                    token = string.Join(", ", items);
                }

                return new DialogueFieldValueDto(
                    field.Name,
                    field.DisplayName,
                    field.Kind,
                    field.TypeName,
                    field.AllowedValues,
                    token);
            })
            .ToArray();

        return new DialogueRowSchemaDto(
            database.Name,
            row.AssetID.ToString("D"),
            row.DisplayName ?? string.Empty,
            fields);
    }

    private IReadOnlyList<DatabaseFieldDto> DescribeFields(Database database)
    {
        var type = DataComponentTypeDiscovery.FindType(database.DatabaseType);
        var schema = _properties.GetSchema(type?.FullName ?? database.DatabaseType);

        return schema.Fields
            .Where(field => field.Browsable && !field.ReadOnly)
            .Select(field => new DatabaseFieldDto(
                field.Name,
                field.DisplayName,
                field.Kind,
                field.TypeName,
                field.AllowedValues ?? Array.Empty<string>()))
            .ToArray();
    }

    private Database RequireDatabase(string databaseName)
        => TryGetDatabase(databaseName)
           ?? throw new InvalidOperationException($"Unknown database '{databaseName}'.");

    private Database? TryGetDatabase(string databaseName)
    {
        var clean = Path.GetFileNameWithoutExtension(databaseName.Trim());
        return _session.RequireDatabaseManager().Databases.FirstOrDefault(database =>
                   string.Equals(database.Name.Trim(), clean, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(database.Name.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static DataComponent RequireRow(Database database, string assetId)
    {
        if (!Guid.TryParse(assetId, out var id))
        {
            throw new InvalidOperationException($"Invalid row AssetID '{assetId}'.");
        }

        return database.GetComponent(id)
               ?? throw new InvalidOperationException($"Unknown row AssetID '{assetId}'.");
    }

    private void SaveVerified(Database database)
    {
        var fileName = RequireSafeFileName(database.Name);
        var fullPath = Path.Combine(_session.RequireDatabasesRootPath(), $"{fileName}.database");
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        // A lenient open that recovered this file left a record; back the
        // original bytes up as <file>.bak before the save overwrites it.
        _session.RecoveredLoads.PrepareSave(fullPath);
        DatabaseSerializer.SaveDatabase(database, fullPath);

        // Pass the session's registry: cross-file references re-wire in the
        // verification copy exactly as a real load would (null would leave
        // them dangling and weaken the round-trip check).
        var reloaded = DatabaseSerializer.LoadDatabase(fullPath, strict: true, _session.RequireDatabaseManager())
            ?? throw new InvalidOperationException($"Saved database '{database.Name}' could not be reloaded.");
        if (reloaded.ComponentDatabase.Count != database.ComponentDatabase.Count ||
            database.ComponentDatabase.Any(row =>
                !reloaded.ComponentDatabase.TryGetValue(row.Key, out var restored) ||
                !string.Equals(restored.DisplayName, row.Value.DisplayName, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"Saved database '{database.Name}' did not preserve row AssetID and DisplayName.");
        }
    }

    private static string RequireSafeFileName(string databaseName)
    {
        var name = databaseName.Trim();
        if (name.Length == 0 || name == "." || name == ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\'))
        {
            throw new ArgumentException($"Database name '{databaseName}' is not a valid file name.", nameof(databaseName));
        }

        return name;
    }

    private static string? ResolveSampleDatabasePath()
    {
        var deployed = Path.Combine(
            AppContext.BaseDirectory,
            "Tools",
            "builtins",
            "dialogue-editor",
            "sample",
            SampleDatabaseFileName);
        if (File.Exists(deployed))
        {
            return deployed;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
        {
            var source = Path.Combine(
                directory.FullName,
                "Engine.Frontend",
                "tools",
                "builtins",
                "dialogue-editor",
                "sample",
                SampleDatabaseFileName);
            if (File.Exists(source))
            {
                return source;
            }
        }

        return null;
    }
}
