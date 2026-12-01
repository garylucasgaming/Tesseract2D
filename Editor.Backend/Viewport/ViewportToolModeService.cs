using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Viewport;

/// <summary>
/// Owns the single authoritative viewport tool mode. No engine object crosses this
/// boundary; callers read <see cref="Mode"/> and observe ViewportModeChanged.
/// </summary>
public sealed class ViewportToolModeService
{
    public string Mode { get; private set; } = ViewportToolModes.Translate;

    public ViewportModeDto Set(string mode)
    {
        if (!ViewportToolModes.ValidModes.Contains(mode, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"Unknown viewport tool mode '{mode}'.");
        }

        Mode = mode;
        return new ViewportModeDto(mode);
    }
}

/// <summary>
/// Registers the viewport mode command against a shared mode service instance.
/// </summary>
public static class ViewportCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, ViewportToolModeService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            new CommandMetadata(
                Id: "viewport.mode.set",
                Title: "Set Viewport Mode",
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    required = new[] { "mode" },
                    properties = new { mode = new { type = "string", @enum = ViewportToolModes.ValidModes } },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: new[] { EditorEventTypes.ViewportModeChanged },
                Permissions: new[] { "viewport:write" },
                Undoable: false,
                MutatesScene: false,
                RequiresEditorMode: true),
            (input, _) => JsonSerializer.SerializeToElement(service.Set(RequireMode(input)), OutputOptions));
    }

    private static string RequireMode(JsonElement input)
    {
        if (!input.TryGetProperty("mode", out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("'mode' must be a string.", "mode");
        }

        return value.GetString()!;
    }
}
