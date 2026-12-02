using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Scripts;

/// <summary>
/// Registers the gameplay-script lifecycle commands (A29). The heavy work —
/// build, collectible-ALC swap, auto-save + scene reload — happens in
/// <see cref="GameplayScriptService"/>; this module only validates input,
/// delegates, and serializes DTO output.
/// </summary>
public static class ScriptCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EditorSceneSession session, GameplayScriptService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            new CommandMetadata(
                Id: "scripts.reloadTypes",
                Title: "Reload Gameplay Script Types",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = Array.Empty<string>() }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                // EmittedEvents stays empty: the service publishes dedicated
                // payload events (ScriptTypesReloaded + SceneHierarchyChanged).
                // MutatesScene stays false because the reload AUTO-SAVES the
                // scene first (SaveAndReloadScene -> MarkClean); the dispatcher's
                // MutatesScene dirty marking would immediately re-dirty the
                // just-saved scene. RequiresEditorMode keeps the playing gate.
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "scene:write" },
                Undoable: false,
                MutatesScene: false,
                RequiresEditorMode: true),
            (input, _) => JsonSerializer.SerializeToElement(service.Reload("scripts.reloadTypes"), OutputOptions));
    }
}
