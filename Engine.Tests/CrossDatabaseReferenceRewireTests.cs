using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// BF40: cross-database reference re-wiring. A row in one <c>.database</c>
/// file may hold a <see cref="DataComponent.DatabaseReference"/> / row
/// reference pointing at a different <c>.database</c> file; the
/// <see cref="DatabaseManager"/> acts as the database-by-ID registry
/// (<see cref="IDatabaseRegistry"/>) so those references re-wire on load
/// regardless of which file was loaded first. Scratch files live under the
/// OS temp folder — never in the repo or the user's saved projects.
/// </summary>
public class CrossDatabaseReferenceRewireTests : IDisposable
{
    private static readonly Guid OwnerDatabaseId =
        Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly Guid TargetDatabaseId =
        Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
    private static readonly Guid OwnerRowAssetId =
        Guid.Parse("cccccccc-1111-2222-3333-444444444444");
    private static readonly Guid TargetRowAssetId =
        Guid.Parse("dddddddd-1111-2222-3333-444444444444");

    private readonly string _tempRoot;

    public CrossDatabaseReferenceRewireTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "t2d-db-rewire-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // Owner database (file A): its single row references the OTHER database
    // file B (by database GUID) and one of B's rows (by AssetID).
    private static Database BuildOwnerDatabase()
    {
        var target = BuildTargetDatabase();

        var owner = new Database
        {
            ID = OwnerDatabaseId,
            Name = "OwnerDb",
            DatabaseType = nameof(TileDataComponent)
        };
        owner.ComponentDatabase[OwnerRowAssetId] = new TileDataComponent
        {
            DisplayName = "Owner Row",
            AssetID = OwnerRowAssetId,
            DatabaseReference = target,
            DataReference = target.GetComponent(TargetRowAssetId)
        };
        return owner;
    }

    private static Database BuildTargetDatabase()
    {
        var target = new Database
        {
            ID = TargetDatabaseId,
            Name = "TargetDb",
            DatabaseType = nameof(TileDataComponent)
        };
        target.ComponentDatabase[TargetRowAssetId] = new TileDataComponent
        {
            DisplayName = "Target Row",
            AssetID = TargetRowAssetId
        };
        return target;
    }

    private string OwnerPath => Path.Combine(_tempRoot, "Owner.database");
    private string TargetPath => Path.Combine(_tempRoot, "Target.database");

    private void SaveBothFiles()
    {
        DatabaseSerializer.SaveDatabase(BuildOwnerDatabase(), OwnerPath);
        DatabaseSerializer.SaveDatabase(BuildTargetDatabase(), TargetPath);
    }

    private static Database OwnerDatabase(DatabaseManager manager) =>
        Assert.IsType<Database>(manager.GetDatabaseById(OwnerDatabaseId));

    private static void AssertOwnerRowRewired(DatabaseManager manager)
    {
        var loadedTarget = manager.GetDatabaseById(TargetDatabaseId);
        var ownerRow = Assert.IsType<TileDataComponent>(OwnerDatabase(manager).GetComponent(OwnerRowAssetId));
        var targetRow = Assert.IsType<TileDataComponent>(Assert.IsType<Database>(loadedTarget).GetComponent(TargetRowAssetId));

        // The database reference points at the OTHER file's loaded instance.
        Assert.Same(loadedTarget, ownerRow.DatabaseReference);
        // The row reference points at the OTHER file's loaded row instance.
        Assert.Same(targetRow, ownerRow.DataReference);
    }

    [Fact]
    public void CrossFileReferencesRewireWhenTargetLoadsFirst()
    {
        SaveBothFiles();

        var manager = new DatabaseManager();
        Assert.NotNull(manager.LoadDatabase(TargetPath));
        Assert.NotNull(manager.LoadDatabase(OwnerPath));

        AssertOwnerRowRewired(manager);
        Assert.Empty(OwnerDatabase(manager).PendingReferenceRewires);
    }

    [Fact]
    public void CrossFileReferencesRewireRegardlessOfLoadOrder()
    {
        SaveBothFiles();

        var manager = new DatabaseManager();
        // Owner loads first: its cross-file references cannot resolve yet and
        // must be parked on PendingReferenceRewires.
        Assert.NotNull(manager.LoadDatabase(OwnerPath));
        Assert.Single(OwnerDatabase(manager).PendingReferenceRewires);
        var ownerRow = Assert.IsType<TileDataComponent>(OwnerDatabase(manager).GetComponent(OwnerRowAssetId));
        Assert.Null(ownerRow.DatabaseReference);
        Assert.Null(ownerRow.DataReference);

        // Target loads afterwards: the parked references re-wire.
        Assert.NotNull(manager.LoadDatabase(TargetPath));
        AssertOwnerRowRewired(manager);
        Assert.Empty(OwnerDatabase(manager).PendingReferenceRewires);
    }

    [Fact]
    public void LoadAllDatabasesFromFolderRewiresAlphabeticalLoadOrder()
    {
        // The editor's lazy load path (LoadAllDatabasesFromFolder) reads files
        // alphabetically: the owner file loads before its target.
        SaveBothFiles();

        var manager = new DatabaseManager();
        manager.LoadAllDatabasesFromFolder(_tempRoot);

        Assert.Equal(2, manager.Databases.Count);
        AssertOwnerRowRewired(manager);
        Assert.Empty(OwnerDatabase(manager).PendingReferenceRewires);
    }

    [Fact]
    public void SceneLazyDatabaseFolderLoadRewiresCrossFileReferences()
    {
        // Rider: the scene's lazy load path (GameScene.InitializeManagers →
        // Database.LoadAllDatabasesFromFolder(Context.DatabasePath)) must
        // resolve pass-4 cross-file references too, not just the
        // explicit-manager path the other tests cover. The scratch project
        // root lives under the OS temp folder.
        var context = new EngineContext { CurrentProjectRoot = _tempRoot };
        var databasesPath = context.DatabasePath;
        Directory.CreateDirectory(databasesPath);
        DatabaseSerializer.SaveDatabase(BuildOwnerDatabase(), Path.Combine(databasesPath, "Owner.database"));
        DatabaseSerializer.SaveDatabase(BuildTargetDatabase(), Path.Combine(databasesPath, "Target.database"));

        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        // The constructor runs InitializeManagers, which lazily loads every
        // .database file under the project's databases folder.
        Assert.Equal(2, scene.Database.Databases.Count);
        AssertOwnerRowRewired(scene.Database);
        Assert.Empty(OwnerDatabase(scene.Database).PendingReferenceRewires);
    }

    [Fact]
    public void UnresolvableCrossFileReferencesStayDanglingWithoutPendingBuildup()
    {
        // Owner row references a database GUID that is never loaded: the
        // reference stays null (legacy dangling behavior), the row reference
        // to the real target still re-wires, and the pending list is drained
        // instead of growing on every later load.
        var owner = BuildOwnerDatabase();
        var ownerRow = Assert.IsType<TileDataComponent>(owner.GetComponent(OwnerRowAssetId));
        ownerRow.DatabaseReference = new Database
        {
            ID = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444"),
            DatabaseType = nameof(TileDataComponent)
        };

        DatabaseSerializer.SaveDatabase(owner, OwnerPath);
        DatabaseSerializer.SaveDatabase(BuildTargetDatabase(), TargetPath);

        var manager = new DatabaseManager();
        Assert.NotNull(manager.LoadDatabase(OwnerPath));
        Assert.NotNull(manager.LoadDatabase(TargetPath));

        var loadedOwnerRow = Assert.IsType<TileDataComponent>(OwnerDatabase(manager).GetComponent(OwnerRowAssetId));
        var loadedTargetRow = Assert.IsType<TileDataComponent>(
            Assert.IsType<Database>(manager.GetDatabaseById(TargetDatabaseId)).GetComponent(TargetRowAssetId));
        Assert.Null(loadedOwnerRow.DatabaseReference);
        Assert.Same(loadedTargetRow, loadedOwnerRow.DataReference);
        // The dead database GUID never resolves, so the row stays pending and
        // is retried on later loads (it must not silently grow the list).
        Assert.Single(OwnerDatabase(manager).PendingReferenceRewires);
    }
}
