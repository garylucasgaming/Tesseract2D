using System.Reflection;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Editor.Backend.Tests;

public class ThemePreviewCommandsTests
{
    private const string SetId = "theme.preview.set";
    private const string ClearId = "theme.preview.clear";
    private const string PreviewEvent = "ThemePreviewChanged";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    [Fact]
    public async Task ThemePreviewCommandsAreDeclaredAsReadOnlyPreviewCommands()
    {
        using var harness = new Harness();

        var descriptions = await harness.Catalog.DescribeAsync();
        var byId = descriptions.ToDictionary(description => description.Id, StringComparer.Ordinal);

        Assert.True(byId.TryGetValue(SetId, out var set));
        Assert.True(byId.TryGetValue(ClearId, out var clear));
        Assert.False(set.Undoable);
        Assert.False(set.MutatesScene);
        Assert.Contains("settings:read", set.Permissions);
        Assert.Contains(PreviewEvent, set.EmittedEvents);
        Assert.Equal("themeColors", set.InputSchema.GetProperty("required")[0].GetString());
        Assert.Empty(clear.InputSchema.GetProperty("required").EnumerateArray());
        Assert.False(clear.Undoable);
        Assert.False(clear.MutatesScene);
        Assert.Contains("settings:read", clear.Permissions);
        Assert.Contains(PreviewEvent, clear.EmittedEvents);

        var constant = typeof(EditorEventTypes).GetField(
            PreviewEvent,
            BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(constant);
        Assert.Equal(PreviewEvent, constant!.GetRawConstantValue());
    }

    [Fact]
    public async Task ThemePreviewSetReturnsFullSettingsWithNormalizedDraftAndDoesNotWriteDisk()
    {
        using var harness = new Harness();
        await harness.Settings.SaveAsync(new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string> { ["cyan"] = "#010203" },
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                [BuiltInToolIds.Inspector] = new WindowGeometryDto(10, 20, 300, 200),
            },
        });
        var before = await File.ReadAllBytesAsync(harness.SettingsPath);

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            SetId,
            JsonSerializer.Deserialize<JsonElement>(
                """
                {"themeColors":{"cyan":"#abcdef","notAToken":"#123456","canvas":"bad"}}
                """)));

        Assert.True(result.Success, result.Error);
        var emitted = Assert.Single(result.Events);
        Assert.Equal(PreviewEvent, emitted.Type);
        Assert.Equal(result.Output.GetRawText(), emitted.Payload.GetRawText());
        var published = Assert.Single(harness.Published);
        Assert.Equal(PreviewEvent, published.Type);

        var output = JsonSerializer.Deserialize<UserSettingsDto>(result.Output.GetRawText(), JsonOptions);
        Assert.NotNull(output);
        Assert.Equal(3, output!.SchemaVersion);
        Assert.Equal(new[] { BuiltInToolIds.Hierarchy }, output.OpenBuiltInToolIds);
        Assert.Equal(10, output.WindowGeometryById[BuiltInToolIds.Inspector].X);
        Assert.Equal("#ABCDEF", output.ThemeColors["cyan"]);
        Assert.DoesNotContain("notAToken", output.ThemeColors.Keys);
        Assert.DoesNotContain("canvas", output.ThemeColors.Keys);
        Assert.Equal(before, await File.ReadAllBytesAsync(harness.SettingsPath));
        Assert.False(harness.Dirty.IsDirty);
        Assert.False(harness.Undo.CanUndo);
    }

    [Fact]
    public async Task ThemePreviewSetCarriesThemeFxAlongsideThemeColorsWithoutWritingDisk()
    {
        using var harness = new Harness();
        await harness.Settings.SaveAsync(new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string> { ["cyan"] = "#010203" },
        });
        var before = await File.ReadAllBytesAsync(harness.SettingsPath);

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            SetId,
            JsonSerializer.Deserialize<JsonElement>(
                """
                {"themeColors":{"cyan":"#abcdef"},"themeFx":{"glow":false,"bloom":true,"notAFxKey":false}}
                """)));

        Assert.True(result.Success, result.Error);
        var emitted = Assert.Single(result.Events);
        Assert.Equal(PreviewEvent, emitted.Type);
        // The published payload carries both blocks so the React shell and the
        // native viewport preview the same draft.
        Assert.True(emitted.Payload.TryGetProperty("themeColors", out _));
        Assert.True(emitted.Payload.TryGetProperty("themeFx", out _));

        var output = JsonSerializer.Deserialize<UserSettingsDto>(result.Output.GetRawText(), JsonOptions);
        Assert.NotNull(output);
        Assert.False(output!.ThemeFx["glow"]);
        Assert.True(output.ThemeFx["bloom"]);
        // A key missing from the draft normalizes back to enabled; unknown keys are dropped.
        Assert.True(output.ThemeFx["viewportAmbientGlow"]);
        Assert.DoesNotContain("notAFxKey", output.ThemeFx.Keys);
        Assert.Equal(before, await File.ReadAllBytesAsync(harness.SettingsPath));
    }

    [Fact]
    public async Task ThemePreviewSetWithoutThemeFxKeepsPersistedFx()
    {
        using var harness = new Harness();
        await harness.Settings.SaveAsync(new UserSettingsDto
        {
            ThemeFx = new Dictionary<string, bool> { ["glow"] = false },
        });

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            SetId,
            JsonSerializer.Deserialize<JsonElement>(
                """{"themeColors":{"cyan":"#abcdef"}}""")));

        Assert.True(result.Success, result.Error);
        var output = JsonSerializer.Deserialize<UserSettingsDto>(result.Output.GetRawText(), JsonOptions);
        Assert.NotNull(output);
        Assert.False(output!.ThemeFx["glow"]);
        Assert.True(output.ThemeFx["bloom"]);
        Assert.True(output.ThemeFx["viewportAmbientGlow"]);
    }

    [Fact]
    public async Task ThemePreviewSetRejectsNonBooleanFxValues()
    {
        using var harness = new Harness();

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            SetId,
            JsonSerializer.Deserialize<JsonElement>(
                """{"themeColors":{"cyan":"#abcdef"},"themeFx":{"glow":"yes"}}""")));

        Assert.False(result.Success);
    }

    [Fact]
    public async Task ThemePreviewClearReturnsPersistedSettingsAndDoesNotWriteDisk()
    {
        using var harness = new Harness();
        var persisted = new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string> { ["cyan"] = "#010203" },
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy },
        };
        await harness.Settings.SaveAsync(persisted);
        var before = await File.ReadAllBytesAsync(harness.SettingsPath);

        var result = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            ClearId,
            JsonSerializer.Deserialize<JsonElement>("{}")));

        Assert.True(result.Success, result.Error);
        var emitted = Assert.Single(result.Events);
        Assert.Equal(PreviewEvent, emitted.Type);
        Assert.Single(harness.Published);

        var output = JsonSerializer.Deserialize<UserSettingsDto>(result.Output.GetRawText(), JsonOptions);
        Assert.NotNull(output);
        Assert.Equal("#010203", output!.ThemeColors["cyan"]);
        Assert.Equal(new[] { BuiltInToolIds.Hierarchy }, output.OpenBuiltInToolIds);
        Assert.Equal(before, await File.ReadAllBytesAsync(harness.SettingsPath));
        Assert.False(harness.Dirty.IsDirty);
        Assert.False(harness.Undo.CanUndo);
    }

    private sealed class Harness : IDisposable
    {
        private readonly string _root;
        private readonly IDisposable _subscription;

        public Harness()
        {
            _root = Path.Combine(Path.GetTempPath(), $"t2d-theme-preview-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
            SettingsPath = Path.Combine(_root, "settings.json");
            Settings = new UserSettingsService(SettingsPath);
            EventBus = new EventBus();
            Dirty = new DirtyState(EventBus);
            Undo = new UndoStack();
            Catalog = new CommandCatalog();
            SettingsCommands.Register(Catalog, Settings);
            Dispatcher = new CommandDispatcher(Catalog, EventBus, Dirty, Undo);
            _subscription = EventBus.Subscribe(Published.Add);
        }

        public string SettingsPath { get; }

        public UserSettingsService Settings { get; }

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
