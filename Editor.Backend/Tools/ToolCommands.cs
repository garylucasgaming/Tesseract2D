using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Settings;

namespace Editor.Backend.Tools;

/// <summary>
/// Registers tool discovery and window lifecycle commands. None of these commands
/// mutate the scene, create undo entries, or mark the editor dirty.
/// </summary>
public static class ToolCommands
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

    public static void Register(CommandCatalog catalog, ToolRegistry registry, ToolSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            CreateMetadata(
                "tools.list",
                "List Tools",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "tools:read",
                outputType: "array"),
            (_, _) => Serialize(ListTools(registry, session)));

        catalog.Register(
            CreateMetadata(
                "tools.open",
                "Open Tool",
                new[] { "id" },
                new[] { EditorEventTypes.ToolOpened },
                "tools:manage",
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<OpenToolRequest>(input);
                RequireId(request.Id);
                return Serialize(session.Open(request.Id!, request.Geometry, request.Docked, request.Dock));
            });

        catalog.Register(
            CreateMetadata(
                "tools.host.set",
                "Move Tool Host",
                new[] { "id", "docked" },
                new[] { EditorEventTypes.ToolOpened },
                "tools:manage",
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<HostToolRequest>(input);
                RequireId(request.Id);
                RequireKnownTool(registry, request.Id!);
                if (request.Docked is not { } docked)
                {
                    throw new InvalidOperationException("A 'docked' boolean is required.");
                }

                var updated = session.UpdateHost(request.Id!, docked, request.Dock)
                    ?? throw new InvalidOperationException($"Tool '{request.Id}' is not open.");
                return Serialize(updated);
            });

        catalog.Register(
            CreateMetadata(
                "tools.close",
                "Close Tool",
                new[] { "id" },
                new[] { EditorEventTypes.ToolClosed },
                "tools:manage",
                requiresEditorMode: true),
            (input, context) =>
            {
                var request = Deserialize<CloseToolRequest>(input);
                RequireId(request.Id);
                RequireKnownTool(registry, request.Id!);
                if (!session.TryClose(request.Id!, request.Generation))
                {
                    context.SuppressEmittedEvents = true;
                }

                return Serialize(new { id = request.Id! });
            });

        catalog.Register(
            CreateMetadata(
                "tools.reload",
                "Reload Tools",
                Array.Empty<string>(),
                new[] { EditorEventTypes.ToolsReloaded },
                "tools:manage",
                outputType: "array",
                requiresEditorMode: true),
            (_, _) =>
            {
                registry.Reload();
                session.ApplyReload();
                return Serialize(ListTools(registry, session));
            });

        var creation = new ToolCreationService(registry);
        catalog.Register(
            CreateMetadata(
                "tools.create",
                "Create Tool",
                new[] { "id", "title" },
                new[] { EditorEventTypes.ToolManifestsChanged },
                "tools:manage",
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<CreateToolRequest>(input);
                var manifest = creation.Create(request);
                session.ApplyReload();
                return Serialize(manifest);
            });
    }

    /// <summary>
    /// Tools temporarily withheld from tools.list (the feed for the ALL TOOLS
    /// palette and the pinned strip) while they are not yet in a usable state.
    /// Hidden tools stay registered and openable via tools.open, and their
    /// tool.json / React bodies are untouched; remove the id here to re-list it.
    /// </summary>
    private static readonly HashSet<string> HiddenToolIds = new(StringComparer.Ordinal)
    {
        "chiptune",
    };

    private static IReadOnlyList<ToolManifestDto> ListTools(ToolRegistry registry, ToolSession session)
    {
        var windows = session.ListWindows().ToDictionary(window => window.Id, StringComparer.Ordinal);
        return Array.AsReadOnly(registry.Manifests
            .Where(manifest => !HiddenToolIds.Contains(manifest.Id))
            .Select(manifest =>
        {
            windows.TryGetValue(manifest.Id, out var window);
            return manifest with
            {
                IsOpen = window is not null,
                IsVisible = window?.IsVisible ?? session.IsVisible(manifest.Id),
                Geometry = window?.Geometry,
                IsDocked = window?.IsDocked ?? (window is null && session.IsDocked(manifest.Id)),
                IsDockable = manifest.Dockable,
                Dock = window?.Dock ?? manifest.Dock,
            };
        }).ToArray());
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission,
        string outputType = "object",
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = outputType }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false,
            RequiresEditorMode: requiresEditorMode);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private static void RequireId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException("A tool id is required.");
        }
    }

    private static void RequireKnownTool(ToolRegistry registry, string id)
    {
        if (!registry.TryGet(id, out _))
        {
            throw new InvalidOperationException($"Unknown tool id '{id}'.");
        }
    }

    private sealed class OpenToolRequest
    {
        public string? Id { get; set; }

        public WindowGeometryDto? Geometry { get; set; }

        public bool? Docked { get; set; }

        public string? Dock { get; set; }
    }

    private sealed class HostToolRequest
    {
        public string? Id { get; set; }

        public bool? Docked { get; set; }

        public string? Dock { get; set; }
    }

    private sealed class CloseToolRequest
    {
        public string? Id { get; set; }

        public long? Generation { get; set; }
    }
}
