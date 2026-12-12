using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Engine.Core.Runtime
{
    public class DatabaseManager : IDatabaseRegistry
    {
        public GameScene? ContextScene
        {
            get; set;
        }
        public List<Database> Databases { get; set; } = new List<Database>();

        /// <summary>
        /// Recovery reports of the lenient loads this manager performed (one per
        /// recovered file, latest load wins per path downstream). The scene
        /// loader forwards these so the editor can back each recovered database
        /// file up before a save overwrites it.
        /// </summary>
        public List<LoadRecoveryReport> RecoveryReports { get; } = new List<LoadRecoveryReport>();

        // BF40: this manager is the database-by-ID registry for the resolve
        // pass (see IDatabaseRegistry); loading a database into Databases is
        // what populates it.

        /// <summary>Loaded database with this GUID, or null when not loaded.</summary>
        public Database? GetDatabaseById(Guid id)
        {
            return Databases.FirstOrDefault(db => db.ID == id);
        }

        /// <summary>
        /// Row with this AssetID across every loaded database (cross-file row
        /// references serialize only the AssetID).
        /// </summary>
        public DataComponent? FindRowByAssetId(Guid assetId)
        {
            foreach(var database in Databases)
            {
                if(database.ComponentDatabase.TryGetValue(assetId, out var row))
                    return row;
            }

            return null;
        }

        public void SaveDatabase(Database db, string absoluteFilePath)
        {
            DatabaseSerializer.SaveDatabase(db, absoluteFilePath);
        }

        public Database? LoadDatabase(string absoluteFilePath)
        {
            var database = DatabaseSerializer.LoadDatabase(absoluteFilePath, strict: false, out var recovery, this);
            if(recovery != null)
                RecoveryReports.Add(recovery);

            if(database == null)
                return null;

            // Use LINQ to check if this database ID is already tracked in our list
            var existingDb = Databases.FirstOrDefault(db => db.ID == database.ID);
            if(existingDb != null)
            {
                // Already loaded! Return the tracking pointer to keep memory references synchronized
                return existingDb;
            }

            Databases.Add(database);
            RewirePendingCrossDatabaseReferences();
            return database;
        }

        /// <summary>
        /// Scans a directory path, loading every valid YAML database found into tracking memory.
        /// </summary>
        public void LoadAllDatabasesFromFolder(string folderPath)
        {
            if(!Directory.Exists(folderPath))
                return;

            string[] files = Directory.GetFiles(folderPath, "*.database");
            foreach(string file in files)
            {
                LoadDatabase(file);
            }
        }

        /// <summary>
        /// BF40: re-runs the reference-resolve pass for rows whose cross-file
        /// references could not resolve when their database was imported (the
        /// target database was not loaded yet). Called after every successful
        /// load so re-wiring is load-order independent. Rows whose references
        /// now resolve are dropped from the pending list; rows still pointing
        /// at a database that never loaded stay pending and are retried on
        /// every later load (cheap; palette-sized).
        /// </summary>
        private void RewirePendingCrossDatabaseReferences()
        {
            // Diagnostic bisect switch: with TESSERACT2D_REF_REGISTRY=0 the
            // deferred rewire pass is skipped (the unresolved-ref detector in
            // ComponentSerializer is gated off too, so nothing new queues up;
            // this keeps stale pendings from a flipped session inert as well).
            if(!DiagnosticSwitches.RefRegistry)
            {
                LogRefRegistryDisabledOnce();
                return;
            }

            foreach(var database in Databases)
            {
                if(database.PendingReferenceRewires.Count == 0)
                    continue;

                var rowMap = new Dictionary<Guid, DataComponent>();
                foreach(var rowKvp in database.ComponentDatabase)
                {
                    rowMap[rowKvp.Key] = rowKvp.Value;
                }

                var stillPending = new List<(DataComponent Row, Dictionary<string, object> PropertyMap)>();
                foreach(var (row, propertyMap) in database.PendingReferenceRewires)
                {
                    ComponentSerializer.ResolveComponentReferences(row, propertyMap, null, rowMap, database, this);

                    if(ComponentSerializer.HasUnresolvedCrossDatabaseReference(propertyMap, database, rowMap, this))
                    {
                        stillPending.Add((row, propertyMap));
                    }
                }

                database.PendingReferenceRewires.Clear();
                database.PendingReferenceRewires.AddRange(stillPending);
            }
        }

        /// <summary>
        /// Diagnostic: logged once per session when TESSERACT2D_REF_REGISTRY=0
        /// so a bisect run is self-documenting without spamming per load.
        /// </summary>
        private static bool _refRegistryDisabledLogged;

        private static void LogRefRegistryDisabledOnce()
        {
            if(_refRegistryDisabledLogged)
                return;

            _refRegistryDisabledLogged = true;
            Log.Info(
                "[Refs] deferred cross-database rewire disabled (TESSERACT2D_REF_REGISTRY=0).",
                source: "DatabaseManager",
                category: "serialization");
        }


        public Database? GetDatabaseByTypeName(string dataTypeString)
        {
            return Databases.FirstOrDefault(db => db.DatabaseType.Equals(dataTypeString, StringComparison.OrdinalIgnoreCase));
        }

        public Database? GetDatabaseByName(string dataTypeString)
        {
            return Databases.FirstOrDefault(db => db.Name.Equals(dataTypeString, StringComparison.OrdinalIgnoreCase));
        }
    }
}