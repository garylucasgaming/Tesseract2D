using Editor.Backend.Scenes;

namespace Editor.Backend.Settings;

/// <summary>
/// Owns editor-only sibling order. Order is stored in user settings per scene path;
/// no scene, entity, or engine DTO is changed. Missing ids are appended in their
/// current hierarchy position so newly spawned entities remain visible.
/// </summary>
public sealed class HierarchyOrderService
{
    private readonly UserSettingsService _settings;

    public HierarchyOrderService(UserSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public IReadOnlyList<string> ApplyOrder(string scenePath, IReadOnlyList<string> currentIds)
    {
        ArgumentNullException.ThrowIfNull(currentIds);

        var sceneKey = RequireSceneKey(scenePath);
        var settings = _settings.LoadAsync().GetAwaiter().GetResult();
        settings.HierarchyOrderByScene.TryGetValue(sceneKey, out var saved);

        var current = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in currentIds)
        {
            var key = NormalizeKey(id);
            if (key is not null)
            {
                current.Add(key);
            }
        }

        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in saved ?? new List<string>())
        {
            var key = NormalizeKey(id);
            if (key is not null && current.Contains(key) && seen.Add(key))
            {
                ordered.Add(key);
            }
        }

        foreach (var key in current)
        {
            if (seen.Add(key))
            {
                ordered.Add(key);
            }
        }

        return ordered;
    }

    public async Task<SceneHierarchyDto> ReorderAsync(
        string scenePath,
        string id,
        string targetId,
        string position,
        SceneHierarchyDto current)
    {
        ArgumentNullException.ThrowIfNull(current);

        var sceneKey = RequireSceneKey(scenePath);
        var sourceKey = RequireEntityKey(id, nameof(id));
        var targetKey = RequireEntityKey(targetId, nameof(targetId));
        if (string.Equals(sourceKey, targetKey, StringComparison.Ordinal))
        {
            throw new ArgumentException("An entity cannot be reordered relative to itself.", nameof(targetId));
        }

        if (!string.Equals(position, "before", StringComparison.Ordinal) &&
            !string.Equals(position, "after", StringComparison.Ordinal))
        {
            throw new ArgumentException("'position' must be 'before' or 'after'.", nameof(position));
        }

        var entities = current.Entities?.ToList() ?? new List<SceneEntityDto>();
        var sourceIndex = entities.FindIndex(entity => string.Equals(
            NormalizeKey(entity.Id), sourceKey, StringComparison.Ordinal));
        var targetIndex = entities.FindIndex(entity => string.Equals(
            NormalizeKey(entity.Id), targetKey, StringComparison.Ordinal));
        if (sourceIndex < 0 || targetIndex < 0)
        {
            throw new InvalidOperationException("Both reorder ids must exist in the active scene.");
        }

        var source = entities[sourceIndex];
        var target = entities[targetIndex];
        if (!string.Equals(source.ParentId, target.ParentId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only siblings can be reordered.");
        }

        var sourceRange = SubtreeRange(entities, sourceIndex);
        var targetRange = SubtreeRange(entities, targetIndex);
        if (sourceRange.Start <= targetRange.End && targetRange.Start <= sourceRange.End)
        {
            throw new InvalidOperationException("Reorder subtrees must not overlap.");
        }

        var ordered = ApplyOrder(scenePath, entities.Select(entity => entity.Id).ToArray()).ToList();
        var sourceIds = entities
            .GetRange(sourceRange.Start, sourceRange.End - sourceRange.Start + 1)
            .Select(entity => RequireEntityKey(entity.Id, nameof(current)))
            .ToList();
        var sourceSet = sourceIds.ToHashSet(StringComparer.Ordinal);
        var remaining = ordered.Where(id => !sourceSet.Contains(id)).ToList();

        var anchor = NormalizeKey(entities[position == "before" ? targetRange.Start : targetRange.End].Id)!;
        var anchorIndex = remaining.IndexOf(anchor);
        if (anchorIndex < 0)
        {
            throw new InvalidOperationException("The reorder target is missing from the saved order.");
        }

        remaining.InsertRange(position == "before" ? anchorIndex : anchorIndex + 1, sourceIds);

        var settings = await _settings.LoadAsync().ConfigureAwait(false);
        settings.HierarchyOrderByScene[sceneKey] = remaining;
        await _settings.SaveAsync(settings).ConfigureAwait(false);

        var rank = remaining
            .Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => pair.index, StringComparer.Ordinal);
        return current with
        {
            Entities = entities
                .Select(entity =>
                {
                    var key = NormalizeKey(entity.Id);
                    return key is not null && rank.TryGetValue(key, out var order)
                        ? entity with { Order = order }
                        : entity;
                })
                .ToArray(),
        };
    }

    private static (int Start, int End) SubtreeRange(IReadOnlyList<SceneEntityDto> entities, int index)
    {
        var depth = entities[index].Depth;
        var end = index;
        while (end + 1 < entities.Count && entities[end + 1].Depth > depth)
        {
            end++;
        }

        return (index, end);
    }

    private static string RequireSceneKey(string? scenePath)
        => EntityIconSyntax.NormalizeSceneKey(scenePath)
           ?? throw new ArgumentException("A scene path is required.", nameof(scenePath));

    private static string? NormalizeKey(string? id)
        => EntityIconSyntax.NormalizeEntityKey(id);

    private static string RequireEntityKey(string? id, string parameterName)
        => NormalizeKey(id) ?? throw new ArgumentException("An entity id is required.", parameterName);
}
