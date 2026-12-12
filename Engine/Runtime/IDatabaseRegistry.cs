using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using System;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Database-by-ID lookup over the databases a session has loaded (BF40).
    /// Implemented by <see cref="DatabaseManager"/> — registering a loaded
    /// database in its <see cref="DatabaseManager.Databases"/> list is what
    /// populates the registry. The reference-resolve pass consults it so
    /// <c>DatabaseReference</c> / row references pointing at a *different*
    /// <c>.database</c> file re-wire on load instead of staying dangling.
    /// Instances are injected through the existing host/scene wiring
    /// (GameScene.Database, GameHost.LoadScene, DatabaseManager.LoadDatabase);
    /// no static globals.
    /// </summary>
    public interface IDatabaseRegistry
    {
        /// <summary>Loaded database with this GUID, or null when not loaded.</summary>
        Database? GetDatabaseById(Guid id);

        /// <summary>
        /// Searches every loaded database for the row with this AssetID
        /// (cross-file row references serialize only the AssetID, so the
        /// owning database must be found by scanning the registry).
        /// </summary>
        DataComponent? FindRowByAssetId(Guid assetId);
    }
}
