using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Settings;

/// <summary>
/// Registers settings load/save commands. Settings changes are not scene mutations,
/// so they never mark the editor dirty or create undo entries.
/// </summary>
public static class SettingsCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, UserSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(settings);

        catalog.Register(
            CreateMetadata(
                "settings.load",
                "Load Settings",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "settings:read"),
            (_, _) => Serialize(Run(() => settings.LoadAsync())));

        catalog.Register(
            CreateMetadata(
                "settings.save",
                "Save Settings",
                new[] { "settings" },
                new[] { EditorEventTypes.SettingsChanged },
                "settings:manage"),
            (input, _) =>
            {
                if (!input.TryGetProperty("settings", out var settingsElement))
                {
                    throw new ArgumentException("Settings are required.", nameof(input));
                }

                var incoming = settingsElement.Deserialize<UserSettingsDto>(InputOptions)
                    ?? throw new ArgumentException("Settings are required.", nameof(input));

                Run(() => settings.SaveAsync(incoming));
                return Serialize(Run(() => settings.LoadAsync()));
            });

        catalog.Register(
            CreateMetadata(
                "theme.preview.set",
                "Set Theme Preview",
                new[] { "themeColors" },
                new[] { EditorEventTypes.ThemePreviewChanged },
                "settings:read"),
            (input, _) =>
            {
                if (!input.TryGetProperty("themeColors", out var colorsElement) ||
                    colorsElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ArgumentException("Theme colors are required.", nameof(input));
                }

                var draft = colorsElement.Deserialize<Dictionary<string, string>>(InputOptions)
                    ?? throw new ArgumentException("Theme colors are required.", nameof(input));
                var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in draft)
                {
                    if (!ThemeTokenCatalog.KnownColors.Contains(pair.Key))
                        continue;

                    var color = ThemeTokenCatalog.NormalizeHex(pair.Value);
                    if (color is not null)
                        normalized[pair.Key] = color;
                }

                var current = Run(() => settings.LoadAsync());
                current.ThemeColors = normalized;

                // themeFx is optional so older tool builds keep previewing colors.
                // When present it is a full replacement draft, like themeColors:
                // unknown keys are dropped and missing keys normalize back to
                // enabled when consumers load the payload.
                if (input.TryGetProperty("themeFx", out var fxElement))
                {
                    if (fxElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new ArgumentException(
                            "Theme fx must be an object when provided.",
                            nameof(input));
                    }

                    // The preview payload always carries the full toggle set so
                    // consumers never see a partial fx map: missing keys in the
                    // draft normalize back to enabled, unknown keys are dropped.
                    var normalizedFx = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["glow"] = true,
                        ["bloom"] = true,
                        ["viewportAmbientGlow"] = true,
                    };
                    foreach (var property in fxElement.EnumerateObject())
                    {
                        if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        {
                            throw new ArgumentException(
                                "Theme fx values must be booleans.",
                                nameof(input));
                        }

                        if (ThemeTokenCatalog.KnownFx.Contains(property.Name))
                        {
                            normalizedFx[property.Name] = property.Value.GetBoolean();
                        }
                    }

                    current.ThemeFx = normalizedFx;
                }

                return Serialize(current);
            });

        catalog.Register(
            CreateMetadata(
                "theme.preview.clear",
                "Clear Theme Preview",
                Array.Empty<string>(),
                new[] { EditorEventTypes.ThemePreviewChanged },
                "settings:read"),
            (_, _) => Serialize(Run(() => settings.LoadAsync())));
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

    private static void Run(Func<Task> action)
        => action().GetAwaiter().GetResult();
}
