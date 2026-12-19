using System.Text.RegularExpressions;
using Engine.Core.ECS.Components;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Unique, nonempty AssetID validation for databases. A duplicate AssetID used
/// to silently overwrite the row imported earlier under the same ID, losing
/// data on import; loads must fail loudly instead (plan 35, section 2.4).
/// </summary>
public class DatabaseAssetIdUniquenessTests
{
    private const string DuplicateAssetIdYaml = """
        ID: aaaaaaaa-1111-2222-3333-444444444444
        DataType: TileDataComponent
        Name: DupeDb
        DataEntries:
          FirstTile:
            DisplayName: FirstTile
            TileType: Stone
            AssetID: 33333333-3333-4333-8333-333333333333
          SecondTile:
            DisplayName: SecondTile
            TileType: Water
            AssetID: 33333333-3333-4333-8333-333333333333
        """;

    [Fact]
    public void DuplicateAssetId_StrictLoad_FailsLoudly()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => DatabaseSerializer.LoadDatabaseFromString(DuplicateAssetIdYaml, strict: true));

        Assert.Contains("SecondTile", exception.Message);
        Assert.Contains("already used by another entry", exception.Message);
    }

    [Fact]
    public void DuplicateAssetId_LenientLoad_KeepsBothRowsAndSurfacesError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"t2d-db-dupe-{Guid.NewGuid():N}.database");
        File.WriteAllText(path, DuplicateAssetIdYaml);

        try
        {
            var database = DatabaseSerializer.LoadDatabase(path, strict: false, out var recovery);

            // No silent overwrite: both rows survive with distinct AssetIDs.
            Assert.NotNull(database);
            Assert.Equal(2, database.ComponentDatabase.Count);

            var firstId = Guid.Parse("33333333-3333-4333-8333-333333333333");
            var first = Assert.IsType<TileDataComponent>(database.GetComponent(firstId));
            Assert.Equal(TileType.Stone, first.TileType);

            var second = Assert.IsType<TileDataComponent>(database.GetComponent("SecondTile"));
            Assert.NotEqual(firstId, second.AssetID);
            Assert.NotEqual(Guid.Empty, second.AssetID);
            Assert.Equal(TileType.Water, second.TileType);

            // The error is surfaced to serialization via a recovery note.
            Assert.NotNull(recovery);
            Assert.Contains(recovery!.Notes, note => note.Contains("SecondTile") && note.Contains("already used by another entry"));
        }
        finally
        {
            if(File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void MissingAssetId_StrictLoad_FailsLoudly()
    {
        const string yaml = """
            ID: bbbbbbbb-1111-2222-3333-444444444444
            DataType: TileDataComponent
            Name: MissingIdDb
            DataEntries:
              NoIdTile:
                DisplayName: NoIdTile
                TileType: Water
            """;

        Assert.Throws<InvalidOperationException>(
            () => DatabaseSerializer.LoadDatabaseFromString(yaml, strict: true));
    }

    [Fact]
    public void AllZeroAssetId_StrictLoad_FailsLoudly()
    {
        const string yaml = """
            ID: bbbbbbbb-2222-2222-3333-444444444444
            DataType: TileDataComponent
            Name: ZeroIdDb
            DataEntries:
              ZeroIdTile:
                DisplayName: ZeroIdTile
                TileType: Water
                AssetID: 00000000-0000-0000-0000-000000000000
            """;

        Assert.Throws<InvalidOperationException>(
            () => DatabaseSerializer.LoadDatabaseFromString(yaml, strict: true));
    }

    [Fact]
    public void AllZeroAssetId_LenientLoad_RecoversWithoutOverwrite()
    {
        const string yaml = """
            ID: bbbbbbbb-3333-2222-3333-444444444444
            DataType: TileDataComponent
            Name: ZeroIdDb
            DataEntries:
              ZeroIdTile:
                DisplayName: ZeroIdTile
                TileType: Water
                AssetID: 00000000-0000-0000-0000-000000000000
            """;

        var database = DatabaseSerializer.LoadDatabaseFromString(yaml);

        Assert.NotNull(database);
        var row = Assert.IsType<TileDataComponent>(Assert.Single(database.ComponentDatabase).Value);
        Assert.NotEqual(Guid.Empty, row.AssetID);
        Assert.Equal("ZeroIdTile", row.DisplayName);
    }

    [Fact]
    public void ShippedTemplateDatabases_LoadCleanlyWithUniqueNonemptyAssetIds()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var templatesRoot = Path.Combine(repoRoot, "Templates");
        Assert.True(Directory.Exists(templatesRoot), $"Templates folder not found at {templatesRoot}");

        var databaseFiles = Directory
            .GetDirectories(templatesRoot)
            .Select(genre => Path.Combine(genre, "Content", "Assets", "Databases"))
            .Where(Directory.Exists)
            .SelectMany(Directory.GetFiles)
            .Where(file => file.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(databaseFiles);

        foreach(var file in databaseFiles)
        {
            var text = File.ReadAllText(file);

            // Every entry must carry a nonempty, unique, parseable AssetID.
            // This is the primary check: per-template data types live in
            // gameplay assemblies that are not loaded in this test project,
            // so the data-level scan covers every shipped file.
            var assetIdLines = Regex.Matches(text, @"AssetID:\s*(\S*)");
            Assert.True(assetIdLines.Count > 0, $"{file} declares no AssetID rows.");
            var ids = new HashSet<string>();
            foreach(Match match in assetIdLines)
            {
                var id = match.Groups[1].Value;
                Assert.True(id.Length > 0, $"{file} has an empty AssetID.");
                Assert.True(Guid.TryParse(id, out var guid), $"{file} has a malformed AssetID '{id}'.");
                Assert.NotEqual(Guid.Empty, guid);
                Assert.True(ids.Add(id), $"{file} declares duplicate AssetID '{id}'.");
            }

            // Loader-level check: a lenient load must be clean (no duplicate
            // / missing / invalid AssetID recovery note) and must not lose a
            // single row to an overwrite. Databases whose DataType resolves
            // in this test project import all rows; unresolved types load as
            // placeholders that keep every pending entry.
            var database = DatabaseSerializer.LoadDatabase(file, strict: false, out var recovery);
            Assert.True(database != null, $"{file} failed to load.");
            if(recovery != null)
                Assert.DoesNotContain(recovery.Notes, note => note.Contains("AssetID"));
            if(!database.IsPlaceholder)
                Assert.Equal(assetIdLines.Count, database.ComponentDatabase.Count);
        }
    }

    [Fact]
    public void ShippedPlatformerTiles_StoneAndStoneFillRowsAreDistinct()
    {
        // Regression for plan 35 section 2.4: stoneTile and stoneFillTile used
        // to share one AssetID, so stoneFillTile was overwritten on import.
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var path = Path.Combine(repoRoot, "Templates", "Platformer", "Content", "Assets", "Databases", "PlatformerTiles.database");

        var database = DatabaseSerializer.LoadDatabase(path, strict: true);

        Assert.NotNull(database);
        Assert.Equal(6, database.ComponentDatabase.Count);

        var stone = Assert.IsType<TileDataComponent>(database.GetComponent("stoneTile"));
        var stoneFill = Assert.IsType<TileDataComponent>(database.GetComponent("stoneFillTile"));
        Assert.NotEqual(stone.AssetID, stoneFill.AssetID);
        Assert.Equal(TileType.Stone, stone.TileType);
        Assert.Equal(TileType.Stone, stoneFill.TileType);
    }
}
