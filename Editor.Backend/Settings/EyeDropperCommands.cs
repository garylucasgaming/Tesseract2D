using System.Text.Json;
using Editor.Backend.Commands;

namespace Editor.Backend.Settings;

/// <summary>
/// Registers the theme ColorPicker's EyeDropper fallback commands. The WebView's
/// native <c>window.EyeDropper</c> stays preferred when present; these commands
/// back the screenshot-modal fallback where it is missing: one
/// <c>eyedropper.capture</c> snapshot, then normalized preview clicks answered
/// by <c>eyedropper.sampleAt</c>. No scene mutation, no undo, no global input
/// hooks, and both fail structured (e.g. non-Windows) through the dispatcher.
/// </summary>
public static class EyeDropperCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EyeDropperCaptureService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "eyedropper.capture",
                "Capture Screen for EyeDropper",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "settings:read"),
            (_, _) => Serialize(service.Capture()));

        catalog.Register(
            CreateMetadata(
                "eyedropper.sampleAt",
                "Sample EyeDropper Capture",
                new[] { "captureId", "nx", "ny" },
                Array.Empty<string>(),
                "settings:read"),
            (input, _) =>
            {
                if (!input.TryGetProperty("captureId", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException("Capture id is required.", nameof(input));
                }

                return Serialize(new EyeDropperColor(
                    service.SampleAt(idElement.GetString()!, RequiredNumber(input, "nx"), RequiredNumber(input, "ny"))));
            });
    }

    private static double RequiredNumber(JsonElement input, string field)
    {
        if (!input.TryGetProperty(field, out var element) ||
            element.ValueKind != JsonValueKind.Number ||
            !element.TryGetDouble(out var value))
        {
            throw new ArgumentException($"'{field}' must be a number.", nameof(input));
        }

        return value;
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
}
