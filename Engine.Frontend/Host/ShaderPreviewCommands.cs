using System.Text.Json;
using Editor.Backend.Commands;

namespace Engine.Frontend.Host;

/// <summary>
/// Registers the shader-preview tool's render command. The service lives in
/// this host (Engine.Frontend) because it needs the MonoGame device surface;
/// the registration uses the same CommandCatalog/CommandMetadata shape the
/// Editor.Backend tool commands use, so the tool bundle is indistinguishable
/// from a pure-Editor.Backend one in <c>tools.list</c>/<c>command.describe</c>.
/// </summary>
public static class ShaderPreviewCommands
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

    public static void Register(CommandCatalog catalog, ShaderPreviewService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            new CommandMetadata(
                Id: "shader.preview.render",
                Title: "Render Shader Preview",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "effectKey" } }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = input.Deserialize<RenderInput>(InputOptions)
                    ?? throw new InvalidOperationException("Command input was empty.");
                if (string.IsNullOrWhiteSpace(request.EffectKey))
                {
                    throw new InvalidOperationException("An effect asset key is required.");
                }

                var renderRequest = new ShaderPreviewRenderRequest(
                    request.EffectKey,
                    string.IsNullOrWhiteSpace(request.InputTextureKey) ? null : request.InputTextureKey,
                    request.Color,
                    request.Strength);
                return JsonSerializer.SerializeToElement(service.Render(renderRequest), OutputOptions);
            });
    }

    private sealed class RenderInput
    {
        public string? EffectKey { get; set; }
        public string? InputTextureKey { get; set; }
        public float[]? Color { get; set; }
        public float? Strength { get; set; }
    }
}
