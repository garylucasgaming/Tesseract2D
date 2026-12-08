using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Settings;

/// <summary>
/// Registers the file-backed user theme CSS and theme preset commands. These
/// commands own their own storage (a <c>user-theme.css</c> file plus an enable
/// sidecar and a preset folder, all next to or derived from the settings
/// location) and never read or write the settings JSON: <c>UserSettingsDto</c>
/// is untouched, so older settings files stay valid. <c>theme.usercss.set</c>
/// and <c>theme.usercss.clear</c> emit <c>SettingsChanged</c> with a
/// <c>userCss</c>/<c>userCssEnabled</c> payload so the React shell and tool
/// windows re-apply the injected style element.
/// </summary>
public static class ThemeCssCommands
{
    private const string SettingsChanged = EditorEventTypes.SettingsChanged;

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Production wiring: paths derive from the settings location and app base directory.</summary>
    public static void Register(CommandCatalog catalog, UserSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(settings);

        var appDataDirectory = Path.GetDirectoryName(settings.SettingsPath) ?? AppContext.BaseDirectory;
        var css = new UserThemeCssService(settings.SettingsPath);
        var presets = new ThemePresetService(
            Path.Combine(AppContext.BaseDirectory, "Tools", "builtins", "preferences", "presets"),
            Path.Combine(appDataDirectory, "presets"));
        var generatedCssPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "generated", "theme.css");
        Register(catalog, css, presets, generatedCssPath);
    }

    /// <summary>Test seam: explicit services and generated css path.</summary>
    public static void Register(
        CommandCatalog catalog,
        UserThemeCssService userCss,
        ThemePresetService presets,
        string generatedCssPath)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(userCss);
        ArgumentNullException.ThrowIfNull(presets);

        catalog.Register(
            CreateMetadata(
                "theme.usercss.get",
                "Get User Theme Css",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "settings:read"),
            (_, _) => Run(async () =>
            {
                var css = await userCss.LoadCssAsync().ConfigureAwait(false);
                var enabled = await userCss.LoadEnabledAsync().ConfigureAwait(false);
                return Serialize(new { userCss = css, userCssEnabled = enabled });
            }));

        catalog.Register(
            CreateMetadata(
                "theme.usercss.set",
                "Set User Theme Css",
                new[] { "css" },
                new[] { SettingsChanged },
                "settings:manage"),
            (input, _) => Run(async () =>
            {
                if (!input.TryGetProperty("css", out var cssElement) ||
                    cssElement.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException("User css text is required.", nameof(input));
                }

                bool enabled;
                if (input.TryGetProperty("enabled", out var enabledElement))
                {
                    if (enabledElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        throw new ArgumentException(
                            "Enabled must be a boolean when provided.",
                            nameof(input));
                    }

                    enabled = enabledElement.GetBoolean();
                }
                else
                {
                    enabled = await userCss.LoadEnabledAsync().ConfigureAwait(false);
                }

                await userCss.SaveCssAsync(cssElement.GetString()).ConfigureAwait(false);
                await userCss.SaveEnabledAsync(enabled).ConfigureAwait(false);
                var css = await userCss.LoadCssAsync().ConfigureAwait(false);
                return Serialize(new { userCss = css, userCssEnabled = enabled });
            }));

        catalog.Register(
            CreateMetadata(
                "theme.usercss.clear",
                "Clear User Theme Css",
                Array.Empty<string>(),
                new[] { SettingsChanged },
                "settings:manage"),
            (_, _) => Run(async () =>
            {
                await userCss.ClearCssAsync().ConfigureAwait(false);
                return Serialize(new { userCss = string.Empty, userCssEnabled = false });
            }));

        catalog.Register(
            CreateMetadata(
                "theme.cssinfo.get",
                "Get Generated Theme Css",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "settings:read"),
            (_, _) => Run(() =>
            {
                // The generated css ships next to the shell html; a missing file
                // is not an error, it is just an empty inspector.
                var css = File.Exists(generatedCssPath)
                    ? File.ReadAllText(generatedCssPath)
                    : string.Empty;
                return Task.FromResult(Serialize(new { css }));
            }));

        catalog.Register(
            CreateMetadata(
                "theme.preset.list",
                "List Theme Presets",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "settings:read"),
            (_, _) => Run(async () => Serialize(new { presets = await presets.ListAsync().ConfigureAwait(false) })));

        catalog.Register(
            CreateMetadata(
                "theme.preset.apply",
                "Apply Theme Preset",
                new[] { "id" },
                Array.Empty<string>(),
                "settings:read"),
            (input, _) => Run(async () =>
            {
                if (!input.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(idElement.GetString()))
                {
                    throw new ArgumentException("A preset id is required.", nameof(input));
                }

                var source = input.TryGetProperty("source", out var sourceElement) &&
                    sourceElement.ValueKind == JsonValueKind.String
                    ? sourceElement.GetString()
                    : null;
                var preset = await presets.ApplyAsync(idElement.GetString()!, source).ConfigureAwait(false);
                return Serialize(new
                {
                    preset.Id,
                    preset.Name,
                    preset.Source,
                    preset.ThemeColors,
                });
            }));

        catalog.Register(
            CreateMetadata(
                "theme.preset.import",
                "Import Theme Preset",
                new[] { "json" },
                Array.Empty<string>(),
                "settings:manage"),
            (input, _) => Run(async () =>
            {
                if (!input.TryGetProperty("json", out var jsonElement) ||
                    jsonElement.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException("Preset JSON content is required.", nameof(input));
                }

                var name = input.TryGetProperty("name", out var nameElement) &&
                    nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : null;
                var preset = await presets.ImportAsync(jsonElement.GetString()!, name).ConfigureAwait(false);
                return Serialize(new
                {
                    preset.Id,
                    preset.Name,
                    preset.Source,
                    preset.ThemeColors,
                });
            }));
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false);

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private static T Run<T>(Func<Task<T>> action)
        => action().GetAwaiter().GetResult();
}
