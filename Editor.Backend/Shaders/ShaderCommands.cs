using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Shaders;

/// <summary>
/// Registers the shader hot-reload command. The preview tool and the watcher
/// both dispatch <c>shader.reloadEffects</c>: it rebuilds project content and
/// queues fresh Effect loads on live ShaderComponents, then emits
/// <see cref="EditorEventTypes.ShaderEffectsReloaded"/> so tool windows can
/// re-render. <c>MutatesScene</c> stays false — the reload swaps GPU instances,
/// never scene data — so the command also works during play mode.
/// </summary>
public static class ShaderCommands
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

    public static void Register(CommandCatalog catalog, ShaderReloadService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            new CommandMetadata(
                Id: "shader.reloadEffects",
                Title: "Reload Shader Effects",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: new[] { EditorEventTypes.ShaderEffectsReloaded },
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = input.Deserialize<ReloadRequest>(InputOptions);
                return JsonSerializer.SerializeToElement(
                    service.Reload(request?.EffectKeys), OutputOptions);
            });
    }

    private sealed class ReloadRequest
    {
        public IReadOnlyList<string>? EffectKeys { get; set; }
    }
}
