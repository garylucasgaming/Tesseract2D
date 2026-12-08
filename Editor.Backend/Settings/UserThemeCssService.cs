using System.Text.Json;
using Engine.Core.Utilities;

namespace Editor.Backend.Settings;

/// <summary>
/// File-backed storage for the user's custom editor CSS. The CSS lives in a
/// <c>user-theme.css</c> file NEXT TO the settings file (app-data) and never
/// inside the settings JSON; the enable flag lives in a small sidecar state
/// file (<c>user-theme.state.json</c>) so it survives reloads without touching
/// the <see cref="UserSettingsDto"/> schema. Both paths are injectable for tests.
/// </summary>
public sealed class UserThemeCssService
{
    private const int MaxCssLength = 1_048_576;

    private static readonly JsonSerializerOptions StateOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _cssPath;
    private readonly string _statePath;

    /// <summary>
    /// Derives both files from the settings file location, mirroring the
    /// app-data resolution used by <see cref="UserSettingsService"/>.
    /// </summary>
    public UserThemeCssService(string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            throw new ArgumentException("A settings path is required.", nameof(settingsPath));
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(settingsPath));
        if (string.IsNullOrEmpty(directory))
        {
            throw new ArgumentException("The settings path must include a directory.", nameof(settingsPath));
        }

        _cssPath = Path.Combine(directory, "user-theme.css");
        _statePath = Path.Combine(directory, "user-theme.state.json");
    }

    /// <summary>Test seam: explicit css and sidecar state file paths.</summary>
    public UserThemeCssService(string cssPath, string statePath)
    {
        if (string.IsNullOrWhiteSpace(cssPath))
        {
            throw new ArgumentException("A css path is required.", nameof(cssPath));
        }

        if (string.IsNullOrWhiteSpace(statePath))
        {
            throw new ArgumentException("A state path is required.", nameof(statePath));
        }

        _cssPath = Path.GetFullPath(cssPath);
        _statePath = Path.GetFullPath(statePath);
    }

    public string CssPath => _cssPath;

    public string StatePath => _statePath;

    /// <summary>Missing file means "no custom CSS" and returns the empty string.</summary>
    public async Task<string> LoadCssAsync()
    {
        if (!File.Exists(_cssPath))
        {
            return string.Empty;
        }

        try
        {
            return await File.ReadAllTextAsync(_cssPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(
                $"Failed to read user theme css from '{_cssPath}'. Treating it as empty. {ex.Message}",
                source: "UserThemeCss",
                category: "Settings",
                data: new Dictionary<string, object?>
                {
                    ["path"] = _cssPath,
                    ["error"] = ex.Message,
                });
            return string.Empty;
        }
    }

    /// <summary>
    /// Stores the raw css text. Syntax is never validated here: broken CSS is
    /// dropped rule-by-rule by the browser when it is injected.
    /// </summary>
    public async Task SaveCssAsync(string css)
    {
        var text = css ?? string.Empty;
        if (text.Length > MaxCssLength)
        {
            throw new ArgumentException(
                $"User theme css is limited to {MaxCssLength} characters.",
                nameof(css));
        }

        await WriteTextAsync(_cssPath, text).ConfigureAwait(false);
    }

    public async Task ClearCssAsync()
    {
        if (File.Exists(_cssPath))
        {
            File.Delete(_cssPath);
        }

        await SaveEnabledAsync(false).ConfigureAwait(false);
    }

    /// <summary>
    /// The enable flag defaults to <c>false</c> so custom CSS only goes live
    /// after the user turns it on in the preferences tool.
    /// </summary>
    public async Task<bool> LoadEnabledAsync()
    {
        if (!File.Exists(_statePath))
        {
            return false;
        }

        try
        {
            var json = await File.ReadAllTextAsync(_statePath).ConfigureAwait(false);
            var state = JsonSerializer.Deserialize<UserThemeState>(json, StateOptions);
            return state?.Enabled ?? false;
        }
        catch (Exception ex)
        {
            Log.Warning(
                $"Failed to read user theme css state from '{_statePath}'. Defaulting to disabled. {ex.Message}",
                source: "UserThemeCss",
                category: "Settings",
                data: new Dictionary<string, object?>
                {
                    ["path"] = _statePath,
                    ["error"] = ex.Message,
                });
            return false;
        }
    }

    public async Task SaveEnabledAsync(bool enabled)
        => await WriteTextAsync(
            _statePath,
            JsonSerializer.Serialize(new UserThemeState(enabled), StateOptions)).ConfigureAwait(false);

    private static async Task WriteTextAsync(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(path, content).ConfigureAwait(false);
    }

    private sealed record UserThemeState(bool Enabled);
}
