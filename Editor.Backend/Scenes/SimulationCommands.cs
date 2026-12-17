using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers play/pause/stop commands. They control editor simulation state and
/// never mark the scene dirty or create undo entries.
/// </summary>
public static class SimulationCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        RegisterCommand(catalog, "simulation.play", "Play Simulation", session.Play);
        RegisterCommand(catalog, "simulation.pause", "Pause Simulation", session.Pause);
        RegisterCommand(catalog, "simulation.stop", "Stop Simulation", session.Stop);

        // Read-only state probe (no emitted events): lets a (re)connected shell
        // resync its play/pause/stop button state when the live
        // SimulationStateChanged event was missed (shell reload mid-play).
        catalog.Register(
            new CommandMetadata(
                Id: "simulation.state",
                Title: "Simulation State",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = Array.Empty<string>() }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: Array.Empty<string>(),
                Undoable: false,
                MutatesScene: false),
            (_, _) => JsonSerializer.SerializeToElement(session.GetSimulationState(), OutputOptions));
    }

    private static void RegisterCommand(
        CommandCatalog catalog,
        string id,
        string title,
        Func<SimulationStateDto> execute)
        => catalog.Register(
            new CommandMetadata(
                Id: id,
                Title: title,
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = Array.Empty<string>() }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: new[] { EditorEventTypes.SimulationStateChanged },
                Permissions: new[] { "simulation:write" },
                Undoable: false,
                MutatesScene: false),
            (_, _) => JsonSerializer.SerializeToElement(execute(), OutputOptions));
}
