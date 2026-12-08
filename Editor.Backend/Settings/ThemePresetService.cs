using System.Text.Json;
using Engine.Core.Utilities;

namespace Editor.Backend.Settings;

/// <summary>
/// One discoverable theme preset: a named token set with the same shape as the
/// settings <c>themeColors</c> map. <c>Source</c> is <c>builtin</c> for presets
/// shipped in the repo and <c>user</c> for files the user imported into their
/// app-data preset folder.
/// </summary>
public sealed record ThemePresetDto(
    string Id,
    string Name,
    string Source,
    IReadOnlyDictionary<string, string> ThemeColors);

/// <summary>
/// Loads theme presets from a built-in folder (shipped with the tool manifest)
/// and a user folder under app-data where imports are copied. Presets are plain
/// JSON token files (<c>{"name": "...", "themeColors": {"token": "#rrggbb"}}</c>);
/// a bare top-level token map is also accepted. Invalid files are skipped, never
/// thrown to the caller.
/// </summary>
public sealed class ThemePresetService
{
    private const string BuiltInSource = "builtin";
    private const string UserSource = "user";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _builtInDirectory;
    private readonly string _userDirectory;

    public ThemePresetService(string builtInDirectory, string userDirectory)
    {
        if (string.IsNullOrWhiteSpace(builtInDirectory))
        {
            throw new ArgumentException("A built-in preset directory is required.", nameof(builtInDirectory));
        }

        if (string.IsNullOrWhiteSpace(userDirectory))
        {
            throw new ArgumentException("A user preset directory is required.", nameof(userDirectory));
        }

        _builtInDirectory = builtInDirectory;
        _userDirectory = userDirectory;
    }

    public string BuiltInDirectory => _builtInDirectory;

    public string UserDirectory => _userDirectory;

    /// <summary>User presets first so an import with the same id wins lookups.</summary>
    public async Task<IReadOnlyList<ThemePresetDto>> ListAsync()
    {
        var builtIn = await LoadDirectoryAsync(_builtInDirectory, BuiltInSource).ConfigureAwait(false);
        var user = await LoadDirectoryAsync(_userDirectory, UserSource).ConfigureAwait(false);
        var result = new List<ThemePresetDto>(user);
        result.AddRange(builtIn);
        return result;
    }

    public async Task<ThemePresetDto> ApplyAsync(string id, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A preset id is required.", nameof(id));
        }

        var presets = await ListAsync().ConfigureAwait(false);
        var match = presets.FirstOrDefault(preset =>
            string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(source) || string.Equals(preset.Source, source, StringComparison.OrdinalIgnoreCase)));

        return match
            ?? throw new ArgumentException($"No theme preset with id '{id}' was found.", nameof(id));
    }

    /// <summary>
    /// Validates the given preset JSON, then copies it into the user preset
    /// folder as <c>&lt;slug&gt;.json</c>. When a file with that name exists a
    /// numeric suffix is appended instead of overwriting the user's file.
    /// </summary>
    public async Task<ThemePresetDto> ImportAsync(string json, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Preset JSON content is required.", nameof(json));
        }

        var (presetName, tokens) = ParsePreset(json);
        if (tokens.Count == 0)
        {
            throw new ArgumentException(
                "The preset must contain at least one valid theme color token.",
                nameof(json));
        }

        var resolvedName = string.IsNullOrWhiteSpace(name) ? presetName : name.Trim();
        if (string.IsNullOrWhiteSpace(resolvedName))
        {
            throw new ArgumentException("The preset must have a name (from the file or the request).", nameof(json));
        }

        var fileName = BuildFileName(resolvedName);
        var target = Path.Combine(_userDirectory, fileName);
        var unique = 0;
        while (File.Exists(target))
        {
            unique += 1;
            target = Path.Combine(_userDirectory, $"{Path.GetFileNameWithoutExtension(fileName)}-{unique}.json");
        }

        Directory.CreateDirectory(_userDirectory);
        await File.WriteAllTextAsync(
            target,
            JsonSerializer.Serialize(new PresetFile(resolvedName, tokens), JsonOptions)).ConfigureAwait(false);

        return new ThemePresetDto(
            Path.GetFileNameWithoutExtension(target),
            resolvedName,
            UserSource,
            tokens);
    }

    private async Task<List<ThemePresetDto>> LoadDirectoryAsync(string directory, string source)
    {
        var result = new List<ThemePresetDto>();
        if (!Directory.Exists(directory))
        {
            return result;
        }

        foreach (var path in Directory.EnumerateFiles(directory, "*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                var (name, tokens) = ParsePreset(json);
                if (tokens.Count == 0 && source == UserSource)
                {
                    // A bare imported map with no valid tokens is junk; built-in
                    // "default" presets legitimately carry an empty token set
                    // (a reset back to the generated theme).
                    continue;
                }

                result.Add(new ThemePresetDto(
                    Path.GetFileNameWithoutExtension(path),
                    string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name,
                    source,
                    tokens));
            }
            catch (Exception ex)
            {
                Log.Warning(
                    $"Skipping unreadable theme preset '{path}'. {ex.Message}",
                    source: "ThemePresets",
                    category: "Settings",
                    data: new Dictionary<string, object?>
                    {
                        ["path"] = path,
                        ["error"] = ex.Message,
                    });
            }
        }

        return result;
    }

    /// <summary>
    /// Accepts <c>{"name": "...", "themeColors": {...}}</c> (the shipped shape,
    /// where an explicitly present empty map means "reset to defaults") or a
    /// bare top-level token map. Unknown tokens and bad hex values are dropped
    /// with the same normalization the settings theme block uses.
    /// </summary>
    private static (string? Name, Dictionary<string, string> Tokens) ParsePreset(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("A theme preset must be a JSON object.");
        }

        string? name = null;
        JsonElement tokenElement;
        if (root.TryGetProperty("themeColors", out var themeColors) && themeColors.ValueKind == JsonValueKind.Object)
        {
            tokenElement = themeColors;
            if (root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
            {
                name = nameElement.GetString();
            }
        }
        else
        {
            tokenElement = root.Clone();
        }

        var tokens = NormalizeTokens(tokenElement);
        return (name, tokens);
    }

    private static Dictionary<string, string> NormalizeTokens(JsonElement element)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == "name" || property.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (!ThemeTokenCatalog.KnownColors.Contains(property.Name))
            {
                continue;
            }

            var color = ThemeTokenCatalog.NormalizeHex(property.Value.GetString());
            if (color is not null)
            {
                result[property.Name] = color;
            }
        }

        return result;
    }

    private static string BuildFileName(string name)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var character in name)
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_' or ' ')
            {
                builder.Append(character);
            }
            else
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim();
        return string.IsNullOrEmpty(slug) ? "imported-preset.json" : $"{slug}.json";
    }

    private sealed record PresetFile(string? Name, Dictionary<string, string> ThemeColors);
}
