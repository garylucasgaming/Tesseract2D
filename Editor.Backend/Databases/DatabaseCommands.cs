using System.Reflection;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Properties;
using Editor.Backend.Scenes;
using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Editor.Backend.Databases;

/// <summary>
/// Registers the seven approved database commands. The live container is always the
/// active scene's DatabaseManager, resolved through EditorSceneSession; the caller
/// only ever sees DTOs, and saving uses DatabaseSerializer.SaveDatabase with a
/// project-relative canonical path.
/// </summary>
public static class DatabaseCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Save-on-mutation seam for tools whose edits mutate a live database
    /// outside the database command surface — the tilemap tool's row-data edits
    /// and tag registrations run through the map commands. Takes the live
    /// instance rather than a name lookup: the database a map tool mutates is
    /// the one bound to the map, which the session manager may not have
    /// registered under that name. Reuses the exact save the database.*
    /// commands run after each row mutation (same canonical path, recovery
    /// backup, and verified reload), so there is one save mechanism rather
    /// than duplicated write logic. Immediate, not batch-deferred: a database
    /// serializes its own row state, which never depends on a command.batch's
    /// deferred tile-data-grid rebuild (the verification reload never replaces
    /// the live manager instance — the registry is consulted read-only during
    /// loads).
    /// </summary>
    internal static DatabaseSaveDto SaveDatabaseAsset(EditorSceneSession session, Database database)
        => new DatabaseToolService(session, new PropertySchemaService()).SaveInstance(database);

    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        PropertySchemaService? properties = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        var service = new DatabaseToolService(session, properties ?? new PropertySchemaService());

        RegisterRead(
            catalog,
            "database.list",
            "List Databases",
            Array.Empty<string>(),
            _ => JsonSerializer.SerializeToElement(service.List(), OutputOptions));

        RegisterRead(
            catalog,
            "database.describe",
            "Describe Database",
            new[] { "databaseName" },
            input => JsonSerializer.SerializeToElement(
                service.Describe(RequireName(input, "databaseName")),
                OutputOptions));

        RegisterWrite(
            catalog,
            "database.create",
            "Create Database",
            new[] { "name", "typeName" },
            input => JsonSerializer.SerializeToElement(
                service.Create(RequireName(input, "name"), RequireName(input, "typeName")),
                OutputOptions));

        RegisterWrite(
            catalog,
            "database.row.add",
            "Add Database Row",
            new[] { "databaseName" },
            input => JsonSerializer.SerializeToElement(
                service.AddRow(RequireName(input, "databaseName")),
                OutputOptions));

        RegisterWrite(
            catalog,
            "database.row.set",
            "Set Database Row Field",
            new[] { "databaseName", "assetId", "fieldName", "rawValue" },
            input => JsonSerializer.SerializeToElement(
                service.SetField(
                    RequireName(input, "databaseName"),
                    RequireName(input, "assetId"),
                    RequireName(input, "fieldName"),
                    input.Deserialize<SetRowRequest>(InputOptions)?.RawValue ?? string.Empty),
                OutputOptions));

        RegisterWrite(
            catalog,
            "database.row.remove",
            "Remove Database Row",
            new[] { "databaseName", "assetId" },
            input => JsonSerializer.SerializeToElement(
                service.RemoveRow(
                    RequireName(input, "databaseName"),
                    RequireName(input, "assetId")),
                OutputOptions));

        RegisterWrite(
            catalog,
            "database.save",
            "Save Database",
            new[] { "databaseName" },
            input => JsonSerializer.SerializeToElement(
                service.Save(RequireName(input, "databaseName")),
                OutputOptions));
    }

    private static void RegisterRead(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        Func<JsonElement, JsonElement> execute)
        => catalog.Register(
            CreateMetadata(id, title, required, "database:read", mutatesScene: false),
            (input, _) => execute(input));

    private static void RegisterWrite(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        Func<JsonElement, JsonElement> execute)
        => catalog.Register(
            CreateMetadata(id, title, required, "database:write", mutatesScene: true),
            (input, _) => execute(input));

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string permission,
        bool mutatesScene)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: mutatesScene ? new[] { EditorEventTypes.DatabaseChanged } : Array.Empty<string>(),
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: mutatesScene);

    private static string RequireName(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException($"'{propertyName}' cannot be blank.", propertyName);
        }

        return text.Trim();
    }

    private sealed class SetRowRequest
    {
        public string? RawValue { get; set; }
    }

    private sealed class DatabaseToolService
    {
        private readonly EditorSceneSession _session;
        private readonly PropertySchemaService _properties;

        public DatabaseToolService(EditorSceneSession session, PropertySchemaService properties)
        {
            _session = session;
            _properties = properties;
        }

        public DatabaseListDto List()
        {
            var manager = _session.RequireDatabaseManager();
            var rootPath = _session.RequireProjectRootPath();
            var databases = manager.Databases
                .OrderBy(database => database.Name, StringComparer.OrdinalIgnoreCase)
                .Select(database => new DatabaseSummaryDto(
                    database.Name,
                    database.ID.ToString("D"),
                    database.DatabaseType,
                    database.ComponentDatabase.Count,
                    RelativePath(rootPath, ResolvePath(database.Name).FullPath)))
                .ToArray();

            return new DatabaseListDto(
                rootPath,
                ProjectRelativePath(rootPath, _session.RequireDatabasesRootPath()),
                databases,
                DiscoverTypes());
        }

        public DatabaseDetailDto Describe(string databaseName)
        {
            var database = RequireDatabase(databaseName);
            var rootPath = _session.RequireProjectRootPath();
            var fields = DescribeFields(database.DatabaseType);
            var rows = database.ComponentDatabase.Values
                .OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.AssetID.ToString("D"), StringComparer.Ordinal)
                .Select(row => ToRowDto(row, fields))
                .ToArray();

            return new DatabaseDetailDto(
                database.Name,
                database.ID.ToString("D"),
                database.DatabaseType,
                RelativePath(rootPath, ResolvePath(database.Name).FullPath),
                fields,
                rows,
                DiscoverTypes());
        }

        public DatabaseDetailDto Create(string name, string typeName)
        {
            var type = RequireType(typeName);
            var manager = _session.RequireDatabaseManager();
            if (manager.Databases.Any(database => string.Equals(
                    database.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Database '{name}' already exists.");
            }

            var path = ResolvePath(name);
            if (File.Exists(path.FullPath))
            {
                throw new InvalidOperationException($"Database file '{path.RelativePath}' already exists.");
            }

            if (Activator.CreateInstance(type) is not DataComponent)
            {
                throw new InvalidOperationException($"Type '{type.FullName}' cannot be instantiated as a data row.");
            }

            var database = new Database
            {
                ID = Guid.NewGuid(),
                Name = name,
                DatabaseType = type.Name,
            };
            manager.Databases.Add(database);
            SaveVerified(database, path);
            return Describe(database.Name);
        }

        public DatabaseDetailDto AddRow(string databaseName)
        {
            var database = RequireDatabase(databaseName);
            var type = RequireType(database.DatabaseType);
            if (Activator.CreateInstance(type) is not DataComponent row)
            {
                throw new InvalidOperationException($"Type '{type.FullName}' cannot be instantiated as a data row.");
            }

            row.DisplayName = $"New {database.DatabaseType} Entry";
            if (database.ComponentDatabase.ContainsKey(row.AssetID))
            {
                throw new InvalidOperationException($"A row with AssetID '{row.AssetID}' already exists.");
            }

            database.ComponentDatabase.Add(row.AssetID, row);
            // Auto-save keeps the bound asset authoritative like the ruleset
            // tools; a later scene.activate reloads from disk, so unsaved rows
            // would be discarded.
            Save(database.Name);
            return Describe(database.Name);
        }

        public DatabaseDetailDto SetField(string databaseName, string assetId, string fieldName, string rawValue)
        {
            var database = RequireDatabase(databaseName);
            var row = RequireRow(database, assetId);
            var fields = DescribeFields(database.DatabaseType);
            if (!fields.Any(field => string.Equals(field.Name, fieldName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Field '{fieldName}' is not exposed on '{database.DatabaseType}'.");
            }

            if (string.Equals(fieldName, nameof(DataComponent.AssetID), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("AssetID is an identity field and cannot be edited.");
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

            // Auto-save keeps the bound asset authoritative like the ruleset
            // tools; a later scene.activate reloads from disk, so unsaved
            // edits would be discarded.
            Save(database.Name);
            return Describe(database.Name);
        }

        public DatabaseDetailDto RemoveRow(string databaseName, string assetId)
        {
            var database = RequireDatabase(databaseName);
            if (!Guid.TryParse(assetId, out var id) || !database.ComponentDatabase.ContainsKey(id))
            {
                throw new InvalidOperationException($"Unknown row AssetID '{assetId}' in database '{databaseName}'.");
            }

            database.ComponentDatabase.Remove(id);
            // Auto-save keeps the bound asset authoritative like the ruleset
            // tools; a later scene.activate reloads from disk, so the removed
            // row would otherwise reappear.
            Save(database.Name);
            return Describe(database.Name);
        }

        public DatabaseSaveDto Save(string databaseName)
        {
            var database = RequireDatabase(databaseName);
            var path = ResolvePath(database.Name);
            SaveVerified(database, path);
            return new DatabaseSaveDto(database.Name, path.RelativePath, database.ComponentDatabase.Count, true);
        }

        /// <summary>
        /// Same save as <see cref="Save"/>, for a live instance the caller already
        /// holds (the map tool's bound rows may come from a database the session
        /// manager did not register, so a name lookup would wrongly throw).
        /// </summary>
        public DatabaseSaveDto SaveInstance(Database database)
        {
            ArgumentNullException.ThrowIfNull(database);
            var path = ResolvePath(database.Name);
            SaveVerified(database, path);
            return new DatabaseSaveDto(database.Name, path.RelativePath, database.ComponentDatabase.Count, true);
        }

        private static IReadOnlyList<DatabaseTypeDto> DiscoverTypes()
            => DataComponentTypeDiscovery.DiscoverComponentTypes()
                .Select(type => new DatabaseTypeDto(type.Name, type.FullName ?? type.Name))
                .ToArray();

        private static Type RequireType(string typeName)
            => DataComponentTypeDiscovery.FindType(typeName)
                ?? throw new InvalidOperationException($"Unknown data component type '{typeName}'.");

        private IReadOnlyList<DatabaseFieldDto> DescribeFields(string databaseType)
        {
            var type = DataComponentTypeDiscovery.FindType(databaseType);
            var schema = _properties.GetSchema(type?.FullName ?? databaseType);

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

        private DatabaseRowDto ToRowDto(DataComponent row, IReadOnlyList<DatabaseFieldDto> fields)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in fields)
            {
                var value = _properties.GetValue(row, field.Name);
                values[field.Name] = value?.Value ?? string.Empty;
            }

            return new DatabaseRowDto(
                row.AssetID.ToString("D"),
                row.DisplayName ?? string.Empty,
                values);
        }

        private Database RequireDatabase(string databaseName)
            => _session.RequireDatabaseManager().Databases.FirstOrDefault(database =>
                string.Equals(database.Name, databaseName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Unknown database '{databaseName}'.");

        private static DataComponent RequireRow(Database database, string assetId)
        {
            if (!Guid.TryParse(assetId, out var id))
            {
                throw new InvalidOperationException($"Invalid row AssetID '{assetId}'.");
            }

            return database.GetComponent(id)
                ?? throw new InvalidOperationException($"Unknown row AssetID '{assetId}'.");
        }

        private (string FullPath, string RelativePath) ResolvePath(string databaseName)
        {
            var fileName = RequireSafeFileName(databaseName);
            var fullPath = Path.GetFullPath(Path.Combine(_session.RequireDatabasesRootPath(), $"{fileName}.database"));
            return (fullPath, RelativePath(_session.RequireProjectRootPath(), fullPath));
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

        private void SaveVerified(Database database, (string FullPath, string RelativePath) path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path.FullPath)!);
            // A lenient open that recovered this file left a record; back the
            // original bytes up as <file>.bak before the save overwrites it.
            _session.RecoveredLoads.PrepareSave(path.FullPath);
            DatabaseSerializer.SaveDatabase(database, path.FullPath);

            // Pass the session's registry: cross-file references re-wire in
            // the verification copy exactly as a real load would (null would
            // leave them dangling and weaken the round-trip check).
            var reloaded = DatabaseSerializer.LoadDatabase(path.FullPath, strict: true, _session.RequireDatabaseManager())
                ?? throw new InvalidOperationException($"Saved database '{path.RelativePath}' could not be reloaded.");
            if (reloaded.ComponentDatabase.Count != database.ComponentDatabase.Count ||
                database.ComponentDatabase.Any(row =>
                    !reloaded.ComponentDatabase.TryGetValue(row.Key, out var restored) ||
                    !string.Equals(restored.DisplayName, row.Value.DisplayName, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"Saved database '{path.RelativePath}' did not preserve row AssetID and DisplayName.");
            }
        }

        private static string RelativePath(string rootPath, string fullPath)
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(rootPath), Path.GetFullPath(fullPath));
            return relative.Replace('\\', '/');
        }

        private static string ProjectRelativePath(string rootPath, string absolutePath)
            => RelativePath(rootPath, absolutePath);
    }
}
