namespace Editor.Backend.Tools;

/// <summary>
/// Owns the ordered set of compiled built-ins plus project-local manifests. Reload
/// replaces the published list only after every configured directory loads cleanly.
/// </summary>
public sealed class ToolRegistry
{
    private readonly IReadOnlyList<ToolManifestDto> _builtIns;
    private IReadOnlyList<string> _searchDirectories;
    private IReadOnlyList<ToolManifestDto> _manifests;

    public ToolRegistry(IEnumerable<ToolManifestDto> builtIns, IEnumerable<string> searchDirectories)
    {
        ArgumentNullException.ThrowIfNull(builtIns);
        ArgumentNullException.ThrowIfNull(searchDirectories);

        _builtIns = Array.AsReadOnly(builtIns.ToArray());
        BuiltInIds = Array.AsReadOnly(_builtIns.Select(manifest => manifest.Id).ToArray());
        _searchDirectories = NormalizeDirectories(searchDirectories);
        _manifests = Array.AsReadOnly(_builtIns.ToArray());
        Reload();
    }

    /// <summary>
    /// Ids of the built-ins this registry owns; project tools must not reuse them
    /// (the wizard rejects built-in id reuse at create time).
    /// </summary>
    public IReadOnlyList<string> BuiltInIds { get; }

    /// <summary>
    /// Current project-local manifest directories, replaced by
    /// <see cref="SetProjectDirectories"/>; empty means built-ins-only.
    /// </summary>
    public IReadOnlyList<string> ProjectDirectories => _searchDirectories;

    /// <summary>
    /// Replaces the project-local search directories (validated as full paths) and
    /// reloads. The list is replaced wholesale: an empty reset publishes only
    /// built-ins, and a reload that hits a broken manifest keeps the previous list.
    /// </summary>
    public void SetProjectDirectories(IEnumerable<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);

        _searchDirectories = NormalizeDirectories(directories);
        Reload();
    }

    private static IReadOnlyList<string> NormalizeDirectories(IEnumerable<string> directories)
        => Array.AsReadOnly(
            directories.Where(directory => !string.IsNullOrWhiteSpace(directory))
                .Select(Path.GetFullPath).ToArray());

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
