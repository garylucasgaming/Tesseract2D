using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers the React inspector's NetworkComponent commands (Networking plan
/// Phase 1; React path only — WinForms is frozen and gets no new UI). The
/// session owns the live scene mutation; this module validates input and
/// serializes DTO output, following <see cref="ComponentCommands"/>' pattern.
/// </summary>
public static class NetworkComponentCommands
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

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        // The Editor.Backend → Engine.Networking ProjectReference only makes the
        // assembly *loadable*; touching the type here forces the load at host
        // startup, before any project open, so scene reconstruction and
        // ListComponentTypes' AppDomain scan resolve NetworkComponent like every
        // other component type (the session still accesses the instance
        // reflectively — see EditorSceneSession.FindNetworkComponent).
        _ = typeof(Engine.Networking.Replication.NetworkComponent);

        catalog.Register(
            CreateMetadata(
                "network.component.get",
                "Get Network Component",
                new[] { "entityId" },
                Array.Empty<string>(),
                new[] { "property:read" },
                mutatesScene: false),
            (input, _) =>
            {
                var request = Deserialize<NetworkComponentReadRequest>(input);
                return Serialize(session.GetNetworkComponent(request.EntityId!));
            });

        catalog.Register(
            CreateMetadata(
                "network.component.update",
                "Update Network Component",
                new[] { "entityId", "syncedComponentTypeNames", "ownership", "syncIntervalOverride" },
                new[] { EditorEventTypes.PropertyChanged },
                new[] { "property:write" },
                mutatesScene: true),
            (input, _) =>
            {
                var request = Deserialize<NetworkComponentUpdateRequest>(input);
                return Serialize(session.UpdateNetworkComponent(
                    request.EntityId!,
                    request.SyncedComponentTypeNames ?? Array.Empty<string>(),
                    request.Ownership,
                    request.SyncIntervalOverride));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions,
        bool mutatesScene)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: mutatesScene);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);
}
