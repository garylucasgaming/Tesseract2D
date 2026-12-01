namespace Editor.Backend.Scenes;

public sealed record SceneCatalogEntry(string Name, string Path);

public sealed class SceneCatalog
{
    private readonly Dictionary<string, SceneCatalogEntry> _byPath =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _startupScenePath;

    public SceneCatalog(
        IReadOnlyList<SceneCatalogEntry> entries,
        string rootPath,
        string startupScenePath)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("A project root path is required.", nameof(rootPath));
        }

        if (string.IsNullOrWhiteSpace(startupScenePath))
        {
            throw new ArgumentException("A startup scene path is required.", nameof(startupScenePath));
        }

        var normalized = entries
            .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Path))
            .Select(entry => entry with { Path = NormalizePath(entry.Path) })
            .ToList();

        Entries = normalized.AsReadOnly();
        foreach (var entry in normalized)
        {
            _byPath[entry.Path] = entry;
        }

        _startupScenePath = NormalizePath(startupScenePath);
    }

    public IReadOnlyList<SceneCatalogEntry> Entries { get; }

    public bool TryGet(string scenePath, out SceneCatalogEntry entry)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            entry = null!;
            return false;
        }

        return _byPath.TryGetValue(NormalizePath(scenePath), out entry!);
    }

    public SceneCatalogEntry? ResolveInitial(string? lastUsedScenePath)
    {
        if (!string.IsNullOrWhiteSpace(lastUsedScenePath) && TryGet(lastUsedScenePath, out var lastUsed))
        {
            return lastUsed;
        }

        return TryGet(_startupScenePath, out var startup) ? startup : null;
    }

    internal static string NormalizePath(string scenePath)
    {
        ArgumentNullException.ThrowIfNull(scenePath);
        return scenePath.Replace('\\', '/').Trim().TrimStart('/');
    }
}
