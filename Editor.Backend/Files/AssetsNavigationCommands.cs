using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Files;

/// <summary>
/// Cross-tool navigation for the Assets browser (A27/A28): asks the open Assets
/// tool window to navigate to a project entry and select it. The command itself
/// only publishes a payload-carrying <see cref="EditorEventTypes.ProjectFilesChanged"/>;
/// the React Assets browser listens for that payload and drives its own tree —
/// tool windows never command each other directly.
/// </summary>
public static class AssetsNavigationCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// The last requested navigation target lives in a host-owned
    /// <see cref="AssetNavigationTarget"/>: a freshly opened Assets webview
    /// mounts AFTER the navigate event was published, so the event alone would
    /// be lost; the browser fetches this target on mount instead. The target
    /// expires after a short window and is cleared on project changes, so a
    /// stale target cannot hijack an unrelated later window open.
    /// </summary>
    public static void Register(CommandCatalog catalog, ProjectFileCommands fileCommands, EventBus eventBus, AssetNavigationTarget navigationTarget)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(fileCommands);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(navigationTarget);

        catalog.Register(
            new CommandMetadata(
                Id: "assets.navigate",
                Title: "Navigate Assets Browser",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "relativePath" } }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                // EmittedEvents stays empty: the dispatcher's automatic emission
                // carries the command output, but cross-tool navigation needs a
                // dedicated { path, action } payload, published below.
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = JsonSerializer.Deserialize<NavigateRequest>(input, InputOptions)
                              ?? throw new InvalidOperationException("Command input was empty.");
                var relativePath = (request.RelativePath ?? string.Empty).Trim();
                if (relativePath.Length == 0)
                {
                    throw new ArgumentException("A project-relative path is required.", nameof(request.RelativePath));
                }

                // Canonicalize through the same project-root guards every file
                // command uses, so a navigate request can never point outside the
                // project root or at a reparse point.
                var resolved = fileCommands.Canonicalize(relativePath);

                var payload = JsonSerializer.SerializeToElement(new { path = resolved, action = "navigate" }, OutputOptions);
                // Set before publishing: a mounting browser that misses the
                // event (not yet subscribed) must still find the target when
                // its pendingNavigate fetch lands.
                navigationTarget.Set(resolved);
                eventBus.Publish(new EditorEvent(EditorEventTypes.ProjectFilesChanged, payload, "assets.navigate"));

                return JsonSerializer.SerializeToElement(new { relativePath = resolved }, OutputOptions);
            });

        catalog.Register(
            new CommandMetadata(
                Id: "assets.pendingNavigate",
                Title: "Get Pending Assets Navigation",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = Array.Empty<string>() }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                // EmittedEvents stays empty: fetching is not a navigation request.
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var pending = navigationTarget.TryConsume();
                return JsonSerializer.SerializeToElement(new { relativePath = pending }, OutputOptions);
            });
    }

    private sealed class NavigateRequest
    {
        public string? RelativePath { get; set; }
    }
}
