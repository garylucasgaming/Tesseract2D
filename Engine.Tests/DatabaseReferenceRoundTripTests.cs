using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

public class DatabaseReferenceRoundTripTests
{
    [Fact]
    public void SaveThenLoadRewiresDatabaseAndRowReferences()
    {
        var databaseId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
        var ownerAssetId = Guid.Parse("dddddddd-1111-2222-3333-444444444444");
        var targetAssetId = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444");

        var database = new Database
        {
            ID = databaseId,
            Name = "ReferenceRoundTripDb",
            DatabaseType = nameof(TileDataComponent)
        };
        var targetRow = new TileDataComponent
        {
            DisplayName = "Target Row",
            AssetID = targetAssetId
        };
        var ownerRow = new TileDataComponent
        {
            DisplayName = "Owner Row",
            AssetID = ownerAssetId,
            DatabaseReference = database,
            DataReference = targetRow
        };
        database.ComponentDatabase[targetAssetId] = targetRow;
        database.ComponentDatabase[ownerAssetId] = ownerRow;

        var yaml = DatabaseSerializer.SaveDatabaseToString(database);

        // DatabaseReference / DataReference must serialize on save (they were
        // silently dropped before).
        Assert.Contains("$ref", yaml);
        Assert.Contains(typeof(Database).FullName!, yaml);
        Assert.Contains(targetAssetId.ToString(), yaml);

        var loaded = DatabaseSerializer.LoadDatabaseFromString(yaml);

        Assert.NotNull(loaded);
        Assert.Equal(databaseId, loaded.ID);
        Assert.Equal(nameof(TileDataComponent), loaded.DatabaseType);
        Assert.Equal(2, loaded.ComponentDatabase.Count);

        var loadedOwner = Assert.IsType<TileDataComponent>(loaded.GetComponent(ownerAssetId));
        var loadedTarget = Assert.IsType<TileDataComponent>(loaded.GetComponent(targetAssetId));

        // DatabaseReference round-trips to the loaded database instance
        // (self-reference by database GUID).
        Assert.Same(loaded, loadedOwner.DatabaseReference);

        // DataReference carries the referenced row's AssetID and re-wires to
        // the loaded row instance.
        Assert.Same(loadedTarget, loadedOwner.DataReference);
    }

    [Fact]
    public void UnresolvedDataTypeKeepsPlaceholderAndResolvesLater()
    {
        var database = new Database
        {
            Name = "PlaceholderDb",
            DatabaseType = "Engine.Core.ECS.Components.NoSuchDataComponent"
        };
        var row = new TileDataComponent
        {
            DisplayName = "Pending Row",
            AssetID = Guid.Parse("ffffffff-1111-2222-3333-444444444444"),
            TileSize = 64
        };
        database.ComponentDatabase[row.AssetID] = row;

        var yaml = DatabaseSerializer.SaveDatabaseToString(database);
        var loaded = DatabaseSerializer.LoadDatabaseFromString(yaml);

        Assert.NotNull(loaded);
        Assert.True(loaded.IsPlaceholder);
        Assert.Empty(loaded.ComponentDatabase);
        Assert.Single(loaded.PendingDataEntries);

        // Still unresolvable: stays a placeholder, does not crash.
        Assert.False(DatabaseSerializer.TryResolvePlaceholder(loaded));

        // Simulate the type becoming available: a load path that succeeds
        // completes the database from the retained raw entries.
        loaded.DatabaseType = nameof(TileDataComponent);
        Assert.True(DatabaseSerializer.TryResolvePlaceholder(loaded));
        Assert.False(loaded.IsPlaceholder);
        Assert.Empty(loaded.PendingDataEntries);

        var resolvedRow = Assert.IsType<TileDataComponent>(loaded.GetComponent(row.AssetID));
        Assert.Equal("Pending Row", resolvedRow.DisplayName);
        Assert.Equal(64, resolvedRow.TileSize);
    }

    [Fact]
    public void CloneIsDeepViaSerializerRoundTrip()
    {
        var database = new Database
        {
            Name = "CloneDb",
            DatabaseType = nameof(TileDataComponent)
        };
        var row = new TileDataComponent
        {
            DisplayName = "Clone Row",
            TileSize = 16,
            DatabaseReference = database
        };
        database.ComponentDatabase[row.AssetID] = row;

        var copy = database.Clone();

        Assert.NotSame(database, copy);
        Assert.Equal(database.ID, copy.ID);
        Assert.Equal(database.Name, copy.Name);

        var copyRow = Assert.Single(copy.ComponentDatabase).Value;
        Assert.NotSame(row, copyRow);
        Assert.Equal(row.AssetID, copyRow.AssetID);
        Assert.Same(copy, Assert.IsType<TileDataComponent>(copyRow).DatabaseReference);
    }

    // SG1/Clone-registry: a clone whose rows reference a *different* loaded
    // database re-wires through the registry; with no registry the clone
    // stays self-contained (cross-file references dangling), which is the
    // pre-registry behavior.
    private sealed class StubRegistry : IDatabaseRegistry
    {
        public List<Database> Databases { get; } = new();

        public Database? GetDatabaseById(Guid id)
        {
            foreach(var database in Databases)
            {
                if(database.ID == id)
                    return database;
            }
            return null;
        }

        public DataComponent? FindRowByAssetId(Guid assetId)
        {
            foreach(var database in Databases)
            {
                if(database.ComponentDatabase.TryGetValue(assetId, out var row))
                    return row;
            }
            return null;
        }
    }

    [Fact]
    public void CloneRewiresCrossFileReferencesWhenRegistryIsPassed()
    {
        var otherDbId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var otherRowId = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444");
        var ownerRowId = Guid.Parse("dddddddd-1111-2222-3333-444444444444");

        var otherDb = new Database
        {
            ID = otherDbId,
            Name = "OtherDb",
            DatabaseType = nameof(TileDataComponent)
        };
        var otherRow = new TileDataComponent
        {
            DisplayName = "Other Row",
            AssetID = otherRowId
        };
        otherDb.ComponentDatabase[otherRowId] = otherRow;

        var database = new Database
        {
            Name = "CloneRegistryDb",
            DatabaseType = nameof(TileDataComponent)
        };
        var ownerRow = new TileDataComponent
        {
            DisplayName = "Owner Row",
            AssetID = ownerRowId,
            DatabaseReference = otherDb,
            DataReference = otherRow
        };
        database.ComponentDatabase[ownerRowId] = ownerRow;

        var registry = new StubRegistry();
        registry.Databases.Add(otherDb);

        var wired = database.Clone(registry);
        var wiredRow = Assert.IsType<TileDataComponent>(wired.GetComponent(ownerRowId));
        Assert.Same(otherDb, wiredRow.DatabaseReference);
        Assert.Same(otherRow, wiredRow.DataReference);

        var dangling = database.Clone();
        var danglingRow = Assert.IsType<TileDataComponent>(dangling.GetComponent(ownerRowId));
        Assert.Null(danglingRow.DatabaseReference);
        Assert.Null(danglingRow.DataReference);
    }
}
