using Editor.Backend.Databases;
using Editor.Backend.Graphs;
using Editor.Backend.Properties;
using Editor.Backend.Scenes;
using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Editor.Backend.Dialogue;

/// <summary>
/// Backs the dialogue tool: reuses <see cref="GraphToolService"/> for graph
/// asset I/O/validation (including per-instance <c>dialogue.choice</c> ports)
/// and adds database binding, row listings and the row schema read/write path
/// shared with the database tool.
/// </summary>
public sealed class DialogueToolService
{
    private const string SampleDatabaseFileName = "DialogueLines.database";

    private readonly EditorSceneSession _session;
    private readonly GraphToolService _graphs;
    private readonly PropertySchemaService _properties;

    public DialogueToolService(EditorSceneSession session, PropertySchemaService? properties = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _properties = properties ?? new PropertySchemaService();
        _graphs = new GraphToolService(session);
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
        var opened = _graphs.Open(relativePath);
        return new DialogueOpenDto(opened.Graph, opened.Issues);
    }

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
            .Select(field => new DialogueFieldValueDto(
                field.Name,
                field.DisplayName,
                field.Kind,
                field.TypeName,
                field.AllowedValues,
                _properties.GetValue(row, field.Name)?.Value ?? string.Empty))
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
    {
        var clean = Path.GetFileNameWithoutExtension(databaseName.Trim());
        return _session.RequireDatabaseManager().Databases.FirstOrDefault(database =>
                   string.Equals(database.Name.Trim(), clean, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(database.Name.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException($"Unknown database '{databaseName}'.");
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
