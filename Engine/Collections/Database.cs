using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.Collections
{
    public class Database
    {
        public string Name = string.Empty;
        public Guid ID = Guid.NewGuid();
        public string DatabaseType = string.Empty;

        public Dictionary<Guid, DataComponent> ComponentDatabase = new Dictionary<Guid, DataComponent>();

        /// <summary>
        /// Registered tag names for this database (the tag palette). Plain
        /// data only: the editor offers these as autocomplete entries and
        /// registers new tags here; nothing interprets their semantics.
        /// </summary>
        public List<string> Tags = new List<string>();

        /// <summary>
        /// True when the file loaded but its DataType could not be resolved to
        /// a DataComponent type; the raw rows live in PendingDataEntries until
        /// a later re-resolve completes the database.
        /// </summary>
        public bool IsPlaceholder = false;

        /// <summary>
        /// Raw serialized rows retained by placeholder databases so a later
        /// re-resolve (DatabaseSerializer.TryResolvePlaceholder) can import
        /// them once the row type is available.
        /// </summary>
        public Dictionary<string, Dictionary<string, object>> PendingDataEntries = new Dictionary<string, Dictionary<string, object>>();

        /// <summary>
        /// BF40: rows whose references pointed at a database that was not yet
        /// loaded when this file was imported (cross-file load order). The
        /// owning DatabaseManager re-runs the reference-resolve pass for these
        /// rows each time another database registers, then clears the list.
        /// </summary>
        public List<(DataComponent Row, Dictionary<string, object> PropertyMap)> PendingReferenceRewires = new List<(DataComponent Row, Dictionary<string, object> PropertyMap)>();

        public DataComponent? GetComponent(Guid assetID)
        {

            if(ComponentDatabase.ContainsKey(assetID))
            {
                return ComponentDatabase[assetID];
            }
            else
            {
                return null;
            }

        }

        public DataComponent? GetComponent(string assetName)
        {
            foreach(var kvp in ComponentDatabase)
            {
                if(string.Equals(kvp.Value.DisplayName, assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return kvp.Value;
                }
            }
            return null;
        }

        /// <summary>
        /// Deep clone via the serializer round-trip (YAML in memory → load),
        /// so rows and reference wiring (DatabaseReference / DataReference)
        /// are independent copies rather than shared references. Placeholder
        /// state is copied alongside, since the round-trip only carries live
        /// rows; raw pending-entry dictionaries are shared (read-only data).
        /// <paramref name="databaseRegistry"/> is optional: when passed, rows
        /// whose references point at a *different* loaded database re-wire to
        /// that registry's instance instead of staying dangling; null keeps
        /// the pre-registry behavior (cross-file refs stay self-contained).
        /// </summary>
        public Database Clone(IDatabaseRegistry? databaseRegistry = null)
        {
            var copy = DatabaseSerializer.LoadDatabaseFromString(DatabaseSerializer.SaveDatabaseToString(this), databaseRegistry: databaseRegistry)
                ?? new Database
                {
                    Name = Name,
                    ID = ID,
                    DatabaseType = DatabaseType
                };

            copy.Tags = Tags != null ? new List<string>(Tags) : new List<string>();
            copy.IsPlaceholder = IsPlaceholder;
            foreach(var pendingEntry in PendingDataEntries)
            {
                copy.PendingDataEntries[pendingEntry.Key] = pendingEntry.Value;
            }

            return copy;
        }

    }
}
