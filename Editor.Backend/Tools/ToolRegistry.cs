namespace Editor.Backend.Tools;

/// <summary>
/// Owns the ordered set of compiled built-ins plus project-local manifests. Reload
/// replaces the published list only after every configured directory loads cleanly.
/// </summary>
public sealed class ToolRegistry
{
    private readonly IReadOnlyList<ToolManifestDto> _builtIns;
    private readonly IReadOnlyList<string> _searchDirectories;
    private IReadOnlyList<ToolManifestDto> _manifests;

    public ToolRegistry(IEnumerable<ToolManifestDto> builtIns, IEnumerable<string> searchDirectories)
    {
        ArgumentNullException.ThrowIfNull(builtIns);
        ArgumentNullException.ThrowIfNull(searchDirectories);

        _builtIns = Array.AsReadOnly(builtIns.ToArray());
        _searchDirectories = Array.AsReadOnly(
            searchDirectories.Where(directory => !string.IsNullOrWhiteSpace(directory))
                .Select(Path.GetFullPath).ToArray());
        _manifests = Array.AsReadOnly(_builtIns.ToArray());
        Reload();
    }

    public IReadOnlyList<ToolManifestDto> Manifests => _manifests;

    public bool TryGet(string id, out ToolManifestDto manifest)
    {
        foreach (var candidate in _manifests)
        {
            if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
            {
                manifest = candidate;
                return true;
            }
        }

        manifest = null!;
        return false;
    }

    public void Reload()
    {
        var projectManifests = new List<ToolManifestDto>();
        foreach (var directory in _searchDirectories)
        {
            projectManifests.AddRange(ToolManifestLoader.LoadDirectory(directory));
        }

        _manifests = Array.AsReadOnly(Merge(_builtIns, projectManifests).ToArray());
    }

    private static List<ToolManifestDto> Merge(
        IReadOnlyList<ToolManifestDto> builtIns,
        IReadOnlyList<ToolManifestDto> projectManifests)
    {
        var result = new List<ToolManifestDto>(builtIns);
        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        var builtInIds = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < builtIns.Count; index++)
        {
            if (!indexById.TryAdd(builtIns[index].Id, index))
            {
                throw new InvalidOperationException($"Duplicate built-in tool id '{builtIns[index].Id}'.");
            }

            builtInIds.Add(builtIns[index].Id);
        }

        var overriddenBuiltIns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifest in projectManifests)
        {
            if (indexById.TryGetValue(manifest.Id, out var existingIndex))
            {
                if (builtInIds.Contains(manifest.Id) && overriddenBuiltIns.Add(manifest.Id))
                {
                    result[existingIndex] = manifest;
                    continue;
                }

                throw new InvalidOperationException(
                    $"Duplicate project-local tool id '{manifest.Id}'.");
            }

            indexById.Add(manifest.Id, result.Count);
            result.Add(manifest);
        }

        return result;
    }
}
