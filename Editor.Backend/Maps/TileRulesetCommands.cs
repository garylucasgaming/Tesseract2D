using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Maps;

/// <summary>
/// Registers the Phase 4b smart-tiling ruleset commands (map.ruleset.*).
/// Lifecycle: get/create/load/set/save for the active map's bound
/// <c>.tilerules.yaml</c> asset, plus per-family CRUD with overrides and
/// random variants, plus Phase 5 per-sheet-tile animations (set/remove).
/// Mutations auto-save the bound asset so the engine-side
/// renderer's timestamp cache picks the change up on the next frame; the map's
/// <c>TileRulesetPath</c> binding changes with create/set (scene data), which
/// is why those two mutate the scene.
/// </summary>
public static class TileRulesetCommands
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

    internal static void Register(CommandCatalog catalog, EditorSceneSession session, TileRulesetToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(service);

        // Ruleset mutations repaint family cells, so every command emits
        // MapTileChanged to refresh the native overlay and the webview.
        Register(
            catalog,
            "map.ruleset.get",
            "Get Map Ruleset",
            Array.Empty<string>(),
            _ => service.Get(),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.create",
            "Create Map Ruleset",
            new[] { "name" },
            input => service.Create(Require(input, "name")),
            mutatesScene: true);

        Register(
            catalog,
            "map.ruleset.load",
            "Load Map Ruleset",
            new[] { "path" },
            input => service.Load(Require(input, "path")),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.set",
            "Bind Map Ruleset",
            new[] { "path" },
            input => service.Set(Require(input, "path")),
            mutatesScene: true);

        Register(
            catalog,
            "map.ruleset.save",
            "Save Map Ruleset",
            Array.Empty<string>(),
            _ => service.Save(),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.add",
            "Add Ruleset Family",
            new[] { "name", "customValue", "matchMode" },
            input => service.FamilyAdd(input.Deserialize<RulesetFamilyAddRequest>(InputOptions) ?? new RulesetFamilyAddRequest()),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.update",
            "Update Ruleset Family",
            new[] { "customValue" },
            input => service.FamilyUpdate(input.Deserialize<RulesetFamilyUpdateRequest>(InputOptions) ?? new RulesetFamilyUpdateRequest()),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.remove",
            "Remove Ruleset Family",
            new[] { "customValue" },
            input => service.FamilyRemove(RequireInt(input, "customValue")),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.override.set",
            "Set Ruleset Override",
            new[] { "customValue", "neighborMask", "sheetTileIndex" },
            input => service.OverrideSet(input.Deserialize<RulesetOverrideRequest>(InputOptions) ?? new RulesetOverrideRequest()),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.override.remove",
            "Remove Ruleset Override",
            new[] { "customValue", "neighborMask" },
            input => service.OverrideRemove(input.Deserialize<RulesetOverrideRemoveRequest>(InputOptions) ?? new RulesetOverrideRemoveRequest()),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.variant.set",
            "Set Ruleset Variant",
            new[] { "customValue", "sheetTileIndex" },
            input => service.VariantSet(input.Deserialize<RulesetVariantRequest>(InputOptions) ?? new RulesetVariantRequest()),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.family.variant.remove",
            "Remove Ruleset Variant",
            new[] { "customValue", "sheetTileIndex" },
            input => service.VariantRemove(input.Deserialize<RulesetVariantRemoveRequest>(InputOptions) ?? new RulesetVariantRemoveRequest()),
            mutatesScene: false);

        // Phase 5 animated tiles: animations are keyed by sheet tile index on
        // the ruleset (top-level, not per family); map.ruleset.get carries the
        // current animations in its state DTO.
        Register(
            catalog,
            "map.ruleset.animation.set",
            "Set Tile Animation",
            new[] { "sheetTileIndex", "frames" },
            input => service.AnimationSet(input.Deserialize<RulesetAnimationRequest>(InputOptions) ?? new RulesetAnimationRequest()),
            mutatesScene: false);

        Register(
            catalog,
            "map.ruleset.animation.remove",
            "Remove Tile Animation",
            new[] { "sheetTileIndex" },
            input => service.AnimationRemove(RequireInt(input, "sheetTileIndex")),
            mutatesScene: false);
    }

    private static void Register(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        Func<JsonElement, RulesetStateDto> execute,
        bool mutatesScene)
        => catalog.Register(
            new CommandMetadata(
                Id: id,
                Title: title,
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                // Auto-save keeps the bound asset authoritative; the UI refreshes
                // through MapTileChanged like the rest of the tilemap tooling.
                EmittedEvents: new[] { EditorEventTypes.MapTileChanged },
                Permissions: new[] { mutatesScene ? "map:write" : "map:read" },
                Undoable: false,
                MutatesScene: mutatesScene,
                RequiresEditorMode: false),
            (input, _) => JsonSerializer.SerializeToElement(execute(input), OutputOptions));

    private static string Require(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException($"'{propertyName}' cannot be blank.", propertyName);
        }

        return text.Trim();
    }

    private static int RequireInt(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        if (!value.TryGetInt32(out var parsed))
        {
            throw new ArgumentException($"'{propertyName}' must be an integer.", propertyName);
        }

        return parsed;
    }
}
