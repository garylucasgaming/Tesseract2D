using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    public class DatabaseDataDTO
    {
        public int Version { get; set; } = DatabaseSerializer.FormatVersion;

        public string ID
        {
            get; set;
        }
        public string DataType
        {
            get; set;
        }
        public string Name
        {
            get; set;
        }
        // Key: Human-readable Name String, Value: Serialized component field/property map
        public Dictionary<string, Dictionary<string, object>> DataEntries { get; set; } = new Dictionary<string, Dictionary<string, object>>();

        // Registered tag names (the tag palette). Legacy YAML without this
        // field loads with an empty list.
        public List<string> Tags { get; set; } = new List<string>();
    }

    public static class DatabaseSerializer
    {
        /// <summary>Pinned Database schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void SaveDatabase(Database db, string absoluteFilePath)
        {
            var databaseDto = BuildDto(db);

            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, databaseDto);
            }
        }

        /// <summary>
        /// Serializes a database to a YAML string (in-memory round-trips, e.g.
        /// Database.Clone and tests).
        /// </summary>
        public static string SaveDatabaseToString(Database db)
        {
            var databaseDto = BuildDto(db);

            using(var writer = new StringWriter())
            {
                Serializer.Serialize(writer, databaseDto);
                return writer.ToString();
            }
        }

        /// <summary>
        /// Diagnostic: logged once per session when TESSERACT2D_RECOVERY=0 so
        /// a bisect run is self-documenting without spamming per load.
        /// </summary>
        private static bool _recoveryDisabledLogged;

        private static void LogRecoveryDisabledOnce()
        {
            if(_recoveryDisabledLogged)
                return;

            _recoveryDisabledLogged = true;
            Log.Info(
                "[Recovery] recovery disabled (TESSERACT2D_RECOVERY=0); loads stay lenient, but no recovery reports are produced.",
                source: "DatabaseSerializer",
                category: "serialization");
        }

        /// <summary>
        /// Lenient load that also reports any recovery it performed (including a
        /// placeholder database for an unresolved DataType). The report carries
        /// the file's ORIGINAL bytes (read before the parse) so the editor can
        /// back the file up before a later save overwrites it. The recovery
        /// notes are the same strings this loader logs via <see cref="Log"/>.
        /// Null report when the load recovered nothing.
        /// </summary>
        public static Database? LoadDatabase(string absoluteFilePath, bool strict, out LoadRecoveryReport? recovery, IDatabaseRegistry? databaseRegistry = null)
        {
            recovery = null;

            // Diagnostic bisect switch: with TESSERACT2D_RECOVERY=0 no
            // original-bytes read, no note capture and no report construction
            // happen; the load itself stays LENIENT (same rules, same result).
            if(!DiagnosticSwitches.LoadRecovery)
            {
                LogRecoveryDisabledOnce();
                return LoadDatabase(absoluteFilePath, strict, databaseRegistry);
            }

            if(!File.Exists(absoluteFilePath))
            {
                return LoadDatabase(absoluteFilePath, strict, databaseRegistry);
            }

            byte[] originalBytes = File.ReadAllBytes(absoluteFilePath);
            var (database, notes) = LoadRecoveryCapture.Run(() => LoadDatabase(absoluteFilePath, strict, databaseRegistry));

            // Only a load that produced a database can later be overwritten by a
            // save of that database.
            if(database != null && notes.Count > 0)
            {
                recovery = new LoadRecoveryReport(absoluteFilePath, originalBytes, notes);
            }

            return database;
        }

        public static Database? LoadDatabase(string absoluteFilePath, bool strict = false, IDatabaseRegistry? databaseRegistry = null)
        {
            if(!File.Exists(absoluteFilePath))
            {
                Log.Error($"[DatabaseSerializer] File not found: {absoluteFilePath}");
                return null;
            }

            using(var reader = File.OpenText(absoluteFilePath))
            {
                var dto = Deserializer.Deserialize<DatabaseDataDTO>(reader);
                SerializationVersion.Validate(dto.Version, "Database", absoluteFilePath);

                return CreateFromDto(dto, strict, absoluteFilePath, databaseRegistry);
            }
        }

        /// <summary>
        /// Deserializes a database from a YAML string produced by
        /// SaveDatabaseToString (in-memory round-trips, e.g. Database.Clone).
        /// </summary>
        public static Database? LoadDatabaseFromString(string yaml, bool strict = false, string sourceName = "<in-memory>", IDatabaseRegistry? databaseRegistry = null)
        {
            using(var reader = new StringReader(yaml))
            {
                var dto = Deserializer.Deserialize<DatabaseDataDTO>(reader);
                SerializationVersion.Validate(dto.Version, "Database", sourceName);

                return CreateFromDto(dto, strict, sourceName, databaseRegistry);
            }
        }

        private static DatabaseDataDTO BuildDto(Database db)
        {
            var databaseDto = new DatabaseDataDTO()
            {
                ID = db.ID.ToString(),
                DataType = db.DatabaseType,
                Name = db.Name,
                Tags = db.Tags != null ? new List<string>(db.Tags) : new List<string>()
            };

            foreach(var kvp in db.ComponentDatabase)
            {
                var component = kvp.Value;

                // 1. Export the component fields/properties into its dictionary map
                var exportedProperties = ComponentSerializer.ExportComponent(component);

                // 2. CRITICAL: Inject the AssetID explicitly inside the property block so it saves as a property field
                exportedProperties["AssetID"] = component.AssetID.ToString();

                // 3. Clean up the DisplayName to act as a valid, readable YAML key title
                string entryKey = string.IsNullOrWhiteSpace(component.DisplayName)
                    ? "UnnamedEntry"
                    : component.DisplayName.Replace(" ", ""); // Strips spaces (e.g. "Water Tile" -> "WaterTile")

                // 4. Collision Guard: If multiple items share a name, append an incremental counter
                // so YamlDotNet doesn't crash on duplicate keys.
                string uniqueKey = entryKey;
                int counter = 1;
                while(databaseDto.DataEntries.ContainsKey(uniqueKey))
                {
                    uniqueKey = $"{entryKey}_{counter++}";
                }

                databaseDto.DataEntries[uniqueKey] = exportedProperties;
            }

            return databaseDto;
        }

        private static Database CreateFromDto(DatabaseDataDTO dto, bool strict, string sourceName, IDatabaseRegistry? databaseRegistry = null)
        {
            Guid databaseId;
            if(!Guid.TryParse(dto.ID, out databaseId))
            {
                if(strict)
                {
                    throw new InvalidOperationException($"[DatabaseSerializer] Database '{dto.Name}' has an invalid ID '{dto.ID}' in '{sourceName}'.");
                }

                Log.Warning($"[DatabaseSerializer] Database '{dto.Name}' has an invalid ID '{dto.ID}'. Generating a recovery GUID.");
                databaseId = Guid.NewGuid();
            }

            var dataBase = new Database
            {
                ID = databaseId,
                DatabaseType = dto.DataType,
                Name = dto.Name
            };

            // Registered tag palette; legacy files without the field stay empty.
            if(dto.Tags != null)
            {
                foreach(var tag in dto.Tags)
                {
                    if(!string.IsNullOrWhiteSpace(tag))
                        dataBase.Tags.Add(tag);
                }
            }

            Log.Info($"[DatabaseSerializer] Loading YAML Database of type: {dataBase.DatabaseType}");

            // Look up the component type definition once for the entire file using TypeResolver.
            // The file path pins the project: when several projects' gameplay
            // assemblies are loaded in one process, the row type resolves
            // against the database file's own project instead of being
            // reported ambiguous.
            string typeName = dataBase.DatabaseType;
            Type? compType = Engine.Core.Utilities.TypeResolver.FindType(
                typeName,
                typeof(DataComponent),
                Engine.Core.Utilities.TypeResolver.FindContextAssemblyForPath(sourceName));

            if(compType == null)
            {
                if(strict)
                {
                    throw new InvalidOperationException($"[DatabaseSerializer] Unknown database type '{typeName}' in '{sourceName}'.");
                }

                Log.Warning($"[DatabaseSerializer] Database '{dataBase.Name}' has an unresolved DataType '{typeName}' in '{sourceName}'. Keeping a placeholder database with its raw entries for a later re-resolve.");
                dataBase.IsPlaceholder = true;
                if(dto.DataEntries != null)
                {
                    foreach(var pendingEntry in dto.DataEntries)
                    {
                        dataBase.PendingDataEntries[pendingEntry.Key] = pendingEntry.Value;
                    }
                }
                return dataBase;
            }

            var entries = dto.DataEntries ?? new Dictionary<string, Dictionary<string, object>>();
            ImportRows(dataBase, entries, compType, strict, sourceName, databaseRegistry);

            return dataBase;
        }

        /// <summary>
        /// Imports the serialized rows into the database, then re-wires
        /// database-row references (DatabaseReference / DataReference) in a
        /// second pass once every row exists.
        /// </summary>
        private static void ImportRows(Database database, Dictionary<string, Dictionary<string, object>> entries, Type compType, bool strict, string sourceName, IDatabaseRegistry? databaseRegistry = null)
        {
            var importedRows = new List<(DataComponent Row, Dictionary<string, object> PropertyMap)>();
            // Uniqueness guard: AssetIDs are the database's primary keys, so a
            // duplicate would silently overwrite the row imported earlier under
            // the same ID (data loss on import).
            var seenAssetIds = new HashSet<Guid>();

            // Process the homogeneous data rows
            foreach(var compKvp in entries)
            {
                string entryTitle = compKvp.Key;
                var propertyMap = compKvp.Value;

                Guid assetGuid = Guid.Empty;
                bool assetGuidFound = false;

                if(propertyMap.TryGetValue("AssetID", out object? idObj) && idObj != null)
                {
                    if(Guid.TryParse(idObj.ToString(), out assetGuid) && assetGuid != Guid.Empty)
                    {
                        assetGuidFound = true;
                    }
                }

                if(!assetGuidFound)
                {
                    if(strict)
                    {
                        throw new InvalidOperationException($"[DatabaseSerializer] Entry '{entryTitle}' in '{sourceName}' has a missing or invalid AssetID.");
                    }

                    Log.Warning($"[DatabaseSerializer] Entry '{entryTitle}' was missing a valid internal 'AssetID'. Automatically generating a recovery GUID.");
                    assetGuid = Guid.NewGuid();
                }

                // Uniqueness validation: every entry must carry a unique,
                // nonempty AssetID. Strict loads fail loudly; lenient loads
                // recover with a fresh GUID so the row is not lost, and log an
                // Error (captured as a recovery note) instead of overwriting.
                if(!seenAssetIds.Add(assetGuid))
                {
                    if(strict)
                    {
                        throw new InvalidOperationException($"[DatabaseSerializer] Entry '{entryTitle}' in '{sourceName}' declares AssetID '{assetGuid}' that is already used by another entry in the same database. AssetIDs must be unique and nonempty.");
                    }

                    Log.Error($"[DatabaseSerializer] Entry '{entryTitle}' in '{sourceName}' declares AssetID '{assetGuid}' that is already used by another entry. Assigning a recovery GUID instead of overwriting the existing row.");
                    assetGuid = Guid.NewGuid();
                    seenAssetIds.Add(assetGuid);
                }

                if(Activator.CreateInstance(compType) is DataComponent newComp)
                {
                    ComponentSerializer.ImportComponent(newComp, propertyMap);
                    newComp.AssetID = assetGuid;
                    database.ComponentDatabase[newComp.AssetID] = newComp;
                    importedRows.Add((newComp, propertyMap));
                }
            }

            // Second pass: every row exists now, so row references resolve by
            // AssetID and self-references to this database re-wire here. Since
            // BF40 the injected registry also re-wires references pointing at
            // other loaded databases; references whose target database is not
            // loaded yet are flagged so the owning DatabaseManager re-runs
            // this pass once it registers (load-order independence).
            var rowMap = new Dictionary<Guid, DataComponent>();
            foreach(var imported in importedRows)
            {
                if(!rowMap.ContainsKey(imported.Row.AssetID))
                    rowMap[imported.Row.AssetID] = imported.Row;
            }
            foreach(var imported in importedRows)
            {
                ComponentSerializer.ResolveComponentReferences(imported.Row, imported.PropertyMap, null, rowMap, database, databaseRegistry);

                if(ComponentSerializer.HasUnresolvedCrossDatabaseReference(imported.PropertyMap, database, rowMap, databaseRegistry))
                {
                    database.PendingReferenceRewires.Add((imported.Row, imported.PropertyMap));
                }
            }
        }

        /// <summary>
        /// Attempts to complete a placeholder database (unresolved DataType on
        /// load) now that the row type may be available. Returns true when the
        /// database is usable (completed, or never was a placeholder); false
        /// when the DataType is still unresolvable.
        /// </summary>
        public static bool TryResolvePlaceholder(Database database, bool strict = false, IDatabaseRegistry? databaseRegistry = null)
        {
            if(database == null)
                return false;
            if(!database.IsPlaceholder)
                return true;

            Type? compType = Engine.Core.Utilities.TypeResolver.FindType(database.DatabaseType, typeof(DataComponent));
            if(compType == null)
            {
                if(strict)
                {
                    throw new InvalidOperationException($"[DatabaseSerializer] Unknown database type '{database.DatabaseType}' for placeholder database '{database.Name}'.");
                }

                return false;
            }

            ImportRows(database, database.PendingDataEntries, compType, strict, database.Name ?? "<placeholder>", databaseRegistry);
            database.PendingDataEntries.Clear();
            database.IsPlaceholder = false;

            Log.Info($"[DatabaseSerializer] Resolved placeholder database '{database.Name}' to type '{compType.Name}'.");
            return true;
        }
    }
}
