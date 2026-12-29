using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.Serialization;

namespace Editor.Backend.Projects;

/// <summary>
/// Registers the React Multiplayer tool's project-level session settings
/// (Networking plan Phase 2; React path only — WinForms is frozen and gets no
/// new UI). <c>multiplayer.settings.get</c> exposes the manifest's
/// <c>Multiplayer</c> block and <c>multiplayer.settings.set</c> validates and
/// persists it (load-modify-save, then <c>ApplyProjectManifest</c> +
/// <c>SaveProjectManifest</c>), following <see cref="ProjectSettingsCommands"/>'s
/// pattern. In-built games consume these settings at runtime through
/// <c>Engine.Networking.Session.MultiplayerLauncher</c>; this module persists
/// and validates.
/// </summary>
public static class MultiplayerSettingsCommands
{
    private const int MinTickRate = 1;
    private const int MaxTickRate = 240;
    private const int MinMaxPlayers = 1;
    private const int MaxMaxPlayers = 64;
    private const int MinPort = 1;
    private const int MaxPort = 65535;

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

        catalog.Register(
            CreateMetadata(
                "multiplayer.settings.get",
                "Get Multiplayer Settings",
                Array.Empty<string>(),
                Array.Empty<string>()),
            (_, _) => Serialize(GetSettings(session)));

        catalog.Register(
            CreateMetadata(
                "multiplayer.settings.set",
                "Set Multiplayer Settings",
                Array.Empty<string>(),
                new[] { EditorEventTypes.ProjectSettingsChanged }),
            (input, _) =>
            {
                var request = Deserialize<SetMultiplayerSettingsRequest>(input);
                return Serialize(SetSettings(session, request));
            });
    }

    private static MultiplayerSettingsDto GetSettings(EditorSceneSession session)
    {
        var manifest = session.RequireProjectManifest();
        manifest.Multiplayer ??= new MultiplayerSettingsDto();
        return manifest.Multiplayer;
    }

    private static MultiplayerSettingsDto SetSettings(
        EditorSceneSession session,
        SetMultiplayerSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var manifest = session.RequireProjectManifest();
        manifest.Multiplayer ??= new MultiplayerSettingsDto();
        var settings = manifest.Multiplayer;

        // Omitted (null) fields keep the authored value, matching how
        // project.manifest.save treats optional draft members.
        if (request.TickRate is { } tickRate)
        {
            ValidateRange(tickRate, MinTickRate, MaxTickRate, nameof(request.TickRate), "Hz");
            settings.TickRate = tickRate;
        }

        if (request.MaxPlayers is { } maxPlayers)
        {
            ValidateRange(maxPlayers, MinMaxPlayers, MaxMaxPlayers, nameof(request.MaxPlayers), "players");
            settings.MaxPlayers = maxPlayers;
        }

        if (request.Port is { } port)
        {
            ValidateRange(port, MinPort, MaxPort, nameof(request.Port), "ports");
            settings.Port = port;
        }

        if (request.NatPunch is { } natPunch)
            settings.NatPunch = natPunch;

        if (request.PunchServerAddress is { } punchServerAddress)
        {
            // No format police beyond a light "host[:port]" sanity check: the
            // punch server is wherever the user runs one. Whitespace anywhere
            // in the address is the only rejection.
            var trimmed = punchServerAddress.Trim();
            if (trimmed.Length > 0 && trimmed.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0)
            {
                throw new ArgumentException(
                    $"'{nameof(request.PunchServerAddress)}' must be empty or 'host[:port]' without whitespace.",
                    nameof(request.PunchServerAddress));
            }

            settings.PunchServerAddress = trimmed;
        }

        if (request.DefaultAuthority is { } authority)
        {
            if (!string.Equals(authority, "Server", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(authority, "PlayerOwner", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"'{nameof(request.DefaultAuthority)}' must be 'Server' or 'PlayerOwner'.",
                    nameof(request.DefaultAuthority));
            }

            settings.DefaultAuthority = string.Equals(authority, "PlayerOwner", StringComparison.OrdinalIgnoreCase)
                ? "PlayerOwner"
                : "Server";
        }

        if (request.JoinScene is { } joinScene)
            settings.JoinScene = joinScene.Trim();

        session.ApplyProjectManifest(manifest);
        session.SaveProjectManifest();
        return settings;
    }

    private static void ValidateRange(int value, int min, int max, string field, string unit)
    {
        if (value < min || value > max)
        {
            throw new ArgumentException(
                $"'{field}' must be between {min} and {max} ({unit}).", field);
        }
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { "project:read", "project:manage" },
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class SetMultiplayerSettingsRequest
    {
        public int? TickRate { get; set; }
        public int? MaxPlayers { get; set; }
        public int? Port { get; set; }
        public bool? NatPunch { get; set; }
        public string? PunchServerAddress { get; set; }
        public string? DefaultAuthority { get; set; }
        public string? JoinScene { get; set; }
    }
}
