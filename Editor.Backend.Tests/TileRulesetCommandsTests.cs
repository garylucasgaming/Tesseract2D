using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 4b ruleset lifecycle: map.ruleset.get/create/load/set/save plus
/// per-family CRUD with overrides and variants. Mutations auto-save the bound
/// .tilerules.yaml asset under the project, and the map's TileRulesetPath
/// binding follows create/set. Every command emits MapTileChanged so the
/// renderer/overlay glue stays in sync.
/// </summary>
public sealed class TileRulesetCommandsTests
{
    [Fact]
    public async Task CreateBindsActiveMapAndWritesAsset()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);

        var result = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Grass Rules" });
        Assert.True(result.Success, result.Error);

        var map = harness.Session.RequireActiveScene().ActiveMap;
        var state = AssertState(result.Output, map.MapName);
        Assert.False(string.IsNullOrWhiteSpace(state.Path));
        Assert.True(state.FileExists);
        Assert.Empty(state.Families);
        Assert.Equal("Grass Rules", state.RulesetName);

        // The map carries the binding and the asset exists on disk under the project.
        Assert.Equal(state.Path, map.TileRulesetPath);
        var absolute = Path.Combine(fixture.RootPath, state.Path!.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(absolute));
        Assert.EndsWith(".tilerules.yaml", absolute, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateRejectsBlankName()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);

        var rejected = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "" });
        Assert.False(rejected.Success);
        Assert.False(harness.Session.RequireActiveScene().ActiveMap.TileRulesetPath.Length > 0);
    }

    [Fact]
    public async Task FamilyCrudRoundTripsAndReDefaultsTemplatePerMode()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });

        var added = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = 7,
            matchMode = "Dir4",
        });
        Assert.True(added.Success, added.Error);
        var family = AssertFamily(added.Output, 7);
        Assert.Equal("Dir4", family.MatchMode);
        Assert.Equal(16, family.SlotCount);
        Assert.Equal(4, family.TemplateColumns);
        Assert.Equal(4, family.TemplateRows);

        // Switching match mode re-defaults the region to the mode's slot count.
        var updated = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.update", new
        {
            customValue = 7,
            matchMode = "Dir8",
        });
        family = AssertFamily(updated.Output, 7);
        Assert.Equal(47, family.SlotCount);
        Assert.Equal(8, family.TemplateColumns);
        Assert.Equal(6, family.TemplateRows);

        // Name and region edits stick; a too-small region is rejected.
        var renamed = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.update", new
        {
            customValue = 7,
            name = "Grassland",
            templateColumns = 6,
        });
        Assert.False(renamed.Success, "A 6x6 region cannot cover the 47 dir8 slots.");

        var region = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.update", new
        {
            customValue = 7,
            templateX = 2,
            templateY = 1,
            templateColumns = 8,
            templateRows = 6,
        });
        family = AssertFamily(region.Output, 7);
        Assert.Equal("Grassland", family.Name);
        Assert.Equal(2, family.TemplateX);
        Assert.Equal(1, family.TemplateY);

        // Re-keying moves the family and collides are rejected.
        var rekeyed = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.update", new
        {
            customValue = 7,
            newCustomValue = 9,
        });
        AssertFamily(rekeyed.Output, 9);

        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Dirt",
            customValue = 4,
            matchMode = "Dir4",
        });
        var collision = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.update", new
        {
            customValue = 4,
            newCustomValue = 9,
        });
        Assert.False(collision.Success);

        var removed = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.remove", new { customValue = 9 });
        Assert.Empty(AssertState(removed.Output, "TestMap").Families.Where(f => f.CustomValue == 9));
        Assert.Single(AssertState(removed.Output, "TestMap").Families);
    }

    [Fact]
    public async Task FamilyAddRejectsZeroAndDuplicateCustomValues()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });

        var zero = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Zero",
            customValue = 0,
            matchMode = "Dir4",
        });
        Assert.False(zero.Success, "Custom value 0 means an empty cell and cannot govern a family.");

        var first = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = 7,
            matchMode = "Dir4",
        });
        Assert.True(first.Success, first.Error);

        var duplicate = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Other",
            customValue = 7,
            matchMode = "Dir4",
        });
        Assert.False(duplicate.Success);

        var badMode = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Bad",
            customValue = 8,
            matchMode = "Hex",
        });
        Assert.False(badMode.Success);
    }

    [Fact]
    public async Task OverridesAndVariantsRoundTrip()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = 7,
            matchMode = "Dir4",
        });

        var set = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.override.set", new
        {
            customValue = 7,
            neighborMask = 5,
            sheetTileIndex = 42,
        });
        Assert.Equal(42, AssertFamily(set.Output, 7).Overrides.Single(o => o.NeighborMask == 5).SheetTileIndex);

        // Same mask replaces the row instead of duplicating it.
        var replaced = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.override.set", new
        {
            customValue = 7,
            neighborMask = 5,
            sheetTileIndex = 43,
        });
        var overrides = AssertFamily(replaced.Output, 7).Overrides;
        Assert.Single(overrides);
        Assert.Equal(43, overrides[0].SheetTileIndex);

        var removed = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.override.remove", new
        {
            customValue = 7,
            neighborMask = 5,
        });
        Assert.Empty(AssertFamily(removed.Output, 7).Overrides);

        var weighted = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.variant.set", new
        {
            customValue = 7,
            sheetTileIndex = 11,
            weight = 3,
        });
        Assert.Equal(3, AssertFamily(weighted.Output, 7).Variants.Single(v => v.SheetTileIndex == 11).Weight);

        var variantRemoved = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.variant.remove", new
        {
            customValue = 7,
            sheetTileIndex = 11,
        });
        Assert.Empty(AssertFamily(variantRemoved.Output, 7).Variants);

        var badWeight = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.variant.set", new
        {
            customValue = 7,
            sheetTileIndex = 11,
            weight = 0,
        });
        Assert.False(badWeight.Success);

        var badMask = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.override.set", new
        {
            customValue = 7,
            neighborMask = 300,
            sheetTileIndex = 1,
        });
        Assert.False(badMask.Success);
    }

    [Fact]
    public async Task SavePersistsAndLoadRoundTripsFamilies()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = 7,
            matchMode = "Dir4",
        });
        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.variant.set", new
        {
            customValue = 7,
            sheetTileIndex = 11,
        });

        // Auto-save already wrote the asset; drop it to prove save rebuilds it.
        var bound = harness.Session.RequireActiveScene().ActiveMap.TileRulesetPath;
        var absolute = Path.Combine(fixture.RootPath, bound.Replace('/', Path.DirectorySeparatorChar));
        File.Delete(absolute);
        Assert.False(File.Exists(absolute));

        var saved = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.save", new { });
        Assert.True(saved.Success, saved.Error);
        Assert.True(File.Exists(absolute));

        // A fresh session sees the same families through load.
        var reloaded = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.load", new { path = bound });
        var family = AssertFamily(reloaded.Output, 7);
        Assert.Equal("Grass", family.Name);
        Assert.Equal(11, family.Variants.Single().SheetTileIndex);
        Assert.True(AssertState(reloaded.Output, "TestMap").FileExists);
    }

    [Fact]
    public async Task SetBindsMapToAssetAndLoadsFamilies()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = 7,
            matchMode = "Dir4",
        });
        var bound = harness.Session.RequireActiveScene().ActiveMap.TileRulesetPath;

        // Unbind the map, then rebind through set: the families come back.
        harness.Session.RequireActiveScene().ActiveMap.TileRulesetPath = string.Empty;
        var set = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.set", new { path = bound });
        Assert.True(set.Success, set.Error);
        var state = AssertState(set.Output, "TestMap");
        Assert.Equal(bound, state.Path);
        Assert.Single(state.Families);
        Assert.Equal(bound, harness.Session.RequireActiveScene().ActiveMap.TileRulesetPath);
    }

    [Fact]
    public async Task SetRejectsPathsOutsideProjectRoot()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);

        var escaped = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.set", new { path = "../outside.tilerules.yaml" });
        Assert.False(escaped.Success);
    }

    [Fact]
    public async Task SwitchingEditTargetRebindsWorkingState()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.family.add", new
        {
            name = "Grass",
            customValue = 7,
            matchMode = "Dir4",
        });

        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.setActive", new { mapName = "Second" });
        var state = AssertState(
            (await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.get", new { })).Output,
            "Second");
        // The second map never had a binding: the working state starts clean.
        Assert.Null(state.Path);
        Assert.Empty(state.Families);

        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.setActive", new { mapName = "TestMap" });
        var rebound = AssertState(
            (await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.get", new { })).Output,
            "TestMap");
        Assert.NotNull(rebound.Path);
        Assert.Single(rebound.Families);
    }

    [Fact]
    public async Task RulesetCommandsEmitMapTileChanged()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);

        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        Assert.Contains(harness.Published, published => published.Type == EditorEventTypes.MapTileChanged);
    }

    [Fact]
    public async Task AnimationSetRoundTripsAndAutoSaves()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });

        var set = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 17, 18, 19 },
            fps = 6,
            loop = false,
        });
        Assert.True(set.Success, set.Error);
        var animation = AssertAnimation(set.Output, 17);
        Assert.Equal(new[] { 17, 18, 19 }, animation.Frames);
        Assert.Equal(6, animation.Fps);
        Assert.False(animation.Loop);

        // Same sheet tile index replaces the row instead of duplicating it.
        var replaced = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 20, 21 },
        });
        var animations = AssertState(replaced.Output, "TestMap").Animations;
        Assert.Single(animations);
        Assert.Equal(new[] { 20, 21 }, animations[0].Frames);
        // Omitted fps/loop fall back to the defaults (8 fps, looping).
        Assert.Equal(8, animations[0].Fps);
        Assert.True(animations[0].Loop);

        // Auto-save already wrote the asset; drop it to prove the save cycle
        // rebuilds it with the animation (mirrors the family save test).
        var bound = harness.Session.RequireActiveScene().ActiveMap.TileRulesetPath;
        var absolute = Path.Combine(fixture.RootPath, bound.Replace('/', Path.DirectorySeparatorChar));
        File.Delete(absolute);

        var saved = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.save", new { });
        Assert.True(saved.Success, saved.Error);
        Assert.True(File.Exists(absolute));

        var reloaded = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.load", new { path = bound });
        Assert.True(reloaded.Success, reloaded.Error);
        Assert.Equal(new[] { 20, 21 }, AssertAnimation(reloaded.Output, 17).Frames);
    }

    [Fact]
    public async Task AnimationSetRejectsBadInput()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });

        var empty = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = Array.Empty<int>(),
        });
        Assert.False(empty.Success, "An animation needs at least one frame.");

        var negativeFrame = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 17, -1 },
        });
        Assert.False(negativeFrame.Success);

        var zeroFps = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 17 },
            fps = 0,
        });
        Assert.False(zeroFps.Success);

        var hugeFps = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 17 },
            fps = 61,
        });
        Assert.False(hugeFps.Success, "AnimationComponent caps fps at 60.");

        var negativeTile = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = -1,
            frames = new[] { 17 },
        });
        Assert.False(negativeTile.Success);
    }

    [Fact]
    public async Task AnimationRemoveRoundTrips()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 17, 18 },
        });

        var removed = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.remove", new
        {
            sheetTileIndex = 17,
        });
        Assert.True(removed.Success, removed.Error);
        Assert.Empty(AssertState(removed.Output, "TestMap").Animations);

        var missing = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.remove", new
        {
            sheetTileIndex = 17,
        });
        Assert.False(missing.Success);
    }

    [Fact]
    public async Task GetCarriesCurrentAnimations()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });

        var before = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.get", new { });
        Assert.Empty(AssertState(before.Output, "TestMap").Animations);

        await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 9,
            frames = new[] { 9, 10 },
        });

        var after = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.get", new { });
        Assert.Equal(new[] { 9, 10 }, AssertAnimation(after.Output, 9).Frames);
    }

    [Fact]
    public async Task AnimationCommandsEmitMapTileChanged()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        await MapCommandsTests.Dispatch(harness.Dispatcher, "map.ruleset.create", new { name = "Rules" });
        var before = harness.Published.Count;

        var set = await MapCommandsTests.Dispatch(harnessDispatcher(harness), "map.ruleset.animation.set", new
        {
            sheetTileIndex = 17,
            frames = new[] { 17, 18 },
        });
        Assert.True(set.Success, set.Error);
        Assert.True(harness.Published.Skip(before).Any(published => published.Type == EditorEventTypes.MapTileChanged));
    }

    private static RulesetAnimationDto AssertAnimation(JsonElement output, int sheetTileIndex)
    {
        var state = AssertState(output, "TestMap");
        var animation = state.Animations.FirstOrDefault(entry => entry.SheetTileIndex == sheetTileIndex)
                        ?? throw new Xunit.Sdk.XunitException($"No animation for sheet tile {sheetTileIndex}.");
        return animation;
    }

    private static CommandDispatcher harnessDispatcher(MapCommandsTests.MapHarness harness) => harness.Dispatcher;

    private static RulesetStateDto AssertState(JsonElement output, string mapName)
    {
        var state = output.Deserialize<RulesetStateDto>(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                     ?? throw new Xunit.Sdk.XunitException("Ruleset state payload was null.");
        Assert.Equal(mapName, state.MapName);
        return state;
    }

    private static RulesetFamilyDto AssertFamily(JsonElement output, int customValue)
    {
        var state = AssertState(output, "TestMap");
        var family = state.Families.FirstOrDefault(f => f.CustomValue == customValue)
                     ?? throw new Xunit.Sdk.XunitException($"No family for custom value {customValue}.");
        return family;
    }
}
