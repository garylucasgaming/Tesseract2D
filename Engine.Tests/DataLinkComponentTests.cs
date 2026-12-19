using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Doc 35 §4.1: <see cref="DataLinkComponent"/> as the unified engine row
/// binding — id/name resolution, typed retrieval, runtime switching with
/// change notification, and cache invalidation (the union of the TopDownRpg
/// <c>DataRowSlotComponent</c> and RTS <c>RtsDataRowSlotComponent</c>
/// capabilities, engine-neutral).
/// </summary>
public sealed class DataLinkComponentTests
{
    private sealed class TestRow : DataComponent
    {
        public override string DisplayName { get; set; } = string.Empty;
    }

    private static (GameScene Scene, Database Database) CreateScene()
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var database = new Database { Name = "GearDb", DatabaseType = nameof(TestRow) };
        scene.Database.Databases.Add(database);
        return (scene, database);
    }

    private static TestRow AddRow(Database database, string displayName)
    {
        var row = new TestRow { DisplayName = displayName };
        database.ComponentDatabase[row.AssetID] = row;
        return row;
    }

    private static DataLinkComponent CreateLink(GameScene scene, string databaseName = "GearDb")
    {
        var entity = scene.Spawn("Presenter", 0f, 0f);
        var link = entity.AddComponent<DataLinkComponent>();
        link.DatabaseName = databaseName;
        return link;
    }

    [Fact]
    public void ResolvesRowByNameCaseInsensitivelyAndCachesIt()
    {
        var (scene, database) = CreateScene();
        var iron = AddRow(database, "IronSword");
        var link = CreateLink(scene);
        link.RowName = "ironsword";

        Assert.True(ReferenceEquals(iron, link.Resolve()));
        Assert.True(link.HasRow);
        Assert.True(ReferenceEquals(iron, link.CurrentRow));
        Assert.True(ReferenceEquals(iron, link.CachedData)); // historical alias
    }

    [Fact]
    public void RowIdBindingTakesPrecedenceOverRowName()
    {
        var (scene, database) = CreateScene();
        AddRow(database, "IronSword");
        var steel = AddRow(database, "SteelSword");
        var link = CreateLink(scene);
        link.RowName = "IronSword";
        link.RowId = steel.AssetID;

        Assert.True(ReferenceEquals(steel, link.Resolve()));
    }

    [Fact]
    public void MissingDatabaseOrRowResolvesToNullWithoutThrowing()
    {
        var (scene, database) = CreateScene();
        var link = CreateLink(scene, databaseName: "Nope");
        Assert.Null(link.Resolve());
        Assert.False(link.HasRow);

        link.DatabaseName = "GearDb";
        link.RowName = "Ghost";
        Assert.Null(link.Resolve());
        Assert.False(link.HasRow);
    }

    [Fact]
    public void GetRowReturnsTypedList()
    {
        var (scene, database) = CreateScene();
        AddRow(database, "IronSword");
        var link = CreateLink(scene);
        link.RowName = "IronSword";

        Assert.NotNull(link.GetRow<TestRow>());
        Assert.Null(link.GetRow<TileDataComponent>()); // wrong row type
    }

    [Fact]
    public void SelectRowSwitchesRowsBumpsVersionAndFiresNotification()
    {
        var (scene, database) = CreateScene();
        var iron = AddRow(database, "IronSword");
        var steel = AddRow(database, "SteelSword");
        var link = CreateLink(scene);
        Assert.True(link.SelectRow("IronSword"));

        DataComponent? notified = null;
        link.RowChanged += row => notified = row;

        var versionBefore = link.ChangeVersion;
        Assert.True(link.SelectRow("SteelSword"));

        Assert.True(ReferenceEquals(steel, link.CurrentRow));
        Assert.Equal("SteelSword", link.RowName);
        Assert.Equal(Guid.Empty, link.RowId); // name switch clears the id binding
        Assert.Equal(versionBefore + 2, link.ChangeVersion); // resolved-instance change + explicit switch bump
        Assert.True(ReferenceEquals(steel, notified));

        // Switching to a missing row still bumps (consumers re-apply) and
        // fires the clearing event, because the cached instance went steel → null.
        notified = null;
        var version = link.ChangeVersion;
        Assert.False(link.SelectRow("Ghost"));
        Assert.False(link.HasRow);
        Assert.Null(notified);
        Assert.Equal(version + 2, link.ChangeVersion);
        Assert.Equal("Ghost", link.RowName);
    }

    [Fact]
    public void SelectRowByIdSyncsRowNameAndParsesGuidStrings()
    {
        var (scene, database) = CreateScene();
        AddRow(database, "IronSword");
        var steel = AddRow(database, "SteelSword");
        var link = CreateLink(scene);

        Assert.True(link.SelectRowById(steel.AssetID));
        Assert.True(ReferenceEquals(steel, link.CurrentRow));
        Assert.Equal("SteelSword", link.RowName);

        Assert.False(link.SelectRowById("not-a-guid"));
        Assert.True(link.SelectRowById(steel.AssetID.ToString()));
        Assert.True(ReferenceEquals(steel, link.CurrentRow));
    }

    [Fact]
    public void InvalidateCacheForcesReResolveAndSeesSwappedRowInstance()
    {
        var (scene, database) = CreateScene();
        var iron = AddRow(database, "IronSword");
        var link = CreateLink(scene);
        link.RowName = "IronSword";
        link.Resolve();

        // Database reload scenario: the row object behind the binding is
        // replaced. The stale cache must not survive invalidation.
        var replacement = new TestRow { DisplayName = "IronSword", AssetID = iron.AssetID };
        database.ComponentDatabase[iron.AssetID] = replacement;

        var versionBefore = link.ChangeVersion;
        link.InvalidateCache();
        Assert.Equal(versionBefore + 1, link.ChangeVersion);
        Assert.False(link.HasRow); // cache dropped

        Assert.True(ReferenceEquals(replacement, link.GetRow<TestRow>()));
        Assert.Equal(versionBefore + 2, link.ChangeVersion); // invalidation + fresh instance
        Assert.True(ReferenceEquals(replacement, link.CurrentRow));
    }

    [Fact]
    public void SerializedBindingStaysUnderTheHistoricalAssetIDName()
    {
        var (scene, database) = CreateScene();
        var steel = AddRow(database, "SteelSword");
        var link = CreateLink(scene);
        link.SelectRowById(steel.AssetID);

        var exported = ComponentSerializer.ExportComponent(link);
        Assert.True(exported.ContainsKey("AssetID"));
        Assert.False(exported.ContainsKey("RowId")); // alias, not a second serialized key
        Assert.False(exported.ContainsKey("CurrentRow")); // getter-only runtime state

        var reloaded = new DataLinkComponent();
        ComponentSerializer.ImportComponent(reloaded, exported);
        Assert.Equal(steel.AssetID, reloaded.AssetID);
        Assert.Equal(steel.AssetID, reloaded.RowId); // aliases share the binding
        Assert.Equal("SteelSword", reloaded.RowName);
        Assert.Equal("GearDb", reloaded.DatabaseName);
    }
}
