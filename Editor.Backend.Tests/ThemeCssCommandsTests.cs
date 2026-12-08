using System.Reflection;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The theme.usercss.* and theme.preset.* commands are file-backed and must
/// never touch the settings JSON: the css lives next to settings.json and the
/// enable flag in a sidecar state file owned by the backend.
/// </summary>
public class ThemeCssCommandsTests
{
    private const string UserCssGet = "theme.usercss.get";
    private const string UserCssSet = "theme.usercss.set";
    private const string UserCssClear = "theme.usercss.clear";
    private const string CssInfoGet = "theme.cssinfo.get";
    private const string PresetList = "theme.preset.list";
    private const string PresetApply = "theme.preset.apply";
    private const string PresetImport = "theme.preset.import";
    private const string SettingsChanged = "SettingsChanged";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    [Fact]
    public async Task ThemeCssCommandsAreDeclaredAsPublicBackendCommands()
    {
        using var harness = new Harness();

        var descriptions = await harness.Catalog.DescribeAsync();
        var byId = descriptions.ToDictionary(description => description.Id, StringComparer.Ordinal);

        foreach (var id in new[]
                 {
                     UserCssGet, UserCssSet, UserCssClear, CssInfoGet,
                     PresetList, PresetApply, PresetImport,
                 })
        {
            Assert.True(byId.TryGetValue(id, out var description), $"{id} must be listed by command.describe");
            Assert.False(description.Undoable);
            Assert.False(description.MutatesScene);
        }

        Assert.Contains("settings:read", byId[UserCssGet].Permissions);
        Assert.Contains("settings:manage", byId[UserCssSet].Permissions);
        Assert.Contains("settings:manage", byId[UserCssClear].Permissions);
        Assert.Contains("settings:read", byId[CssInfoGet].Permissions);
        Assert.Contains("settings:read", byId[PresetList].Permissions);
        Assert.Contains("settings:read", byId[PresetApply].Permissions);
        Assert.Contains("settings:manage", byId[PresetImport].Permissions);

        Assert.Contains(SettingsChanged, byId[UserCssSet].EmittedEvents);
        Assert.Contains(SettingsChanged, byId[UserCssClear].EmittedEvents);
        Assert.Empty(byId[UserCssGet].EmittedEvents);
        Assert.Empty(byId[PresetApply].EmittedEvents);

        var constant = typeof(EditorEventTypes).GetField(
            SettingsChanged,
            BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(constant);
        Assert.Equal(SettingsChanged, constant!.GetRawConstantValue());
    }

    [Fact]
    public async Task UserCssGetSetClearRoundTripWritesNextToSettingsNotInsideSettingsJson()
    {
        using var harness = new Harness();
        const string css = ".preferences-tool { padding: 42px; }";
        await harness.Settings.SaveAsync(new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string> { ["cyan"] = "#010203" },
        });
        var settingsBefore = await File.ReadAllBytesAsync(harness.SettingsPath);

        var setResult = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            UserCssSet,
            JsonSerializer.Deserialize<JsonElement>(
                $$"""{"css":{{JsonSerializer.Serialize(css)}}}""")));

        Assert.True(setResult.Success, setResult.Error);
        var cssPath = Path.Combine(Path.GetDirectoryName(harness.SettingsPath)!, "user-theme.css");
        Assert.True(File.Exists(cssPath), "user-theme.css must be written next to the settings file");
        Assert.Equal(css, await File.ReadAllTextAsync(cssPath));
        Assert.Equal(settingsBefore, await File.ReadAllBytesAsync(harness.SettingsPath));

        var getResult = await harness.Dispatcher.DispatchAsync(new CommandRequest(UserCssGet, EmptyInput));
        Assert.True(getResult.Success, getResult.Error);
        Assert.Equal(css, getResult.Output.GetProperty("userCss").GetString());
        Assert.False(getResult.Output.GetProperty("userCssEnabled").GetBoolean());

        // The css text never lands inside the settings JSON.
        var settingsText = await File.ReadAllTextAsync(harness.SettingsPath);
        Assert.DoesNotContain("preferences-tool", settingsText, StringComparison.Ordinal);
        Assert.DoesNotContain("userCss", settingsText, StringComparison.OrdinalIgnoreCase);

        var clearResult = await harness.Dispatcher.DispatchAsync(new CommandRequest(UserCssClear, EmptyInput));
        Assert.True(clearResult.Success, clearResult.Error);
        Assert.False(File.Exists(cssPath), "clear must delete the css file");
        var cleared = await harness.Dispatcher.DispatchAsync(new CommandRequest(UserCssGet, EmptyInput));
        Assert.Equal(string.Empty, cleared.Output.GetProperty("userCss").GetString());
        Assert.False(cleared.Output.GetProperty("userCssEnabled").GetBoolean());
        Assert.Equal(settingsBefore, await File.ReadAllBytesAsync(harness.SettingsPath));
    }

    [Fact]
    public async Task UserCssSetEmitsSettingsChangedPayloadForShellReapplication()
    {
        using var harness = new Harness();

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            UserCssSet,
            JsonSerializer.Deserialize<JsonElement>(
                """{"css":".tool-window { color: #fff; }","enabled":true}""")));

        Assert.True(result.Success, result.Error);
        var emitted = Assert.Single(result.Events);
        Assert.Equal(SettingsChanged, emitted.Type);
        Assert.Equal(".tool-window { color: #fff; }", emitted.Payload.GetProperty("userCss").GetString());
        Assert.True(emitted.Payload.GetProperty("userCssEnabled").GetBoolean());
        Assert.Equal(result.Output.GetRawText(), emitted.Payload.GetRawText());
        Assert.Single(harness.Published, published => published.Type == SettingsChanged);
    }

    [Fact]
    public async Task UserCssEnableFlagLivesInSidecarStateFileNotSettingsJson()
    {
        using var harness = new Harness();
        var settingsBefore = await harness.Settings.LoadAsync();
        await harness.Settings.SaveAsync(settingsBefore);
        var settingsBytes = await File.ReadAllBytesAsync(harness.SettingsPath);

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            UserCssSet,
            JsonSerializer.Deserialize<JsonElement>("""{"css":"body{}","enabled":true}""")));

        Assert.True(result.Success, result.Error);
        var statePath = Path.Combine(Path.GetDirectoryName(harness.SettingsPath)!, "user-theme.state.json");
        Assert.True(File.Exists(statePath), "the enable flag sidecar must sit next to the settings file");
        Assert.True(result.Output.GetProperty("userCssEnabled").GetBoolean());
        var reread = await harness.Dispatcher.DispatchAsync(new CommandRequest(UserCssGet, EmptyInput));
        Assert.True(reread.Output.GetProperty("userCssEnabled").GetBoolean());
        Assert.Equal(settingsBytes, await File.ReadAllBytesAsync(harness.SettingsPath));

        // Clear resets the flag too.
        await harness.Dispatcher.DispatchAsync(new CommandRequest(UserCssClear, EmptyInput));
        var afterClear = await harness.Dispatcher.DispatchAsync(new CommandRequest(UserCssGet, EmptyInput));
        Assert.False(afterClear.Output.GetProperty("userCssEnabled").GetBoolean());
    }

    [Fact]
    public async Task UserCssSetRejectsNonBooleanEnabled()
    {
        using var harness = new Harness();

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            UserCssSet,
            JsonSerializer.Deserialize<JsonElement>("""{"css":"body{}","enabled":"yes"}""")));

        Assert.False(result.Success);
    }

    [Fact]
    public async Task CssInfoGetReturnsGeneratedCssAndToleratesMissingFile()
    {
        using var harness = new Harness();
        await File.WriteAllTextAsync(harness.GeneratedCssPath, ":root { --t2d-void: #080416; }\n");

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(CssInfoGet, EmptyInput));
        Assert.True(result.Success, result.Error);
        Assert.Equal(":root { --t2d-void: #080416; }\n", result.Output.GetProperty("css").GetString());

        File.Delete(harness.GeneratedCssPath);
        var missing = await harness.Dispatcher.DispatchAsync(new CommandRequest(CssInfoGet, EmptyInput));
        Assert.True(missing.Success, missing.Error);
        Assert.Equal(string.Empty, missing.Output.GetProperty("css").GetString());
    }

    [Fact]
    public async Task PresetListDiscoversBuiltInAndUserImportedPresets()
    {
        using var harness = new Harness();
        var settingsBytes = await File.ReadAllBytesAsync(
            (await SaveSettingsAsync(harness)).Item1);

        var importResult = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            PresetImport,
            JsonSerializer.Deserialize<JsonElement>(
                """{"json":"{\"name\":\"Custom Night\",\"themeColors\":{\"cyan\":\"#00ff9d\",\"nope\":\"#123456\"}}"}""")));

        Assert.True(importResult.Success, importResult.Error);
        Assert.Equal("user", importResult.Output.GetProperty("source").GetString());
        Assert.Equal("#00FF9D", importResult.Output.GetProperty("themeColors").GetProperty("cyan").GetString());
        Assert.False(importResult.Output.GetProperty("themeColors").TryGetProperty("nope", out _));
        // The import copied the file into the user preset folder.
        Assert.True(Directory.Exists(harness.UserPresetDirectory));
        Assert.Contains(
            Path.GetFileName(importResult.Output.GetProperty("id").GetString()!) + ".json",
            Directory.GetFiles(harness.UserPresetDirectory).Select(Path.GetFileName));

        var list = await harness.Dispatcher.DispatchAsync(new CommandRequest(PresetList, EmptyInput));
        Assert.True(list.Success, list.Error);
        var presets = list.Output.GetProperty("presets");
        Assert.True(presets.GetArrayLength() >= 3, "built-in presets must be discovered");
        var byId = presets.EnumerateArray()
            .Select(preset => (
                id: preset.GetProperty("id").GetString(),
                source: preset.GetProperty("source").GetString()))
            .ToDictionary(entry => entry.id!, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("builtin", byId["default"].source);
        Assert.Equal("builtin", byId["mint-terminal"].source);
        Assert.Equal("user", byId[importResult.Output.GetProperty("id").GetString()!].source);

        Assert.Equal(settingsBytes, await File.ReadAllBytesAsync(harness.SettingsPath));
    }

    [Fact]
    public async Task PresetApplyReturnsTheTokenSetWithoutWritingSettings()
    {
        using var harness = new Harness();
        var (settingsPath, _) = await SaveSettingsAsync(harness);
        var settingsBytes = await File.ReadAllBytesAsync(settingsPath);

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            PresetApply,
            JsonSerializer.Deserialize<JsonElement>(
                """{"id":"mint-terminal","source":"builtin"}""")));

        Assert.True(result.Success, result.Error);
        Assert.Equal("Mint Terminal", result.Output.GetProperty("name").GetString());
        Assert.Equal("#00FF9D", result.Output.GetProperty("themeColors").GetProperty("cyan").GetString());
        Assert.Equal(settingsBytes, await File.ReadAllBytesAsync(settingsPath));
    }

    [Fact]
    public async Task PresetApplyRejectsUnknownIdAndImportRejectsJunk()
    {
        using var harness = new Harness();
        await SaveSettingsAsync(harness);

        var missing = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            PresetApply,
            JsonSerializer.Deserialize<JsonElement>("""{"id":"does-not-exist"}""")));
        Assert.False(missing.Success);

        var junk = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            PresetImport,
            JsonSerializer.Deserialize<JsonElement>("""{"json":"{ not json"}""")));
        Assert.False(junk.Success);

        var noTokens = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            PresetImport,
            JsonSerializer.Deserialize<JsonElement>(
                """{"json":"{\"name\":\"Empty\",\"themeColors\":{\"notAToken\":\"#123456\"}}"}""")));
        Assert.False(noTokens.Success);
    }

    private static async Task<(string Path, UserSettingsDto Settings)> SaveSettingsAsync(Harness harness)
    {
        var settings = new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string> { ["cyan"] = "#010203" },
        };
        await harness.Settings.SaveAsync(settings);
        return (harness.SettingsPath, settings);
    }

    private static JsonElement EmptyInput { get; } = JsonSerializer.Deserialize<JsonElement>("{}");

    private sealed class Harness : IDisposable
    {
        private readonly string _root;
        private readonly IDisposable _subscription;

        public Harness()
        {
            _root = Path.Combine(Path.GetTempPath(), $"t2d-theme-css-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
            SettingsPath = Path.Combine(_root, "settings.json");
            Settings = new UserSettingsService(SettingsPath);
            UserCss = new UserThemeCssService(SettingsPath);
            BuiltInPresetDirectory = Path.Combine(_root, "builtins", "presets");
            Directory.CreateDirectory(BuiltInPresetDirectory);
            File.WriteAllText(
                Path.Combine(BuiltInPresetDirectory, "default.json"),
                """{"name":"Default Synthwave","themeColors":{}}""");
            File.WriteAllText(
                Path.Combine(BuiltInPresetDirectory, "mint-terminal.json"),
                """{"name":"Mint Terminal","themeColors":{"cyan":"#00ff9d"}}""");
            UserPresetDirectory = Path.Combine(_root, "user-presets");
            Presets = new ThemePresetService(BuiltInPresetDirectory, UserPresetDirectory);
            GeneratedCssPath = Path.Combine(_root, "generated-theme.css");
            EventBus = new EventBus();
            Dirty = new DirtyState(EventBus);
            Undo = new UndoStack();
            Catalog = new CommandCatalog();
            ThemeCssCommands.Register(Catalog, UserCss, Presets, GeneratedCssPath);
            Dispatcher = new CommandDispatcher(Catalog, EventBus, Dirty, Undo);
            _subscription = EventBus.Subscribe(Published.Add);
        }

        public string SettingsPath { get; }

        public string BuiltInPresetDirectory { get; }

        public string UserPresetDirectory { get; }

        public string GeneratedCssPath { get; }

        public UserSettingsService Settings { get; }

        public UserThemeCssService UserCss { get; }

        public ThemePresetService Presets { get; }

        public EventBus EventBus { get; }

        public DirtyState Dirty { get; }

        public UndoStack Undo { get; }

        public CommandCatalog Catalog { get; }

        public CommandDispatcher Dispatcher { get; }

        public List<EditorEvent> Published { get; } = new();

        public void Dispose()
        {
            _subscription.Dispose();
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
