using Engine.Core.Collections;
using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Unified engine-side row binding (doc 35 §4.1): stores a database name
    /// plus either a row DisplayName (primary, case-insensitive) or an explicit
    /// row <see cref="AssetID"/> and resolves the typed row from the owning
    /// scene's <see cref="DatabaseManager"/> on demand, caching the result.
    ///
    /// Supersedes the duplicated per-template row-slot components (TopDownRpg
    /// <c>DataRowSlotComponent</c>, RTS <c>RtsDataRowSlotComponent</c>): it is
    /// the union of their capabilities —
    /// - editable id/name binding (<see cref="RowId"/> takes precedence over
    ///   <see cref="RowName"/> when non-empty),
    /// - typed retrieval (<see cref="GetRow{T}"/>),
    /// - runtime row switching (<see cref="SelectRow"/> / <see cref="SelectRowById"/>),
    /// - change notification (<see cref="RowChanged"/> + the polling-friendly
    ///   <see cref="ChangeVersion"/> counter),
    /// - cache invalidation (<see cref="InvalidateCache"/>; also auto-bumped
    ///   when a re-resolve returns a different row instance, e.g. after a
    ///   database reload swaps row objects).
    ///
    /// Serialized members: <see cref="DatabaseName"/>, <see cref="RowName"/>,
    /// <see cref="AssetID"/> (the historical serialized name, kept for existing
    /// scenes; <see cref="RowId"/> is a non-serialized alias of it). Runtime
    /// state (<see cref="CurrentRow"/>, <see cref="HasRow"/>,
    /// <see cref="ChangeVersion"/>) is getter-only, so the reflection
    /// serializer auto-skips it.
    /// No system: resolution is on-demand, exactly like the template slots.
    /// </summary>
    public class DataLinkComponent : GameComponent
    {
        /// <summary>Name of the database holding the rows (with or without the ".database" suffix).</summary>
        public string DatabaseName { get; set; } = string.Empty;

        /// <summary>Row DisplayName to resolve when the row id is empty.</summary>
        public string RowName { get; set; } = string.Empty;

        private Guid _rowId = Guid.Empty;

        /// <summary>
        /// The bound row id. Historical serialized name (old scenes store this
        /// member as <c>AssetID</c>); kept as the only serialized alias so
        /// existing DataLink scenes round-trip unchanged.
        /// </summary>
        [HideInInspector]
        public Guid AssetID
        {
            get => _rowId;
            set => _rowId = value;
        }

        /// <summary>
        /// Editable row-id binding (alias of <see cref="AssetID"/>, which is
        /// the serialized member). Takes precedence over <see cref="RowName"/>
        /// whenever non-<see cref="Guid.Empty"/>.
        /// </summary>
        [Ignore]
        public Guid RowId
        {
            get => _rowId;
            set => _rowId = value;
        }

        // ------------------------------------------------------------------
        // Runtime cache (system-free, getter-only: auto-skipped by the
        // reflection serializer).
        // ------------------------------------------------------------------

        private DataComponent? _currentRow;
        private int _changeVersion;

        /// <summary>Latest resolved row; null until <see cref="Resolve"/> first runs or the binding is missing.</summary>
        [HideInInspector]
        public DataComponent? CurrentRow => _currentRow;

        /// <summary>Historical alias: lazily resolves the binding and returns the cached row.</summary>
        [HideInInspector]
        public DataComponent? CachedData => Resolve();

        [HideInInspector]
        public bool HasRow => _currentRow != null;

        /// <summary>
        /// Bumped on every row switch (<see cref="SelectRow"/> /
        /// <see cref="SelectRowById"/>), every <see cref="InvalidateCache"/>,
        /// and every <see cref="Resolve"/> that returns a DIFFERENT row
        /// instance than the cache held. Sprites/HUD presenters poll this and
        /// re-apply when it moves, or subscribe to <see cref="RowChanged"/>.
        /// </summary>
        [HideInInspector]
        public int ChangeVersion => _changeVersion;

        /// <summary>
        /// Fired whenever the cached row instance changes (row switched, or a
        /// re-resolve returned a different instance, including clearing to
        /// null). Handlers must not call <see cref="Resolve"/> on this link —
        /// the event fires from inside the resolve path.
        /// </summary>
        public event Action<DataComponent?>? RowChanged;

        /// <summary>
        /// Resolves the bound row against <paramref name="scene"/> (falling
        /// back to the owning GameObject's scene), refreshes the cache and
        /// returns it. Null when the database or row is missing. A changed row
        /// instance bumps <see cref="ChangeVersion"/> and fires
        /// <see cref="RowChanged"/>.
        /// </summary>
        public DataComponent? Resolve(GameScene? scene = null)
        {
            scene ??= gameObject?.ContextScene;
            var database = FindDatabase(scene);
            if(database == null)
            {
                SetCachedRow(null);
                return null;
            }

            DataComponent? row;
            if(_rowId != Guid.Empty)
            {
                row = database.GetComponent(_rowId);
            }
            else
            {
                row = string.IsNullOrWhiteSpace(RowName)
                    ? null
                    : FindRowByName(database, RowName);
            }

            SetCachedRow(row);
            return _currentRow;
        }

        /// <summary>Selects a row by DisplayName against the attached scene; clears the id binding. Returns false when the row is missing.</summary>
        public bool SelectRow(string rowName)
        {
            RowName = rowName ?? string.Empty;
            _rowId = Guid.Empty;
            var resolved = Resolve();
            _changeVersion++;
            return resolved != null;
        }

        /// <summary>Selects a row by its AssetID; syncs <see cref="RowName"/> on success. Returns false when the row is missing.</summary>
        public bool SelectRowById(Guid assetId)
        {
            _rowId = assetId;
            var database = FindDatabase(gameObject?.ContextScene);
            var row = database?.GetComponent(assetId);
            if(row != null)
                RowName = row.DisplayName;
            SetCachedRow(row);
            _changeVersion++;
            return row != null;
        }

        /// <summary>Selects a row by GUID string; returns false when the string is not a GUID.</summary>
        public bool SelectRowById(string assetId)
        {
            if(!Guid.TryParse(assetId, out var parsed))
                return false;
            return SelectRowById(parsed);
        }

        /// <summary>Returns the cached row cast to <typeparamref name="T"/>, resolving first when the cache is empty.</summary>
        public T? GetRow<T>() where T : DataComponent
        {
            if(_currentRow == null)
                Resolve();
            return _currentRow as T;
        }

        /// <summary>
        /// Drops the cached row so the next <see cref="Resolve"/> /
        /// <see cref="GetRow{T}"/> re-fetches it. Call after a database reload
        /// or row edit; consumers that poll <see cref="ChangeVersion"/> see the
        /// bump immediately.
        /// </summary>
        public void InvalidateCache()
        {
            _currentRow = null;
            _changeVersion++;
        }

        private void SetCachedRow(DataComponent? row)
        {
            var changed = !ReferenceEquals(_currentRow, row);
            _currentRow = row;
            if(changed)
            {
                _changeVersion++;
                RowChanged?.Invoke(row);
            }
        }

        private Database? FindDatabase(GameScene? scene)
        {
            if(scene?.Database == null || string.IsNullOrWhiteSpace(DatabaseName))
                return null;

            var clean = DatabaseName.Trim();
            var database = scene.Database.GetDatabaseByName(clean);
            if(database != null)
                return database;

            if(clean.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(0, clean.Length - ".database".Length);

            return scene.Database.GetDatabaseByName(clean);
        }

        private static DataComponent? FindRowByName(Database database, string rowName)
        {
            var trimmed = rowName.Trim();
            var row = database.GetComponent(trimmed);
            if(row != null)
                return row;

            foreach(var candidate in database.ComponentDatabase.Values)
            {
                if(candidate != null &&
                    string.Equals(candidate.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return null;
        }
    }
}
