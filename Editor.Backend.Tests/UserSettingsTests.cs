using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

public class UserSettingsTests
{
    [Fact]
    public async Task MissingSettingsFileReturnsDefaultsWithSchemaVersionThreeAndEmptyThemeColors()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-missing-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);

        var settings = await service.LoadAsync();

        Assert.Equal(3, settings.SchemaVersion);
        Assert.Empty(settings.ThemeColors);
        Assert.True(settings.ThemeFx["glow"]);
        Assert.True(settings.ThemeFx["bloom"]);
        Assert.True(settings.ThemeFx["viewportAmbientGlow"]);
        Assert.Empty(settings.OpenBuiltInToolIds);
        Assert.Empty(settings.WindowGeometryById);
        Assert.Empty(settings.VisibilityById);
        Assert.Empty(settings.DockStateById);
        Assert.Empty(settings.RecentProjects);
        Assert.Empty(settings.LastUsedSceneByProject);
    }

    [Fact]
    public async Task PersistedBuiltInToolIdsExtendTheCanonicalGateForManifestTools()
    {
        // The host seeds the gate with every loaded built-in manifest id, so a
        // non-workspace built-in like project-settings keeps its window
        // placement across restarts; project-local ids stay unpersisted.
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-persisted-ids-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath, new[] { "project-settings" });
        await service.SaveAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { "project-settings", "project.bespoke" },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                ["project-settings"] = new WindowGeometryDto(30, 40, 760, 640),
                ["project.bespoke"] = new WindowGeometryDto(1, 2, 3, 4),
            },
        });

        var loaded = await service.LoadAsync();

        Assert.Equal(new[] { "project-settings" }, loaded.OpenBuiltInToolIds);
        Assert.Equal(
            new WindowGeometryDto(30, 40, 760, 640),
            loaded.WindowGeometryById["project-settings"]);
        Assert.DoesNotContain("project.bespoke", loaded.WindowGeometryById.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public async Task SchemaTwoSettingsLoadWithNoThemeColorsUsesEmptyOverrideMap()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-v2-theme-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsPath, """
            {
              "schemaVersion": 2,
              "openBuiltInToolIds": ["hierarchy"]
            }
            """);
        var service = new UserSettingsService(settingsPath);

        var settings = await service.LoadAsync();

        Assert.Empty(settings.ThemeColors);
        Assert.True(settings.ThemeFx["glow"]);
        Assert.True(settings.ThemeFx["bloom"]);
        Assert.True(settings.ThemeFx["viewportAmbientGlow"]);
        Assert.Equal(BuiltInToolIds.Hierarchy, Assert.Single(settings.OpenBuiltInToolIds));
    }

    [Fact]
    public async Task SettingsWithoutThemeFxNormalizeAllTogglesToTrue()
    {
        // A settings file written before the effect toggles existed must stay valid.
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-v2-fx-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsPath, """
            {
              "schemaVersion": 2,
              "themeColors": { "cyan": "#123456" },
              "openBuiltInToolIds": ["hierarchy"]
            }
            """);
        var service = new UserSettingsService(settingsPath);

        var settings = await service.LoadAsync();

        Assert.True(settings.ThemeFx["glow"]);
        Assert.True(settings.ThemeFx["bloom"]);
        Assert.True(settings.ThemeFx["viewportAmbientGlow"]);
    }

    [Fact]
    public async Task ThemeFxRoundTripsCanonicalKeysAndDropsUnknownKeys()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-fx-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            ThemeFx = new Dictionary<string, bool>
            {
                ["glow"] = false,
                ["BLOOM"] = true,
                ["notAFxKey"] = false,
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Equal(3, loaded.ThemeFx.Count);
        Assert.False(loaded.ThemeFx["glow"]);
        Assert.True(loaded.ThemeFx["bloom"]);
        Assert.True(loaded.ThemeFx["viewportAmbientGlow"]);
        Assert.DoesNotContain("notAFxKey", loaded.ThemeFx.Keys);
    }

    [Fact]
    public async Task PartialThemeFxMissingKeysNormalizeToTrue()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-fx-partial-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsPath, """
            {
              "schemaVersion": 3,
              "themeFx": { "glow": false }
            }
            """);
        var service = new UserSettingsService(settingsPath);

        var settings = await service.LoadAsync();

        Assert.False(settings.ThemeFx["glow"]);
        Assert.True(settings.ThemeFx["bloom"]);
        Assert.True(settings.ThemeFx["viewportAmbientGlow"]);
    }

    [Fact]
    public async Task ThemeColorOverridesRoundTripWithCanonicalKeysAndUppercaseHex()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-theme-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string>
            {
                ["cyan"] = "#123456",
                ["canvas"] = "#abcdef",
                ["gridMinor"] = "#24e6ff18",
                ["gridMajor"] = "#24E6FF",
                ["axisX"] = "#8b5cf6",
                ["axisY"] = "#ec4899",
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Equal(6, loaded.ThemeColors.Count);
        Assert.Equal("#123456", loaded.ThemeColors["cyan"]);
        Assert.Equal("#ABCDEF", loaded.ThemeColors["canvas"]);
        Assert.Equal("#24E6FF18", loaded.ThemeColors["gridMinor"]);
        Assert.Equal("#24E6FF", loaded.ThemeColors["gridMajor"]);
        Assert.Equal("#8B5CF6", loaded.ThemeColors["axisX"]);
        Assert.Equal("#EC4899", loaded.ThemeColors["axisY"]);
    }

    [Fact]
    public async Task UnknownThemeColorKeysAreDroppedDuringNormalization()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-theme-unknown-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string>
            {
                ["notAToken"] = "#123456",
                ["cyan"] = "#123456",
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.False(loaded.ThemeColors.ContainsKey("notAToken"));
        Assert.Equal("#123456", loaded.ThemeColors["cyan"]);
    }

    [Fact]
    public async Task MalformedThemeColorValuesAreDroppedDuringNormalization()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-theme-malformed-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string>
            {
                ["cyan"] = "24E6FF",
                ["canvas"] = "#24E6F",
                ["violet"] = "#GGGGGG",
                ["pink"] = "#24E6FF00FF",
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Empty(loaded.ThemeColors);
    }

    [Fact]
    public async Task EightDigitThemeColorValuesArePreserved()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-theme-alpha-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            ThemeColors = new Dictionary<string, string> { ["gridMinor"] = "#24e6ff18" },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Equal("#24E6FF18", loaded.ThemeColors["gridMinor"]);
    }

    [Fact]
    public async Task RoundTripPreservesOpenBuiltInToolIdsAndWindowGeometry()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-roundtrip-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var expected = new UserSettingsDto
        {
            SchemaVersion = 1,
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy, BuiltInToolIds.Inspector },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                [BuiltInToolIds.Hierarchy] = new WindowGeometryDto(120, 340, 1024, 768),
            },
            VisibilityById = new Dictionary<string, bool>
            {
                [BuiltInToolIds.Inspector] = false,
            },
        };

        await service.SaveAsync(expected);
        var loaded = await service.LoadAsync();

        Assert.Equal(2, loaded.OpenBuiltInToolIds.Count);
        Assert.Contains(BuiltInToolIds.Hierarchy, loaded.OpenBuiltInToolIds);
        Assert.Contains(BuiltInToolIds.Inspector, loaded.OpenBuiltInToolIds);
        Assert.True(loaded.WindowGeometryById.TryGetValue(BuiltInToolIds.Hierarchy, out var geometry));
        Assert.Equal(120, geometry.X);
        Assert.Equal(340, geometry.Y);
        Assert.Equal(1024, geometry.Width);
        Assert.Equal(768, geometry.Height);
        Assert.False(geometry.IsMaximized);
        Assert.True(loaded.VisibilityById.TryGetValue(BuiltInToolIds.Inspector, out var visible));
        Assert.False(visible);
    }

    [Fact]
    public async Task RoundTripPreservesPinnedToolIds()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-pins-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var expected = new UserSettingsDto
        {
            PinnedToolIds = new List<string>
            {
                BuiltInToolIds.Console,
                BuiltInToolIds.Assets,
                "author.custom-tool",
            },
        };

        await service.SaveAsync(expected);
        var loaded = await service.LoadAsync();

        // Project-local pins survive too: the palette lists every registered tool.
        Assert.Equal(expected.PinnedToolIds, loaded.PinnedToolIds);
    }

    [Fact]
    public async Task EmptyPinnedToolIdsMeansManifestDefaults()
    {
        // An absent or empty PinnedToolIds list means "use the manifest pinOrder
        // defaults", so the shipped defaults can evolve without invalidating
        // saved profiles. It must round-trip as empty, never as a snapshot.
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-pins-default-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);

        await service.SaveAsync(new UserSettingsDto());
        var loaded = await service.LoadAsync();

        Assert.Empty(loaded.PinnedToolIds);
    }

    [Fact]
    public async Task CustomToolIdsAreIgnoredOnSaveAndLoad()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-custom-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            SchemaVersion = 1,
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy, "author.custom-tool" },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                ["author.custom-tool"] = new WindowGeometryDto(0, 0, 640, 480),
            },
            VisibilityById = new Dictionary<string, bool>
            {
                [BuiltInToolIds.Hierarchy] = true,
                ["author.custom-tool"] = true,
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.DoesNotContain("author.custom-tool", loaded.OpenBuiltInToolIds);
        Assert.Single(loaded.OpenBuiltInToolIds);
        Assert.Empty(loaded.WindowGeometryById);
        Assert.Single(loaded.VisibilityById);
        Assert.True(loaded.VisibilityById[BuiltInToolIds.Hierarchy]);
    }

    [Fact]
    public async Task DockStateByIdRoundTripsAsReservedDataWithoutBehavior()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-dock-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            SchemaVersion = 1,
            DockStateById = new Dictionary<string, string> { [BuiltInToolIds.Hierarchy] = "dock-bottom" },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.True(loaded.DockStateById.TryGetValue(BuiltInToolIds.Hierarchy, out var dockState));
        Assert.Equal("dock-bottom", dockState);
    }

    [Fact]
    public async Task CorruptSettingsProduceStructuredWarningAndReturnDefaults()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-corrupt-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsPath, "{ this is not valid json !!!");
        var service = new UserSettingsService(settingsPath);

        LogEntry? received = null;
        void Handler(LogEntry entry)
        {
            if (entry.Source == "UserSettings")
            {
                received = entry;
            }
        }

        Log.OnLogEntry += Handler;
        try
        {
            var loaded = await service.LoadAsync();
            Assert.Equal(3, loaded.SchemaVersion);
            Assert.Empty(loaded.RecentProjects);
        }
        finally
        {
            Log.OnLogEntry -= Handler;
        }

        var entry = Assert.IsType<LogEntry>(received);
        Assert.Equal("UserSettings", entry.Source);
        Assert.Equal("Settings", entry.Category);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.False(string.IsNullOrWhiteSpace(entry.Message));
    }

    [Fact]
    public async Task RecentProjectsAreCappedAtTwentyAndOrderedMostRecentFirst()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-recent-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);

        for (var index = 0; index < 25; index++)
        {
            var project = new RecentProjectDto(
                $"Project {index}",
                $"/tmp/t2d-recent-{index}",
                DateTimeOffset.Now.AddHours(-index),
                new List<string> { "Desktop" });
            await service.TouchRecentProjectAsync(project);
        }

        var loaded = await service.LoadAsync();

        Assert.Equal(20, loaded.RecentProjects.Count);
        Assert.Equal("/tmp/t2d-recent-0", loaded.RecentProjects[0].Path);
        Assert.Equal("/tmp/t2d-recent-19", loaded.RecentProjects[19].Path);
    }

    [Fact]
    public async Task RecentProjectsDeduplicateByPathIgnoringCase()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-dedupe-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var olderPath = Path.Combine(Path.GetTempPath(), "t2d-dedupe", "Project");
        var newerPath = Path.Combine(Path.GetTempPath(), "t2d-dedupe", "project");

        await service.TouchRecentProjectAsync(new RecentProjectDto(
            "Older",
            olderPath,
            DateTimeOffset.Now.AddMinutes(-1),
            new List<string> { "Desktop" }));
        await service.TouchRecentProjectAsync(new RecentProjectDto(
            "Newer",
            newerPath,
            DateTimeOffset.Now,
            new List<string> { "Desktop" }));

        var loaded = await service.LoadAsync();

        var project = Assert.Single(loaded.RecentProjects);
        Assert.Equal(newerPath, project.Path);
    }

    [Fact]
    public async Task V1SettingsWithoutLastUsedMapNormalizeToEmptyMap()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-v1-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsPath, """
            {
              "schemaVersion": 1,
              "openBuiltInToolIds": ["hierarchy"]
            }
            """);
        var service = new UserSettingsService(settingsPath);

        var settings = await service.LoadAsync();

        Assert.Empty(settings.LastUsedSceneByProject);
    }

    [Fact]
    public async Task NullLastUsedMapNormalizesToEmptyMap()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-null-map-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            SchemaVersion = 2,
            LastUsedSceneByProject = null!,
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Empty(loaded.LastUsedSceneByProject);
    }

    [Fact]
    public async Task LastUsedSceneRoundTripsWithCaseInsensitiveProjectRoot()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-last-scene-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);

        await service.SetLastUsedSceneAsync(@"C:\Projects\Demo", "Content/Assets/Scenes/Level2.scene");

        var scenePath = await service.GetLastUsedSceneAsync(@"c:\projects\DEMO");
        var settings = await service.LoadAsync();
        Assert.Equal("Content/Assets/Scenes/Level2.scene", scenePath);
        Assert.Single(settings.LastUsedSceneByProject);
    }

    [Fact]
    public async Task UserSettingsNormalizeDropsInvalidEntityIcons()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-icons-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            SchemaVersion = 2,
            EntityIconsByScene = new Dictionary<string, Dictionary<string, EntityIconAssignmentDto>>
            {
                [@"Content\Assets\Scenes\Main.scene"] = new()
                {
                    ["bad"] = new EntityIconAssignmentDto("bogus", "red", "../evil.png"),
                    ["good"] = new EntityIconAssignmentDto("CIRCLE", "#24E6FF", "hero.png"),
                },
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        var byScene = Assert.Single(loaded.EntityIconsByScene);
        Assert.Equal("Content/Assets/Scenes/Main.scene", byScene.Key);
        var icon = Assert.Single(byScene.Value);
        Assert.Equal("good", icon.Key);
        Assert.Equal("circle", icon.Value.Shape);
        Assert.Equal("#24e6ff", icon.Value.Color);
        Assert.Equal("hero.png", icon.Value.ImageRelativePath);
    }

    [Fact]
    public async Task UserSettingsNormalizeKeepsCanonicalHierarchyOrder()
    {
        const string firstId = "11111111-1111-4111-8111-111111111111";
        const string secondId = "22222222-2222-4222-8222-222222222222";
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-order-{Guid.NewGuid():N}.json");
        var service = new UserSettingsService(settingsPath);
        var settings = new UserSettingsDto
        {
            SchemaVersion = 2,
            HierarchyOrderByScene = new Dictionary<string, List<string>>
            {
                [@"\Content\Scenes\Main.scene"] = new()
                {
                    firstId.ToUpperInvariant(),
                    firstId.ToUpperInvariant(),
                    string.Empty,
                    secondId,
                },
            },
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        var byScene = Assert.Single(loaded.HierarchyOrderByScene);
        Assert.Equal("Content/Scenes/Main.scene", byScene.Key);
        Assert.Equal(new[] { firstId, secondId }, byScene.Value);
    }

    [Fact]
    public async Task OldSettingsWithoutEntityIconsNormalizeToEmptyMap()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-settings-icons-v1-{Guid.NewGuid():N}.json");
        File.WriteAllText(settingsPath, """
            {
              "schemaVersion": 1,
              "openBuiltInToolIds": ["hierarchy"]
            }
            """);
        var service = new UserSettingsService(settingsPath);

        var settings = await service.LoadAsync();

        Assert.Empty(settings.EntityIconsByScene);
    }
}
