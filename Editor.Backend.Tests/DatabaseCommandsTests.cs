using System.ComponentModel;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Databases;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the React database tool. Databases are YAML-backed tables of
/// homogeneous DataComponent rows; every command result is a DTO and never carries a
/// live Database or DataComponent across the command boundary.
/// </summary>
public sealed class DatabaseCommandsTests
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string DatabaseName = "Fixtures";
    private const string KnownAssetId = "33333333-3333-4333-8333-333333333333";

    private static readonly string[] DatabaseCommandIds =
    {
        "database.create",
        "database.describe",
        "database.list",
        "database.row.add",
        "database.row.remove",
        "database.row.set",
        "database.save",
    };

    [Fact]
    public async Task DatabaseCreateAddsNamedDatabaseForChosenConcreteType()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "database.create", new
        {
            name = "Weapons",
            typeName = typeof(DatabaseCommandsFixtureComponent).FullName,
        });

        Assert.True(result.Success, result.Error);
        Assert.Equal("Weapons", result.Output.GetProperty("name").GetString());
        Assert.Equal(nameof(DatabaseCommandsFixtureComponent), result.Output.GetProperty("typeName").GetString());
        Assert.Contains(
            result.Output.GetProperty("availableTypes").EnumerateArray(),
            type => type.GetProperty("fullName").GetString() == typeof(DatabaseCommandsFixtureComponent).FullName);
        Assert.True(File.Exists(Path.Combine(fixture.DatabasesRoot, "Weapons.database")));
        Assert.Contains(EditorEventTypes.DatabaseChanged, published.Select(item => item.Type));
    }

    [Fact]
    public async Task DatabaseListExposesLiveDatabasesAndConcreteRowTypes()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "database.list", new { });

        Assert.True(result.Success, result.Error);
        Assert.Equal(fixture.RootPath, result.Output.GetProperty("rootPath").GetString());
        var databases = result.Output.GetProperty("databases").EnumerateArray().ToArray();
        Assert.Contains(databases, database =>
            database.GetProperty("name").GetString() == DatabaseName &&
            database.GetProperty("typeName").GetString() == nameof(DatabaseCommandsFixtureComponent) &&
            database.GetProperty("rowCount").GetInt32() == 1);
        var types = result.Output.GetProperty("availableTypes").EnumerateArray().ToArray();
        Assert.Contains(types, type =>
            type.GetProperty("fullName").GetString() == typeof(DatabaseCommandsFixtureComponent).FullName);
        Assert.DoesNotContain(types, type => type.GetProperty("name").GetString() == nameof(DataComponent));
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task DatabaseDescribeHidesIgnoredAndIdentityFields()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "database.describe", new { databaseName = DatabaseName });

        Assert.True(result.Success, result.Error);
        Assert.Equal(DatabaseName, result.Output.GetProperty("name").GetString());
        var fields = result.Output.GetProperty("fields").EnumerateArray()
            .Select(field => field.GetProperty("name").GetString())
            .ToArray();
        Assert.Contains("DisplayName", fields);
        Assert.Contains("Label", fields);
        Assert.Contains("Level", fields);
        foreach (var hidden in new[] { "AssetID", "InternalNote", "HiddenByBrowsable", "DatabaseReference", "DataReference" })
        {
            Assert.DoesNotContain(hidden, fields);
        }

        var rows = result.Output.GetProperty("rows").EnumerateArray().ToArray();
        var row = Assert.Single(rows);
        Assert.Equal(KnownAssetId, row.GetProperty("assetId").GetString());
        Assert.Equal("Alpha", row.GetProperty("displayName").GetString());
        var values = row.GetProperty("values");
        Assert.Equal("3", values.GetProperty("level").GetString());
        Assert.False(values.TryGetProperty("internalNote", out _));
        Assert.False(values.TryGetProperty("assetID", out _));
    }

    [Fact]
    public async Task DatabaseRowAddCreatesRowWithFreshAssetId()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "database.row.add", new { databaseName = DatabaseName });

        Assert.True(result.Success, result.Error);
        var rows = result.Output.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        var added = rows.Single(row =>
            row.GetProperty("displayName").GetString() == $"New {nameof(DatabaseCommandsFixtureComponent)} Entry");
        var assetId = added.GetProperty("assetId").GetString();
        Assert.True(Guid.TryParse(assetId, out var parsed));
        Assert.NotEqual(Guid.Empty, parsed);
        Assert.NotEqual(Guid.Parse(KnownAssetId), parsed);
        Assert.Contains(EditorEventTypes.DatabaseChanged, published.Select(item => item.Type));
    }

    [Fact]
    public async Task DatabaseRowAddAutoSavesTheBoundDatabaseAsset()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "database.row.add", new { databaseName = DatabaseName });

        Assert.True(result.Success, result.Error);
        // Row mutations must reach the bound asset on disk without an explicit
        // database.save, or a later scene.activate (which reloads from disk)
        // would discard them.
        var absolutePath = Path.Combine(fixture.DatabasesRoot, $"{DatabaseName}.database");
        var reloaded = DatabaseSerializer.LoadDatabase(absolutePath, strict: true);
        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded!.ComponentDatabase.Count);
        Assert.Contains(
            reloaded.ComponentDatabase.Values,
            row => row.DisplayName == $"New {nameof(DatabaseCommandsFixtureComponent)} Entry");
    }

    [Fact]
    public async Task DatabaseRowSetEditsOnlyExposedFieldsAndPreservesIdentity()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var edited = await Dispatch(dispatcher, "database.row.set", new
        {
            databaseName = DatabaseName,
            assetId = KnownAssetId,
            fieldName = "Level",
            rawValue = "9",
        });

        Assert.True(edited.Success, edited.Error);
        var row = Assert.Single(edited.Output.GetProperty("rows").EnumerateArray());
        Assert.Equal(KnownAssetId, row.GetProperty("assetId").GetString());
        Assert.Equal("9", row.GetProperty("values").GetProperty("level").GetString());

        foreach (var fieldName in new[] { "AssetID", "InternalNote", "HiddenByBrowsable", "DoesNotExist" })
        {
            var rejected = await Dispatch(dispatcher, "database.row.set", new
            {
                databaseName = DatabaseName,
                assetId = KnownAssetId,
                fieldName,
                rawValue = "changed",
            });
            Assert.False(rejected.Success, $"'{fieldName}' should not be editable.");
        }

        var invalid = await Dispatch(dispatcher, "database.row.set", new
        {
            databaseName = DatabaseName,
            assetId = KnownAssetId,
            fieldName = "Level",
            rawValue = "not-a-number",
        });
        Assert.False(invalid.Success);

        var after = await Dispatch(dispatcher, "database.describe", new { databaseName = DatabaseName });
        var unchanged = Assert.Single(after.Output.GetProperty("rows").EnumerateArray());
        Assert.Equal(KnownAssetId, unchanged.GetProperty("assetId").GetString());
        Assert.Equal("9", unchanged.GetProperty("values").GetProperty("level").GetString());
    }

    [Fact]
    public async Task DatabaseRowRemoveDeletesOnlyByAssetId()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);

        var wrongKey = await Dispatch(dispatcher, "database.row.remove", new
        {
            databaseName = DatabaseName,
            assetId = "Alpha",
        });
        Assert.False(wrongKey.Success);

        var removed = await Dispatch(dispatcher, "database.row.remove", new
        {
            databaseName = DatabaseName,
            assetId = KnownAssetId,
        });

        Assert.True(removed.Success, removed.Error);
        Assert.Empty(removed.Output.GetProperty("rows").EnumerateArray());
        Assert.Contains(EditorEventTypes.DatabaseChanged, published.Select(item => item.Type));

        var missing = await Dispatch(dispatcher, "database.row.remove", new
        {
            databaseName = DatabaseName,
            assetId = KnownAssetId,
        });
        Assert.False(missing.Success);
    }

    [Fact]
    public async Task DatabaseSaveRoundTripsThroughDatabaseSerializerWithIdentityPreserved()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);
        const string renamed = "Alpha Renamed";

        var rename = await Dispatch(dispatcher, "database.row.set", new
        {
            databaseName = DatabaseName,
            assetId = KnownAssetId,
            fieldName = "DisplayName",
            rawValue = renamed,
        });
        Assert.True(rename.Success, rename.Error);

        var edit = await Dispatch(dispatcher, "database.row.set", new
        {
            databaseName = DatabaseName,
            assetId = KnownAssetId,
            fieldName = "Level",
            rawValue = "9",
        });
        Assert.True(edit.Success, edit.Error);

        var added = await Dispatch(dispatcher, "database.row.add", new { databaseName = DatabaseName });
        Assert.True(added.Success, added.Error);
        var newRow = added.Output.GetProperty("rows").EnumerateArray()
            .Single(row => row.GetProperty("assetId").GetString() != KnownAssetId);
        var newAssetId = newRow.GetProperty("assetId").GetString();

        var saved = await Dispatch(dispatcher, "database.save", new { databaseName = DatabaseName });

        Assert.True(saved.Success, saved.Error);
        Assert.Equal("Content/Assets/Databases/Fixtures.database", saved.Output.GetProperty("path").GetString());
        Assert.True(saved.Output.GetProperty("verified").GetBoolean());

        var absolutePath = Path.Combine(fixture.RootPath, "Content", "Assets", "Databases", "Fixtures.database");
        var yaml = await File.ReadAllTextAsync(absolutePath);
        Assert.Contains("DataType: DatabaseCommandsFixtureComponent", yaml, StringComparison.Ordinal);
        Assert.Contains(KnownAssetId, yaml, StringComparison.Ordinal);
        Assert.Contains(newAssetId, yaml, StringComparison.Ordinal);

        var reloaded = DatabaseSerializer.LoadDatabase(absolutePath, strict: true);
        Assert.NotNull(reloaded);
        Assert.Equal(DatabaseName, reloaded!.Name);
        Assert.Equal(nameof(DatabaseCommandsFixtureComponent), reloaded.DatabaseType);
        var restored = reloaded.GetComponent(Guid.Parse(KnownAssetId));
        Assert.NotNull(restored);
        Assert.Equal(renamed, restored!.DisplayName);
        Assert.Equal(9, Assert.IsType<DatabaseCommandsFixtureComponent>(restored).Level);
        Assert.NotNull(reloaded.GetComponent(Guid.Parse(newAssetId)));
    }

    [Fact]
    public async Task DatabaseCommandsRejectUnknownDatabaseTypeFieldAndIdentity()
    {
        using var fixture = new DatabaseFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var unknownType = await Dispatch(dispatcher, "database.create", new
        {
            name = "Broken",
            typeName = "Not.A.DataComponent",
        });
        Assert.False(unknownType.Success);

        var duplicateName = await Dispatch(dispatcher, "database.create", new
        {
            name = DatabaseName,
            typeName = typeof(DatabaseCommandsFixtureComponent).FullName,
        });
        Assert.False(duplicateName.Success);

        var unknownDatabase = await Dispatch(dispatcher, "database.describe", new { databaseName = "Missing" });
        Assert.False(unknownDatabase.Success);

        var addToMissing = await Dispatch(dispatcher, "database.row.add", new { databaseName = "Missing" });
        Assert.False(addToMissing.Success);

        var unknownRow = await Dispatch(dispatcher, "database.row.set", new
        {
            databaseName = DatabaseName,
            assetId = "44444444-4444-4444-8444-444444444444",
            fieldName = "Level",
            rawValue = "1",
        });
        Assert.False(unknownRow.Success);

        var saveMissing = await Dispatch(dispatcher, "database.save", new { databaseName = "Missing" });
        Assert.False(saveMissing.Success);
    }

    [Fact]
    public async Task DatabaseCommandsDeclareMetadataAndChangedEvent()
    {
        using var fixture = new DatabaseFixture();
        var (_, _, session) = CreateDispatcher(fixture);
        var catalog = new CommandCatalog();
        DatabaseCommands.Register(catalog, session);

        var descriptions = (await catalog.DescribeAsync()).ToDictionary(item => item.Id);

        Assert.Equal(DatabaseCommandIds.OrderBy(id => id, StringComparer.Ordinal), descriptions.Keys.OrderBy(id => id, StringComparer.Ordinal));
        Assert.All(descriptions.Values, metadata => Assert.False(metadata.Undoable));
        Assert.All(descriptions.Values, metadata => Assert.Contains(
            metadata.Permissions,
            permission => permission.StartsWith("database:", StringComparison.Ordinal)));
        Assert.Equal("DatabaseChanged", EditorEventTypes.DatabaseChanged);
        Assert.DoesNotContain(EditorEventTypes.DatabaseChanged, descriptions["database.list"].EmittedEvents);
        Assert.DoesNotContain(EditorEventTypes.DatabaseChanged, descriptions["database.describe"].EmittedEvents);
        Assert.False(descriptions["database.list"].MutatesScene);
        Assert.False(descriptions["database.describe"].MutatesScene);
        foreach (var id in DatabaseCommandIds.Where(id => id is not ("database.list" or "database.describe")))
        {
            Assert.Contains(EditorEventTypes.DatabaseChanged, descriptions[id].EmittedEvents);
            Assert.True(descriptions[id].MutatesScene);
        }
    }

    private static async Task<CommandResult> Dispatch(CommandDispatcher dispatcher, string id, object input)
        => await dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static (CommandDispatcher Dispatcher, List<EditorEvent> Published, EditorSceneSession Session) CreateDispatcher(
        DatabaseFixture fixture)
    {
        var session = new EditorSceneSession(new UserSettingsService(fixture.SettingsPath));
        session.OpenProject(fixture.ProjectInfo);

        var catalog = new CommandCatalog();
        DatabaseCommands.Register(catalog, session);
        var eventBus = new EventBus();
        var published = new List<EditorEvent>();
        eventBus.Subscribe(published.Add);
        return (
            new CommandDispatcher(catalog, eventBus, new DirtyState(eventBus), new UndoStack()),
            published,
            session);
    }

    private sealed class DatabaseFixture : IDisposable
    {
        public DatabaseFixture()
        {
            RootPath = Path.Combine(Path.GetTempPath(), $"t2d-database-commands-{Guid.NewGuid():N}");
            SettingsPath = Path.Combine(RootPath, "settings.json");
            DatabasesRoot = Path.Combine(RootPath, "Content", "Assets", "Databases");
            Directory.CreateDirectory(DatabasesRoot);

            var context = new EngineContext
            {
                CurrentProjectRoot = RootPath,
                CurrentProjectName = "DatabaseFixture",
            };
            var session = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: session) { SceneName = "Main" };
            scene.Spawn("Root", 0f, 0f);
            var sceneDirectory = Path.GetDirectoryName(Path.Combine(RootPath, ScenePath.Replace('/', Path.DirectorySeparatorChar)))!;
            Directory.CreateDirectory(sceneDirectory);
            SceneSerializer.SaveScene(scene, Path.Combine(RootPath, ScenePath.Replace('/', Path.DirectorySeparatorChar)));

            var database = new Database
            {
                Name = DatabaseName,
                DatabaseType = nameof(DatabaseCommandsFixtureComponent),
                ComponentDatabase = new Dictionary<Guid, DataComponent>
                {
                    [Guid.Parse(KnownAssetId)] = new DatabaseCommandsFixtureComponent
                    {
                        AssetID = Guid.Parse(KnownAssetId),
                        DisplayName = "Alpha",
                        Label = "alpha",
                        Level = 3,
                    },
                },
            };
            DatabaseSerializer.SaveDatabase(database, Path.Combine(DatabasesRoot, $"{DatabaseName}.database"));

            ProjectInfo = new ProjectInfoDto(
                RootPath,
                "DatabaseFixture",
                "1.0.0",
                "1",
                ScenePath,
                new[] { ScenePath },
                new[] { "Desktop" });
        }

        public string RootPath { get; }
        public string SettingsPath { get; }
        public string DatabasesRoot { get; }
        public ProjectInfoDto ProjectInfo { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                {
                    Directory.Delete(RootPath, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

public sealed class DatabaseCommandsFixtureComponent : DataComponent
{
    public override string DisplayName { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public int Level { get; set; }

    [DatabaseIgnore]
    public string InternalNote { get; set; } = "hidden";

    [Browsable(false)]
    public int HiddenByBrowsable { get; set; } = 7;
}
