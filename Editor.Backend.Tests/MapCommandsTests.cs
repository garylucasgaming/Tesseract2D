using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the React tilemap tool. All tile identity/value state must stay
/// inside the live Map; command results carry DTOs, never a Map or DataComponent.
/// </summary>
public sealed class MapCommandsTests
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string DatabaseName = "Tiles";
    private const string TexturePath = "Assets/Textures/tiles.png";
    private const string FirstRowId = "11111111-1111-4111-8111-111111111111";
    private const string SecondRowId = "22222222-2222-4222-8222-222222222222";
    private const string UnknownRowId = "99999999-9999-4999-8999-999999999999";
    private const string TextureDataUrlPrefix = "data:image/png;base64,";

    private static readonly byte[] MinimalPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00,
    ];

    private static readonly string[] MapCommandIds =
    {
        "map.list",
        "map.select",
        "map.paint.mode.set",
        "map.tile.custom-value.set",
        "map.tile.paint",
        "map.tile.select",
        "map.tile.size",
        "map.tile.type.set",
        "map.tile.value.set",
    };

    [Fact]
    public async Task MapListReturnsSceneMapsAndActiveMap()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.list", new { });

        Assert.True(result.Success, result.Error);
        Assert.Equal("TestMap", result.Output.GetProperty("activeMapName").GetString());
        var maps = result.Output.GetProperty("maps").EnumerateArray().ToArray();
        Assert.Equal(2, maps.Length);
        Assert.Contains(maps, map =>
            map.GetProperty("name").GetString() == "TestMap" &&
            map.GetProperty("width").GetInt32() == 25 &&
            map.GetProperty("height").GetInt32() == 19 &&
            map.GetProperty("texturePath").GetString() == TexturePath &&
            map.GetProperty("databaseName").GetString() == DatabaseName &&
            map.GetProperty("active").GetBoolean());
        Assert.Contains(maps, map => map.GetProperty("name").GetString() == "Second" &&
            map.GetProperty("width").GetInt32() == 8 && map.GetProperty("height").GetInt32() == 6);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task MapSelectChangesActiveMapAndReturnsItsPicker()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var selected = await Dispatch(dispatcher, "map.select", new { mapName = "Second" });

        Assert.True(selected.Success, selected.Error);
        Assert.Equal("Second", selected.Output.GetProperty("mapName").GetString());
        Assert.Equal(8, selected.Output.GetProperty("gridWidth").GetInt32());
        Assert.Equal(6, selected.Output.GetProperty("gridHeight").GetInt32());

        var sized = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 32, scale = 1 });
        Assert.True(sized.Success, sized.Error);
        Assert.Equal("Second", sized.Output.GetProperty("mapName").GetString());
    }

    [Fact]
    public async Task MapListIncludesPickerWithLoadableTextureDataUrl()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.list", new { });

        Assert.True(result.Success, result.Error);
        var picker = result.Output.GetProperty("picker");
        Assert.Equal(1, picker.GetProperty("textureWidth").GetInt32());
        Assert.Equal(1, picker.GetProperty("textureHeight").GetInt32());

        var dataUrl = picker.GetProperty("textureDataUrl").GetString() ?? string.Empty;
        Assert.StartsWith(TextureDataUrlPrefix, dataUrl, StringComparison.Ordinal);
        var png = Convert.FromBase64String(dataUrl.Substring(TextureDataUrlPrefix.Length));
        Assert.Equal(MinimalPng, png);
        Assert.DoesNotContain(published, item => item.Type == EditorEventTypes.DirtyStateChanged);
    }

    [Fact]
    public async Task PickerReadCommandsDoNotMarkDirtyButMapSelectEmitsGeometry()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);
        var mapChangedBefore = published.Count(item => item.Type == EditorEventTypes.MapTileChanged);

        var list = await Dispatch(dispatcher, "map.list", new { });
        var selected = await Dispatch(dispatcher, "map.select", new { mapName = "TestMap" });

        Assert.True(list.Success, list.Error);
        Assert.True(selected.Success, selected.Error);
        Assert.True(list.Output.TryGetProperty("picker", out _));
        Assert.True(selected.Output.TryGetProperty("picker", out _));
        Assert.Equal(32, map.TileSize);
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));

        // map.select emits MapTileChanged (geometry only, no dirty state) so the
        // native paint router learns the new map's grid when the map changes.
        Assert.Equal(mapChangedBefore + 1, published.Count(item => item.Type == EditorEventTypes.MapTileChanged));
        Assert.Equal("map.select", published.Last(item => item.Type == EditorEventTypes.MapTileChanged).Source);
    }

    [Fact]
    public async Task MapTileTypeSetRejectsUnknownRowWithoutMutatingMapOrScale()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var setup = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 16, scale = 2 });
        Assert.True(setup.Success, setup.Error);

        var before = await Dispatch(dispatcher, "map.list", new { });
        Assert.Equal(2, before.Output.GetProperty("picker").GetProperty("scale").GetDouble());
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var rejected = await Dispatch(dispatcher, "map.tile.type.set", new
        {
            tileIndex = 1,
            rowId = UnknownRowId,
        });

        Assert.False(rejected.Success);
        Assert.Contains("Unknown tile row id", FailureMessage(published));
        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(16, map.TileSize);
        var after = await Dispatch(dispatcher, "map.list", new { });
        Assert.Equal(2, after.Output.GetProperty("picker").GetProperty("scale").GetDouble());
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileTypeSetRejectsNegativeTileIndexWithoutMutatingMap()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var rejected = await Dispatch(dispatcher, "map.tile.type.set", new
        {
            tileIndex = -1,
            rowId = FirstRowId,
        });

        Assert.False(rejected.Success);
        Assert.Contains("tileIndex", FailureMessage(published));
        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(32, map.TileSize);
        Assert.False(map.TileIndexDataDictionary.ContainsKey(-1));
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileCustomValueSetRejectsOutOfRangeValueWithoutMutatingMap()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var rejected = await Dispatch(dispatcher, "map.tile.custom-value.set", new
        {
            tileIndex = 1,
            value = -10000,
        });

        Assert.False(rejected.Success);
        Assert.Contains("value", FailureMessage(published));
        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(32, map.TileSize);
        Assert.Equal(11, map.TileProperties[1]);
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileSizeAppliesScaleToPickerCellGrid()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var sized = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 16, scale = 2 });
        Assert.True(sized.Success, sized.Error);
        var valued = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 1, value = 7 });
        Assert.True(valued.Success, valued.Error);
        var result = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = FirstRowId });

        Assert.True(result.Success, result.Error);
        Assert.Equal(16, result.Output.GetProperty("tileSize").GetInt32());
        Assert.Equal(2, result.Output.GetProperty("scale").GetDouble());
        Assert.Equal(32, result.Output.GetProperty("cellPixels").GetInt32());
        Assert.Equal(25, result.Output.GetProperty("gridWidth").GetInt32());
        Assert.Equal(19, result.Output.GetProperty("gridHeight").GetInt32());
        Assert.Equal(475, result.Output.GetProperty("cellCount").GetInt32());
        Assert.Equal(TexturePath, result.Output.GetProperty("texturePath").GetString());
        Assert.Equal(DatabaseName, result.Output.GetProperty("databaseName").GetString());
        Assert.Contains(FirstRowId, result.Output.GetProperty("rowIds").EnumerateArray()
            .Select(id => id.GetString()));
        Assert.Equal(7, result.Output.GetProperty("values").GetProperty("1").GetInt32());
    }

    [Fact]
    public async Task MapTilePaintStoresSelectedRowIdAndValueInMapCell()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var paintMode = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var size = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 32, scale = 1 });
        Assert.True(size.Success, size.Error);
        var value = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 1, value = 7 });
        Assert.True(value.Success, value.Error);
        var bound = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = FirstRowId });
        Assert.True(bound.Success, bound.Error);

        var painted = await Dispatch(dispatcher, "map.tile.paint", new { x = 2, y = 3 });

        Assert.True(painted.Success, painted.Error);
        Assert.Equal("TestMap", painted.Output.GetProperty("mapName").GetString());
        Assert.Equal(2, painted.Output.GetProperty("x").GetInt32());
        Assert.Equal(3, painted.Output.GetProperty("y").GetInt32());
        Assert.Equal(FirstRowId, painted.Output.GetProperty("rowId").GetString());
        Assert.Equal(7, painted.Output.GetProperty("value").GetInt32());

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(7, map.GetGridValue(2, 3));
        Assert.Equal(Guid.Parse(FirstRowId), map.GetTileDataId(2, 3));
        Assert.Equal(TexturePath, map.TileSetPath);
        Assert.Equal(7, map.GetCustomValueForTile(1));

        var changed = published.Last(item =>
            item.Type == EditorEventTypes.MapTileChanged && item.Source == "map.tile.paint");
        Assert.Equal(FirstRowId, changed.Payload.GetProperty("rowId").GetString());
        Assert.Equal(7, changed.Payload.GetProperty("value").GetInt32());
        var dirty = published.Last(item => item.Type == EditorEventTypes.DirtyStateChanged);
        Assert.True(dirty.Payload.GetProperty("dirty").GetBoolean());
        Assert.Equal("map.tile.paint", dirty.Source);
    }

    [Fact]
    public async Task MapTileValueSetUpdatesCellWithoutChangingTexture()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var paintMode = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var result = await Dispatch(dispatcher, "map.tile.value.set", new { x = 4, y = 5, value = 99 });

        Assert.True(result.Success, result.Error);
        Assert.Equal(99, result.Output.GetProperty("value").GetInt32());
        Assert.Equal(4, result.Output.GetProperty("x").GetInt32());
        Assert.Equal(5, result.Output.GetProperty("y").GetInt32());

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(99, map.GetGridValue(4, 5));
        Assert.Equal(TexturePath, map.TileSetPath);
        Assert.Contains(EditorEventTypes.MapTileChanged, published.Select(item => item.Type));
    }

    [Fact]
    public async Task MapCommandsRejectUnknownRowsMapsAndCellsWithReadableErrors()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);

        var unknownRow = await Dispatch(dispatcher, "map.tile.type.set", new
        {
            tileIndex = 1,
            rowId = UnknownRowId,
        });
        Assert.False(unknownRow.Success);
        Assert.Contains("Unknown tile row id", FailureMessage(published));

        var missingMap = await Dispatch(dispatcher, "map.select", new { mapName = "Missing" });
        Assert.False(missingMap.Success);
        Assert.Contains("Unknown map", FailureMessage(published));

        var setup = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 1, value = 7 });
        Assert.True(setup.Success, setup.Error);
        var bound = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = FirstRowId });
        Assert.True(bound.Success, bound.Error);
        var paintMode = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var outOfBounds = await Dispatch(dispatcher, "map.tile.paint", new { x = 99, y = 3 });
        Assert.False(outOfBounds.Success);
        Assert.Contains("outside map bounds", FailureMessage(published));

        var badSize = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 0, scale = 1 });
        Assert.False(badSize.Success);
        Assert.Contains("tileSize", FailureMessage(published));
    }

    [Fact]
    public async Task MapTilePaintRejectsMissingSelectedRow()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);
        var paintMode = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var result = await Dispatch(dispatcher, "map.tile.paint", new { x = 1, y = 1 });

        Assert.False(result.Success);
        Assert.Contains("No tile row is selected", FailureMessage(published));
    }

    [Fact]
    public async Task MapTileTypeSetBindsSelectedTileWithoutChangingSizeOrCell()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 3, rowId = FirstRowId });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(FirstRowId, picker.GetProperty("selectedRowId").GetString());
        Assert.Equal(32, picker.GetProperty("tileSize").GetInt32());
        Assert.Equal(1, picker.GetProperty("scale").GetDouble());
        var values = picker.GetProperty("values");
        Assert.Equal(11, values.GetProperty("1").GetInt32());
        Assert.False(values.TryGetProperty("3", out _));

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(0, map.GetGridValue(0, 0));
        Assert.Equal(Guid.Parse(FirstRowId), map.TileIndexDataDictionary[3].AssetID);
        Assert.Contains(published, item =>
            item.Type == EditorEventTypes.MapTileChanged && item.Source == "map.tile.type.set");
        Assert.Contains(published, item =>
            item.Type == EditorEventTypes.DirtyStateChanged && item.Source == "map.tile.type.set");
    }

    [Fact]
    public async Task MapTileCustomValueSetWritesTilePropertyNotGridCell()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 3, value = 17 });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(17, picker.GetProperty("values").GetProperty("3").GetInt32());

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(17, map.TileProperties[3]);
        Assert.Equal(11, map.TileProperties[1]);
        Assert.Equal(0, map.GetGridValue(0, 0));
    }

    [Fact]
    public async Task MapPaintModeSetIsNonMutatingAndEmitsModeEvent()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var result = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });

        Assert.True(result.Success, result.Error);
        Assert.True(result.Output.GetProperty("paintMode").GetBoolean());
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
        var changed = published.Last(item => item.Type == EditorEventTypes.MapPaintModeChanged);
        Assert.Equal("map.paint.mode.set", changed.Source);
        Assert.True(changed.Payload.GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task PaintRejectedWhenTilemapToolClosed()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        Assert.True(harness.Service.EffectivePaintMode);
        harness.Tools.Close(BuiltInToolIds.Tilemap);

        var paint = await Dispatch(harness.Dispatcher, "map.tile.paint", new { x = 1, y = 1 });
        var setValue = await Dispatch(harness.Dispatcher, "map.tile.value.set", new { x = 1, y = 1, value = 7 });

        Assert.False(paint.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, paint.Error);
        Assert.False(setValue.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, setValue.Error);
        Assert.Equal(0, harness.Session.RequireActiveScene().ActiveMap.GetGridValue(1, 1));
    }

    [Fact]
    public async Task PaintRejectedWhenToggleIsOff()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        var paint = await Dispatch(harness.Dispatcher, "map.tile.paint", new { x = 1, y = 1 });
        var setValue = await Dispatch(harness.Dispatcher, "map.tile.value.set", new { x = 1, y = 1, value = 7 });

        Assert.False(harness.Service.EffectivePaintMode);
        Assert.Equal(CommandErrors.EditorCommandBlocked, paint.Error);
        Assert.Equal(CommandErrors.EditorCommandBlocked, setValue.Error);
    }

    [Fact]
    public async Task PaintRejectedWhenViewportModeIsNotTilePaint()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        harness.Modes.Set(ViewportToolModes.Translate);

        var paint = await Dispatch(harness.Dispatcher, "map.tile.paint", new { x = 1, y = 1 });

        Assert.Equal(CommandErrors.EditorCommandBlocked, paint.Error);
    }

    [Fact]
    public async Task PaintRejectedWhileSimulationIsPlaying()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        var play = harness.Session.Play();
        Assert.Equal(SimulationModes.Playing, play.Mode);

        var paint = await Dispatch(harness.Dispatcher, "map.tile.paint", new { x = 1, y = 1 });

        Assert.Equal(CommandErrors.EditorCommandBlocked, paint.Error);
    }

    [Fact]
    public async Task PickerReportsEffectivePaintModeWhenViewportModeIsWrong()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        harness.Modes.Set(ViewportToolModes.Scale);

        var list = await Dispatch(harness.Dispatcher, "map.list", new { });

        Assert.True(list.Success, list.Error);
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task PaintModeTrueRejectedWhileTilemapToolClosed()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        harness.Tools.Close(BuiltInToolIds.Tilemap);
        var modeEventsBefore = harness.Published.Count(
            item => item.Type == EditorEventTypes.MapPaintModeChanged);

        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });

        Assert.False(enabled.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, enabled.Error);
        Assert.False(harness.Service.EffectivePaintMode);
        Assert.Equal(
            modeEventsBefore,
            harness.Published.Count(item => item.Type == EditorEventTypes.MapPaintModeChanged));

        // Reopening must not resurrect a latent request: paint stays off until explicitly enabled.
        harness.Tools.Open(BuiltInToolIds.Tilemap);
        var list = await Dispatch(harness.Dispatcher, "map.list", new { });
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
        var paint = await Dispatch(harness.Dispatcher, "map.tile.paint", new { x = 1, y = 1 });
        Assert.Equal(CommandErrors.EditorCommandBlocked, paint.Error);

        var explicitEnable = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(explicitEnable.Success, explicitEnable.Error);
        Assert.True(explicitEnable.Output.GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task PaintModeFalseIsAcceptedWhileTilemapToolClosed()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        harness.Tools.Close(BuiltInToolIds.Tilemap);

        var disabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = false });

        Assert.True(disabled.Success, disabled.Error);
        Assert.False(disabled.Output.GetProperty("paintMode").GetBoolean());
        Assert.False(harness.Service.EffectivePaintMode);

        harness.Tools.Open(BuiltInToolIds.Tilemap);
        var list = await Dispatch(harness.Dispatcher, "map.list", new { });
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task MapPickerProjectsTileTypeBindings()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        var database = map.TileDatabase!;
        map.TileIndexDataDictionary[3] = database.GetComponent(Guid.Parse(FirstRowId))!;
        map.TileIndexDataDictionary[4] = new MapCommandsFixtureTileComponent
        {
            AssetID = Guid.Parse(UnknownRowId),
            DisplayName = "Ghost",
        };
        map.TileIndexDataDictionary[5] = new MapCommandsFixtureTileComponent
        {
            AssetID = Guid.Parse(FirstRowId.ToUpperInvariant()),
            DisplayName = "Stone",
        };
        map.TileIndexDataDictionary[6] = new MapCommandsFixtureTileComponent
        {
            AssetID = Guid.Parse(UnknownRowId),
            DisplayName = "Stone",
        };

        var result = await Dispatch(dispatcher, "map.list", new { });

        Assert.True(result.Success, result.Error);
        var bindings = result.Output.GetProperty("picker").GetProperty("typeBindings");
        Assert.Equal(FirstRowId, bindings.GetProperty("3").GetString());
        Assert.False(bindings.TryGetProperty("4", out _));
        Assert.Equal(FirstRowId, bindings.GetProperty("5").GetString());
        Assert.Equal(FirstRowId, bindings.GetProperty("6").GetString());
    }

    [Fact]
    public async Task MapTileSelectLoadsStoredTypeAndValueWithoutWriting()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        map.TileIndexDataDictionary[3] = map.TileDatabase!.GetComponent(Guid.Parse(SecondRowId))!;
        map.TileProperties[3] = 17;
        map.RebuildTileDataGrid();
        var gridBefore = map.GetGridValue(0, 0);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var result = await Dispatch(dispatcher, "map.tile.select", new { tileIndex = 3 });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(SecondRowId, picker.GetProperty("selectedRowId").GetString());
        Assert.Equal(17, picker.GetProperty("values").GetProperty("3").GetInt32());
        Assert.Equal(gridBefore, map.GetGridValue(0, 0));
        Assert.Equal(Guid.Parse(SecondRowId), map.TileIndexDataDictionary[3].AssetID);
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileSelectOnUnboundTileReturnsBlankRowAndIndexValue()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;

        var result = await Dispatch(dispatcher, "map.tile.select", new { tileIndex = 3 });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(JsonValueKind.Null, picker.GetProperty("selectedRowId").ValueKind);
        Assert.False(picker.GetProperty("values").TryGetProperty("3", out _));
        Assert.False(map.TileIndexDataDictionary.ContainsKey(3));
    }

    [Fact]
    public async Task MapTileTypeSetWithBlankRowIdClearsBinding()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        map.SetGridValue(2, 2, 3);

        var bound = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 3, rowId = FirstRowId });
        Assert.True(bound.Success, bound.Error);
        Assert.IsType<MapCommandsFixtureTileComponent>(map.TileDataGrid[2, 2]);

        var cleared = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 3, rowId = "" });

        Assert.True(cleared.Success, cleared.Error);
        Assert.Equal(JsonValueKind.Null, cleared.Output.GetProperty("selectedRowId").ValueKind);
        Assert.False(map.TileIndexDataDictionary.ContainsKey(3));
        Assert.Null(map.TileDataGrid[2, 2]);
    }

    [Fact]
    public async Task MapTileSizeNoLongerAcceptsBindingFields()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.tile.size", new
        {
            tileSize = 32,
            scale = 1,
            tileIndex = 1,
            rowId = FirstRowId,
            value = 9,
        });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(32, picker.GetProperty("tileSize").GetInt32());
        Assert.Equal(1, picker.GetProperty("scale").GetDouble());
        Assert.Equal(JsonValueKind.Null, picker.GetProperty("selectedTileIndex").ValueKind);
        Assert.Equal(JsonValueKind.Null, picker.GetProperty("selectedRowId").ValueKind);
        Assert.Equal(11, picker.GetProperty("values").GetProperty("1").GetInt32());
        Assert.Equal(32, session.RequireActiveScene().ActiveMap.TileSize);
    }

    [Fact]
    public async Task MapCommandsDeclareExactlyNineCommandsAndEvents()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        var descriptions = (await harness.Catalog.DescribeAsync()).ToDictionary(item => item.Id);

        Assert.Equal(
            MapCommandIds.OrderBy(id => id, StringComparer.Ordinal),
            descriptions.Keys.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal("MapTileChanged", EditorEventTypes.MapTileChanged);
        Assert.Equal("MapPaintModeChanged", EditorEventTypes.MapPaintModeChanged);
        Assert.All(descriptions.Values, metadata => Assert.False(metadata.Undoable));
        Assert.False(descriptions["map.list"].MutatesScene);
        Assert.Empty(descriptions["map.list"].EmittedEvents);
        Assert.False(descriptions["map.select"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.select"].EmittedEvents);
        Assert.False(descriptions["map.tile.select"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.select"].EmittedEvents);
        Assert.Contains(descriptions["map.tile.select"].Permissions, permission => permission == "map:write");
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.size"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.paint"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.value.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.type.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.custom-value.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapPaintModeChanged, descriptions["map.paint.mode.set"].EmittedEvents);
        Assert.True(descriptions["map.tile.paint"].MutatesScene);
        Assert.True(descriptions["map.tile.value.set"].MutatesScene);
        Assert.True(descriptions["map.tile.type.set"].MutatesScene);
        Assert.True(descriptions["map.tile.custom-value.set"].MutatesScene);
        Assert.False(descriptions["map.paint.mode.set"].MutatesScene);
        Assert.Contains(descriptions["map.tile.paint"].Permissions, permission => permission == "map:write");
        Assert.Contains(descriptions["map.paint.mode.set"].Permissions, permission => permission == "map:write");
    }

    internal static Task<CommandResult> Dispatch(CommandDispatcher dispatcher, string id, object input)
        => dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static string FailureMessage(IReadOnlyList<EditorEvent> published)
        => published.Last(item => item.Type == EditorEventTypes.CommandFailed)
            .Payload.GetProperty("message").GetString() ?? string.Empty;

    private static (CommandDispatcher Dispatcher, List<EditorEvent> Published, EditorSceneSession Session) CreateDispatcher(
        MapFixture fixture)
    {
        var harness = CreateHarness(fixture);
        return (harness.Dispatcher, harness.Published, harness.Session);
    }

    internal static MapHarness CreateHarness(MapFixture fixture)
    {
        var settings = new UserSettingsService(fixture.SettingsPath);
        var session = new EditorSceneSession(settings);
        session.OpenProject(fixture.ProjectInfo);

        var eventBus = new EventBus();
        var published = new List<EditorEvent>();
        eventBus.Subscribe(published.Add);

        var registry = new ToolRegistry(
            BuiltInToolManifests.All.Append(new ToolManifestDto { Id = BuiltInToolIds.Tilemap, Title = "Tilemap" }),
            Array.Empty<string>());
        var tools = new ToolSession(registry, settings, eventBus);
        tools.Open(BuiltInToolIds.Tilemap);
        var modes = new ViewportToolModeService();
        modes.Set(ViewportToolModes.TilePaint);

        var catalog = new CommandCatalog();
        var service = MapCommands.RegisterCore(catalog, session, tools, modes);
        var coordinator = new PaintModeCoordinator(eventBus, service, tools, modes, session);
        var dispatcher = new CommandDispatcher(catalog, eventBus, new DirtyState(eventBus), new UndoStack());
        return new MapHarness(
            dispatcher,
            catalog,
            published,
            session,
            eventBus,
            tools,
            modes,
            service,
            coordinator);
    }

    internal sealed class MapHarness : IDisposable
    {
        public MapHarness(
            CommandDispatcher dispatcher,
            CommandCatalog catalog,
            List<EditorEvent> published,
            EditorSceneSession session,
            EventBus eventBus,
            ToolSession tools,
            ViewportToolModeService modes,
            MapToolService service,
            PaintModeCoordinator coordinator)
        {
            Dispatcher = dispatcher;
            Catalog = catalog;
            Published = published;
            Session = session;
            EventBus = eventBus;
            Tools = tools;
            Modes = modes;
            Service = service;
            Coordinator = coordinator;
        }

        public CommandDispatcher Dispatcher { get; }
        public CommandCatalog Catalog { get; }
        public List<EditorEvent> Published { get; }
        public EditorSceneSession Session { get; }
        public EventBus EventBus { get; }
        public ToolSession Tools { get; }
        public ViewportToolModeService Modes { get; }
        public MapToolService Service { get; }
        public PaintModeCoordinator Coordinator { get; }

        public void Dispose() => Coordinator.Dispose();
    }

    internal sealed class MapFixture : IDisposable
    {
        public MapFixture()
        {
            RootPath = Path.Combine(Path.GetTempPath(), $"t2d-map-commands-{Guid.NewGuid():N}");
            SettingsPath = Path.Combine(RootPath, "settings.json");
            DatabasesRoot = Path.Combine(RootPath, "Content", "Assets", "Databases");
            Directory.CreateDirectory(DatabasesRoot);
            var textureDir = Path.Combine(RootPath, "Content", "Assets", "Textures");
            Directory.CreateDirectory(textureDir);
            File.WriteAllBytes(Path.Combine(textureDir, "tiles.png"), MinimalPng);

            var database = new Database
            {
                Name = DatabaseName,
                DatabaseType = nameof(MapCommandsFixtureTileComponent),
                ComponentDatabase = new Dictionary<Guid, DataComponent>
                {
                    [Guid.Parse(FirstRowId)] = new MapCommandsFixtureTileComponent
                    {
                        AssetID = Guid.Parse(FirstRowId),
                        DisplayName = "Stone",
                        TileValue = 7,
                    },
                    [Guid.Parse(SecondRowId)] = new MapCommandsFixtureTileComponent
                    {
                        AssetID = Guid.Parse(SecondRowId),
                        DisplayName = "Water",
                        TileValue = 11,
                    },
                },
            };
            DatabaseSerializer.SaveDatabase(database, Path.Combine(DatabasesRoot, $"{DatabaseName}.database"));

            var context = new EngineContext
            {
                CurrentProjectRoot = RootPath,
                CurrentProjectName = "MapFixture",
            };
            var globals = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: globals) { SceneName = "Main" };
            scene.SceneMaps.Clear();

            var map = scene.AddNewMap(25, 19);
            map.MapName = "TestMap";
            map.TileSize = 32;
            map.TileSetPath = TexturePath;
            map.TileDatabaseName = DatabaseName;
            map.TileProperties[1] = 11;
            map.TileIndexDataDictionary[1] = database.ComponentDatabase[Guid.Parse(FirstRowId)];
            map.ContextScene = scene;

            var second = scene.AddNewMap(8, 6);
            second.MapName = "Second";
            second.TileSetPath = TexturePath;
            second.TileDatabaseName = DatabaseName;
            second.ContextScene = scene;
            scene.ActiveMapIndex = 0;

            var sceneFullPath = Path.Combine(RootPath, ScenePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(sceneFullPath)!);
            SceneSerializer.SaveScene(scene, sceneFullPath);

            ProjectInfo = new ProjectInfoDto(
                RootPath,
                "MapFixture",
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

public sealed class MapCommandsFixtureTileComponent : DataComponent
{
    public override string DisplayName { get; set; } = string.Empty;

    public int TileValue { get; set; }
}
