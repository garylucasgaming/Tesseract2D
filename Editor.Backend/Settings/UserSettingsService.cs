using System.Text.Json;
using Editor.Backend.Tools;
using Engine.Core.Utilities;

namespace Editor.Backend.Settings;

/// <summary>
/// Loads and atomically saves the user's editor settings. The settings file path is
/// injectable for tests; production callers use the parameterless constructor.
/// </summary>
public sealed class UserSettingsService
{
    private const int CurrentSchemaVersion = 3;
    private const int MaxRecentProjects = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _settingsPath;
    /// <summary>
    /// Canonical persisted-tool-id gate (canonical casing → id). Always seeded with
    /// the workspace built-ins; the host extends it with every loaded built-in
    /// manifest so their window geometry also survives restarts. Standalone
    /// instances (most tests, other writers) keep the workspace-only default.
    /// </summary>
    private readonly Dictionary<string, string> _persistedToolIds;

    public UserSettingsService()
        : this(GetDefaultSettingsPath(), null)
    {
    }

    public UserSettingsService(string settingsPath)
        : this(settingsPath, null)
    {
    }

    public UserSettingsService(IReadOnlyCollection<string>? persistedBuiltInToolIds)
        : this(GetDefaultSettingsPath(), persistedBuiltInToolIds)
    {
    }

    public UserSettingsService(string settingsPath, IReadOnlyCollection<string>? persistedBuiltInToolIds)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            throw new ArgumentException("A settings path is required.", nameof(settingsPath));
        }

        _settingsPath = Path.GetFullPath(settingsPath);
        _persistedToolIds = BuildPersistedToolIds(persistedBuiltInToolIds);
    }

    private static Dictionary<string, string> BuildPersistedToolIds(
        IReadOnlyCollection<string>? persistedBuiltInToolIds)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in BuiltInToolIds.All)
        {
            result[id] = id;
        }

        if (persistedBuiltInToolIds is null)
        {
            return result;
        }

        foreach (var id in persistedBuiltInToolIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                result[id] = id;
            }
        }

        return result;
    }

    public string SettingsPath => _settingsPath;

    public async Task<UserSettingsDto> LoadAsync()
    {
        if (!File.Exists(_settingsPath))
        {
            return CreateDefaults();
        }

        try
        {
            var json = await File.ReadAllTextAsync(_settingsPath).ConfigureAwait(false);
            var settings = JsonSerializer.Deserialize<UserSettingsDto>(json, JsonOptions);
            if (settings is null)
            {
                throw new JsonException("Settings file did not contain a settings object.");
            }

            return Normalize(settings);
        }
        catch (Exception ex)
        {
            Log.Warning(
                $"Failed to load user settings from '{_settingsPath}'. Defaults will be used. {ex.Message}",
                source: "UserSettings",
                category: "Settings",
                data: new Dictionary<string, object?>
                {
                    ["path"] = _settingsPath,
                    ["error"] = ex.Message,
                });

            return CreateDefaults();
        }
    }

    public async Task SaveAsync(UserSettingsDto settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = Normalize(settings);
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            await File.WriteAllTextAsync(tempPath, json).ConfigureAwait(false);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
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

    public async Task TouchRecentProjectAsync(RecentProjectDto project)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (string.IsNullOrWhiteSpace(project.Path))
        {
            throw new ArgumentException("A project path is required.", nameof(project));
        }

        var settings = await LoadAsync().ConfigureAwait(false);
        settings.RecentProjects = settings.RecentProjects
            .Where(existing => !string.Equals(existing.Path, project.Path, StringComparison.OrdinalIgnoreCase))
            .Append(project)
            .ToList();

        await SaveAsync(settings).ConfigureAwait(false);
    }

    public async Task<string?> GetLastUsedSceneAsync(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            throw new ArgumentException("A project root is required.", nameof(projectRoot));
        }

        var settings = await LoadAsync().ConfigureAwait(false);
        return settings.LastUsedSceneByProject.TryGetValue(projectRoot, out var scenePath)
            ? scenePath
            : null;
    }

    public async Task SetLastUsedSceneAsync(string projectRoot, string scenePath)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            throw new ArgumentException("A project root is required.", nameof(projectRoot));
        }

        if (string.IsNullOrWhiteSpace(scenePath))
        {
            throw new ArgumentException("A scene path is required.", nameof(scenePath));
        }

        var settings = await LoadAsync().ConfigureAwait(false);
        settings.LastUsedSceneByProject[projectRoot] = scenePath;
        await SaveAsync(settings).ConfigureAwait(false);
    }

    private static UserSettingsDto CreateDefaults()
        => new() { SchemaVersion = CurrentSchemaVersion };

    private UserSettingsDto Normalize(UserSettingsDto settings)
    {
        settings.SchemaVersion = settings.SchemaVersion <= 0
            ? CurrentSchemaVersion
            : settings.SchemaVersion;
        settings.OpenBuiltInToolIds = NormalizeBuiltInIds(settings.OpenBuiltInToolIds);
        settings.PinnedToolIds ??= new List<string>();
        settings.WindowGeometryById = NormalizeBuiltInMap(settings.WindowGeometryById);
        settings.VisibilityById = NormalizeBuiltInMap(settings.VisibilityById);
        settings.DockStateById ??= new Dictionary<string, string>();
        settings.DockLayoutJson ??= string.Empty;
        settings.ThemeColors = NormalizeThemeColors(settings.ThemeColors);
        settings.ThemeFx = NormalizeThemeFx(settings.ThemeFx);
        settings.RecentProjects = NormalizeRecent(settings.RecentProjects);
        settings.LastUsedSceneByProject = NormalizeLastUsedMap(settings.LastUsedSceneByProject);
        settings.EntityIconsByScene = NormalizeEntityIcons(settings.EntityIconsByScene);
        settings.HierarchyOrderByScene = NormalizeHierarchyOrder(settings.HierarchyOrderByScene);
        return settings;
    }

    private List<string> NormalizeBuiltInIds(IEnumerable<string>? source)
    {
        var result = new List<string>();
        if (source is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in source)
        {
            var canonical = CanonicalBuiltInId(id);
            if (canonical is not null && seen.Add(canonical))
            {
                result.Add(canonical);
            }
        }

        return result;
    }

    private Dictionary<string, T> NormalizeBuiltInMap<T>(Dictionary<string, T>? source)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        if (source is null)
        {
            return result;
        }

        foreach (var pair in source)
        {
            var canonical = CanonicalBuiltInId(pair.Key);
            if (canonical is not null && pair.Value is not null)
            {
                result[canonical] = pair.Value;
            }
        }

        return result;
    }

    private static Dictionary<string, string> NormalizeThemeColors(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is null)
        {
            return result;
        }

        foreach (var pair in source)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || !ThemeTokenCatalog.KnownColors.Contains(pair.Key))
            {
                continue;
            }

            var normalized = ThemeTokenCatalog.NormalizeHex(pair.Value);
            if (normalized is not null)
            {
                result[pair.Key] = normalized;
            }
        }

        return result;
    }

    /// <summary>
    /// Normalizes the global effect toggles. Missing keys become <c>true</c> so
    /// settings files written before the toggles existed stay valid, unknown keys
    /// are dropped, and known keys keep their parsed boolean values.
    /// </summary>
    private static Dictionary<string, bool> NormalizeThemeFx(Dictionary<string, bool>? source)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["glow"] = true,
            ["bloom"] = true,
            ["viewportAmbientGlow"] = true,
        };
        if (source is null)
        {
            return result;
        }

        foreach (var pair in source)
        {
            if (ThemeTokenCatalog.KnownFx.Contains(pair.Key))
            {
                result[pair.Key] = pair.Value;
            }
        }

        return result;
    }

    private static List<RecentProjectDto> NormalizeRecent(IEnumerable<RecentProjectDto>? source)
    {
        var result = new List<RecentProjectDto>();
        if (source is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in source
                     .Where(project => project is not null && !string.IsNullOrWhiteSpace(project.Path))
                     .OrderByDescending(project => project.LastOpened))
        {
            if (!seen.Add(project.Path))
            {
                continue;
            }

            result.Add(project with
            {
                Name = project.Name ?? string.Empty,
                TargetPlatforms = SanitizePlatforms(project.TargetPlatforms),
            });

            if (result.Count == MaxRecentProjects)
            {
                break;
            }
        }

        return result;
    }

    private static Dictionary<string, string> NormalizeLastUsedMap(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is null)
        {
            return result;
        }

        foreach (var pair in source)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            {
                result[pair.Key] = pair.Value;
            }
        }

        return result;
    }

    private static Dictionary<string, Dictionary<string, EntityIconAssignmentDto>> NormalizeEntityIcons(
        Dictionary<string, Dictionary<string, EntityIconAssignmentDto>>? source)
    {
        var result = new Dictionary<string, Dictionary<string, EntityIconAssignmentDto>>(
            StringComparer.OrdinalIgnoreCase);
        if (source is null)
        {
            return result;
        }

        foreach (var scene in source)
        {
            var sceneKey = EntityIconSyntax.NormalizeSceneKey(scene.Key);
            if (sceneKey is null)
            {
                continue;
            }

            var icons = new Dictionary<string, EntityIconAssignmentDto>(StringComparer.Ordinal);
            foreach (var entry in scene.Value ?? new Dictionary<string, EntityIconAssignmentDto>())
            {
                var entityId = EntityIconSyntax.NormalizeEntityId(entry.Key);
                var assignment = EntityIconSyntax.NormalizeStoredAssignment(entry.Value);
                if (entityId is not null && assignment is not null)
                {
                    icons[entityId] = assignment;
                }
            }

            if (icons.Count > 0)
            {
                result[sceneKey] = icons;
            }
        }

        return result;
    }

    private static Dictionary<string, List<string>> NormalizeHierarchyOrder(
        Dictionary<string, List<string>>? source)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (source is null)
        {
            return result;
        }

        foreach (var scene in source)
        {
            var sceneKey = EntityIconSyntax.NormalizeSceneKey(scene.Key);
            if (sceneKey is null)
            {
                continue;
            }

            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in scene.Value ?? new List<string>())
            {
                var canonical = EntityIconSyntax.NormalizeEntityKey(id);
                if (canonical is not null && seen.Add(canonical))
                {
                    ids.Add(canonical);
                }
            }

            if (ids.Count > 0)
            {
                result[sceneKey] = ids;
            }
        }

        return result;
    }

    private static IReadOnlyList<string> SanitizePlatforms(IReadOnlyList<string>? platforms)
        => platforms?.Where(platform => !string.IsNullOrWhiteSpace(platform)).ToList()
           ?? new List<string>();

    private string? CanonicalBuiltInId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _persistedToolIds.TryGetValue(id, out var canonical) ? canonical : null;
    }

    private static string GetDefaultSettingsPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Tesseract2D", "settings.json");
    }
}
