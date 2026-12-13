using Editor.Backend.Events;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Editor.Backend.Tests;

public class ToolSessionGeometryTests : IDisposable
{
    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly ToolRegistry _registry;
    private readonly ToolSession _session;

    public ToolSessionGeometryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-tool-geometry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _registry = new ToolRegistry(BuiltInToolManifests.All, new[] { _root });
        _session = new ToolSession(_registry, _settings, _eventBus);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task UpdateGeometryChangesOpenToolWindowGeometry()
    {
        await _session.InitializeAsync();
        _session.Open(BuiltInToolIds.Console);
        var geometry = new WindowGeometryDto(120, 340, 1024, 768);

        Assert.True(_session.UpdateGeometry(BuiltInToolIds.Console, geometry));

        var window = Assert.Single(_session.ListWindows());
        Assert.Equal(geometry, window.Geometry);
    }

    [Fact]
    public async Task UpdatedGeometryRoundTripsThroughFreshSessionIncludingMaximized()
    {
        await _session.InitializeAsync();
        _session.Open(BuiltInToolIds.Console);
        var geometry = new WindowGeometryDto(140, 260, 900, 480, IsMaximized: true);

        Assert.True(_session.UpdateGeometry(BuiltInToolIds.Console, geometry));

        var freshSettings = new UserSettingsService(_settings.SettingsPath);
        var freshRegistry = new ToolRegistry(BuiltInToolManifests.All, new[] { _root });
        var freshSession = new ToolSession(freshRegistry, freshSettings, new EventBus());
        await freshSession.InitializeAsync();

        var window = Assert.Single(freshSession.ListWindows());
        Assert.Equal(BuiltInToolIds.Console, window.Id);
        Assert.Equal(geometry, window.Geometry);
        Assert.True(window.Geometry!.IsMaximized);
    }

    [Fact]
    public async Task UpdateGeometryPersistsForKnownButClosedToolWithoutOpeningIt()
    {
        await _session.InitializeAsync();
        Assert.Empty(_session.ListWindows());
        var geometry = new WindowGeometryDto(10, 20, 640, 400);

        Assert.True(_session.UpdateGeometry(BuiltInToolIds.Inspector, geometry));

        Assert.Empty(_session.ListWindows());
        var saved = await _settings.LoadAsync();
        Assert.Equal(geometry, saved.WindowGeometryById[BuiltInToolIds.Inspector]);
        Assert.DoesNotContain(BuiltInToolIds.Inspector, saved.OpenBuiltInToolIds);
    }

    [Fact]
    public async Task UnknownIdUpdateReturnsFalseWithoutEventsOrSave()
    {
        await _session.InitializeAsync();
        var events = new List<EditorEvent>();
        using var subscription = _eventBus.Subscribe(events.Add);

        Assert.False(_session.UpdateGeometry("missing.tool", new WindowGeometryDto(1, 2, 3, 4)));
        Assert.Empty(events);

        var saved = await _settings.LoadAsync();
        Assert.False(saved.WindowGeometryById.ContainsKey("missing.tool"));
    }

    [Fact]
    public async Task ToolWindowWritesPreservePreferencesSavedBetweenSessionWrites()
    {
        await _session.InitializeAsync();
        _session.Open(BuiltInToolIds.Console);

        // Another writer (the Preferences "Save preferences" command, entity
        // icons, hierarchy order) persists user data between tool writes.
        var dto = await _settings.LoadAsync();
        dto.ThemeColors["cyan"] = "#FF0000";
        dto.ThemeFx["bloom"] = false;
        dto.EntityIconsByScene["Content/Assets/Scenes/Level1.scene"] = new Dictionary<string, EntityIconAssignmentDto>(
            StringComparer.Ordinal)
        {
            ["entity-1"] = new EntityIconAssignmentDto("circle", "#A78BFA", null),
        };
        await _settings.SaveAsync(dto);

        Assert.True(_session.UpdateGeometry(BuiltInToolIds.Console, new WindowGeometryDto(1, 2, 800, 600)));

        var saved = await _settings.LoadAsync();
        Assert.Equal("#FF0000", saved.ThemeColors["cyan"]);
        Assert.False(saved.ThemeFx["bloom"]);
        Assert.True(saved.ThemeFx["glow"]);
        Assert.True(saved.ThemeFx["viewportAmbientGlow"]);
        Assert.Equal(
            "#a78bfa",
            saved.EntityIconsByScene["Content/Assets/Scenes/Level1.scene"]["entity-1"].Color);
        Assert.Equal(new WindowGeometryDto(1, 2, 800, 600), saved.WindowGeometryById[BuiltInToolIds.Console]);
    }

    [Fact]
    public async Task OpenUsesManifestDefaultGeometryWhenNoSavedGeometryExists()
    {
        var defaultGeometry = new WindowGeometryDto(24, 36, 320, 720);
        var session = new ToolSession(RegistryWithDefault(defaultGeometry), _settings, _eventBus);
        await session.InitializeAsync();

        var window = session.Open(BuiltInToolIds.Console);

        Assert.Equal(defaultGeometry, window.Geometry);
    }

    [Fact]
    public async Task OpenRestoresLastClosedPlacementWhenRequestOmitsGeometry()
    {
        // A close keeps the final geometry in settings; reopening the tool in a
        // later run must come back where the user left it, not at the manifest
        // default. Explicit request geometry still wins.
        var savedGeometry = new WindowGeometryDto(50, 60, 1000, 700);
        await _settings.SaveAsync(new UserSettingsDto
        {
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                [BuiltInToolIds.Console] = savedGeometry,
            },
        });
        await _session.InitializeAsync();
        Assert.Empty(_session.ListWindows());

        var window = _session.Open(BuiltInToolIds.Console);

        Assert.Equal(savedGeometry, window.Geometry);
    }

    [Fact]
    public async Task InitializeUsesManifestDefaultForPersistedOpenToolWithoutSavedGeometry()
    {
        await _settings.SaveAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Console },
        });
        var defaultGeometry = new WindowGeometryDto(24, 36, 320, 720);
        var session = new ToolSession(RegistryWithDefault(defaultGeometry), _settings, _eventBus);

        await session.InitializeAsync();

        var window = Assert.Single(session.ListWindows());
        Assert.Equal(defaultGeometry, window.Geometry);
    }

    [Fact]
    public async Task SavedGeometryWinsOverManifestDefaultDuringInitialize()
    {
        var savedGeometry = new WindowGeometryDto(140, 260, 900, 480, IsMaximized: true);
        await _settings.SaveAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Console },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                [BuiltInToolIds.Console] = savedGeometry,
            },
        });
        var session = new ToolSession(
            RegistryWithDefault(new WindowGeometryDto(24, 36, 320, 720)), _settings, _eventBus);

        await session.InitializeAsync();

        var window = Assert.Single(session.ListWindows());
        Assert.Equal(savedGeometry, window.Geometry);
    }

    [Fact]
    public async Task ToolSessionClampsGeometryToManifestMinimum()
    {
        var small = new WindowGeometryDto(10, 20, 600, 300);
        var large = new WindowGeometryDto(30, 40, 1100, 800, IsMaximized: true);
        await _settings.SaveAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string>
            {
                BuiltInToolIds.Database,
                BuiltInToolIds.Console,
            },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                [BuiltInToolIds.Database] = small,
                [BuiltInToolIds.Console] = large,
            },
        });
        var session = new ToolSession(
            RegistryWithMinimum(720, 420), _settings, _eventBus);

        await session.InitializeAsync();

        var windows = session.ListWindows();
        var database = Assert.Single(windows, window => window.Id == BuiltInToolIds.Database);
        var console = Assert.Single(windows, window => window.Id == BuiltInToolIds.Console);
        Assert.Equal(new WindowGeometryDto(10, 20, 720, 420), database.Geometry);
        Assert.Equal(large, console.Geometry);
        Assert.Equal(720, database.MinWidth);
        Assert.Equal(420, database.MinHeight);
    }

    [Fact]
    public async Task UpdateGeometryOverridesManifestDefaultAndPersists()
    {
        var session = new ToolSession(
            RegistryWithDefault(new WindowGeometryDto(24, 36, 320, 720)), _settings, _eventBus);
        await session.InitializeAsync();
        session.Open(BuiltInToolIds.Console);
        var savedGeometry = new WindowGeometryDto(100, 200, 1024, 768);

        Assert.True(session.UpdateGeometry(BuiltInToolIds.Console, savedGeometry));

        Assert.Equal(savedGeometry, Assert.Single(session.ListWindows()).Geometry);
        var saved = await _settings.LoadAsync();
        Assert.Equal(savedGeometry, saved.WindowGeometryById[BuiltInToolIds.Console]);
    }

    [Fact]
    public void UpdateGeometryRejectsBlankIdAndNullGeometry()
    {
        Assert.Throws<ArgumentException>(() =>
            _session.UpdateGeometry("  ", new WindowGeometryDto(1, 2, 3, 4)));
        Assert.Throws<ArgumentNullException>(() =>
            _session.UpdateGeometry(BuiltInToolIds.Console, null!));
    }

    private static ToolRegistry RegistryWithDefault(WindowGeometryDto? defaultGeometry)
        => new(
            new[]
            {
                new ToolManifestDto
                {
                    Id = BuiltInToolIds.Console,
                    Title = "Console",
                    ApiVersion = 1,
                    Surface = "react",
                    Dock = "bottom",
                    DefaultGeometry = defaultGeometry,
                },
            },
            Array.Empty<string>());

    private static ToolRegistry RegistryWithMinimum(int minWidth, int minHeight)
        => new(
            new[]
            {
                new ToolManifestDto
                {
                    Id = BuiltInToolIds.Database,
                    Title = "Database",
                    ApiVersion = 1,
                    Surface = "react",
                    Dock = "center",
                    MinWidth = minWidth,
                    MinHeight = minHeight,
                },
                new ToolManifestDto
                {
                    Id = BuiltInToolIds.Console,
                    Title = "Console",
                    ApiVersion = 1,
                    Surface = "react",
                    Dock = "bottom",
                },
            },
            Array.Empty<string>());
}
