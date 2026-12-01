namespace Editor.Backend.Settings;

/// <summary>
/// Reads and writes editor-only entity icon metadata. Scene-key and entity-key
/// normalization live here and in the settings service; this class owns all
/// filesystem access, image validation, and data URL creation.
/// </summary>
public sealed class EntityIconService
{
    private const int MaxImageBytes = 256 * 1024;

    private readonly UserSettingsService _settings;

    public EntityIconService(UserSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public async Task<EntityIconCatalogDto> GetAsync(
        string projectRoot,
        string scenePath,
        IEnumerable<string> entityIds,
        string? entityId = null)
    {
        ArgumentNullException.ThrowIfNull(entityIds);

        var root = RequireProjectRoot(projectRoot);
        var sceneKey = RequireSceneKey(scenePath);
        var allowed = entityIds
            .Select(EntityIconSyntax.NormalizeEntityId)
            .Where(id => id is not null)
            .Select(id => id!)
            .ToHashSet(StringComparer.Ordinal);

        if (entityId is not null)
        {
            var requested = EntityIconSyntax.NormalizeEntityId(entityId)
                ?? throw new ArgumentException("An entity id is required.", nameof(entityId));
            allowed = allowed
                .Where(id => string.Equals(id, requested, StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
        }

        var settings = await _settings.LoadAsync().ConfigureAwait(false);
        settings.EntityIconsByScene.TryGetValue(sceneKey, out var assignments);

        var icons = new Dictionary<string, EntityIconViewDto>(StringComparer.Ordinal);
        foreach (var id in allowed)
        {
            var assignment = assignments is not null && assignments.TryGetValue(id, out var stored)
                ? stored
                : DefaultAssignment();
            icons[id] = CreateView(root, assignment);
        }

        return new EntityIconCatalogDto(sceneKey, icons, ListImages(root));
    }

    public async Task<EntityIconViewDto> SetAsync(
        string projectRoot,
        string scenePath,
        string entityId,
        EntityIconSetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var root = RequireProjectRoot(projectRoot);
        var sceneKey = RequireSceneKey(scenePath);
        var id = EntityIconSyntax.NormalizeEntityId(entityId)
            ?? throw new ArgumentException("An entity id is required.", nameof(entityId));

        var shape = EntityIconSyntax.RequireShape(request.Shape);
        var color = EntityIconSyntax.RequireColor(request.Color);
        string? imagePath = null;
        if (!string.IsNullOrWhiteSpace(request.ImageRelativePath))
        {
            imagePath = EntityIconSyntax.NormalizeImageFileName(request.ImageRelativePath)
                ?? throw new ArgumentException(
                    $"Invalid entity icon image path '{request.ImageRelativePath}'.",
                    nameof(request));
            if (!TryReadImage(root, imagePath, out _, out var issue))
            {
                throw new ArgumentException(
                    $"Invalid entity icon image '{imagePath}': {issue}.",
                    nameof(request));
            }
        }

        EntityIconAssignmentDto? assignment = null;
        if (shape != EntityIconSyntax.DefaultShape || color is not null || imagePath is not null)
        {
            assignment = new EntityIconAssignmentDto(shape, color, imagePath);
        }

        var settings = await _settings.LoadAsync().ConfigureAwait(false);
        if (!settings.EntityIconsByScene.TryGetValue(sceneKey, out var assignments))
        {
            assignments = new Dictionary<string, EntityIconAssignmentDto>(StringComparer.Ordinal);
            settings.EntityIconsByScene[sceneKey] = assignments;
        }

        if (assignment is null)
        {
            assignments.Remove(id);
            if (assignments.Count == 0)
            {
                settings.EntityIconsByScene.Remove(sceneKey);
            }
        }
        else
        {
            assignments[id] = assignment;
        }

        await _settings.SaveAsync(settings).ConfigureAwait(false);
        return CreateView(root, assignment ?? DefaultAssignment());
    }

    private static EntityIconViewDto CreateView(string projectRoot, EntityIconAssignmentDto assignment)
    {
        if (assignment.ImageRelativePath is null)
        {
            return View(assignment, null, null);
        }

        if (TryReadImage(projectRoot, assignment.ImageRelativePath, out var dataUrl, out var issue))
        {
            return View(assignment, dataUrl, null);
        }

        return View(
            DefaultAssignment() with { ImageRelativePath = assignment.ImageRelativePath },
            null,
            issue);
    }

    private static IReadOnlyList<string> ListImages(string projectRoot)
    {
        var iconsDirectory = GetIconsDirectory(projectRoot);
        if (!Directory.Exists(iconsDirectory) || new DirectoryInfo(iconsDirectory).LinkTarget is not null)
        {
            return Array.Empty<string>();
        }

        return Directory.EnumerateFiles(iconsDirectory, "*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name is not null &&
                           string.Equals(
                               EntityIconSyntax.NormalizeImageFileName(name),
                               name,
                               StringComparison.Ordinal))
            .Where(name => new FileInfo(Path.Combine(iconsDirectory, name!)).LinkTarget is null)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => name!)
            .ToArray();
    }

    private static bool TryReadImage(
        string projectRoot,
        string fileName,
        out string? dataUrl,
        out string? issue)
    {
        dataUrl = null;
        issue = null;

        var normalized = EntityIconSyntax.NormalizeImageFileName(fileName);
        if (normalized is null)
        {
            issue = "invalid";
            return false;
        }

        var iconsDirectory = GetIconsDirectory(projectRoot);
        if (new DirectoryInfo(iconsDirectory).LinkTarget is not null)
        {
            issue = "invalid";
            return false;
        }

        var fullPath = Path.GetFullPath(Path.Combine(iconsDirectory, normalized));
        var directoryPrefix = iconsDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? iconsDirectory
            : iconsDirectory + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase))
        {
            issue = "invalid";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            issue = "missing";
            return false;
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null || file.Length == 0 || file.Length > MaxImageBytes)
        {
            issue = "invalid";
            return false;
        }

        var bytes = File.ReadAllBytes(fullPath);
        var mime = DetectMime(bytes, Path.GetExtension(normalized));
        if (mime is null)
        {
            issue = "invalid";
            return false;
        }

        dataUrl = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        return true;
    }

    private static string? DetectMime(byte[] bytes, string extension)
    {
        var expected = extension.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => null,
        };
        if (expected is null)
        {
            return null;
        }

        var detected = expected switch
        {
            "image/png" => bytes.Length >= 8 &&
                           bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71 &&
                           bytes[4] == 13 && bytes[5] == 10 && bytes[6] == 26 && bytes[7] == 10,
            "image/jpeg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
            "image/gif" => bytes.Length >= 6 &&
                           (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' &&
                            bytes[3] == '8' && bytes[4] is (byte)'7' or (byte)'9' && bytes[5] == 'a'),
            "image/webp" => bytes.Length >= 12 &&
                            bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
                            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P',
            _ => false,
        };

        return detected ? expected : null;
    }

    private static EntityIconViewDto View(
        EntityIconAssignmentDto assignment,
        string? imageDataUrl,
        string? imageIssue)
        => new(
            assignment.Shape,
            assignment.Color,
            assignment.ImageRelativePath,
            imageDataUrl,
            imageIssue);

    private static EntityIconAssignmentDto DefaultAssignment()
        => new(EntityIconSyntax.DefaultShape, null, null);

    private static string RequireProjectRoot(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            throw new ArgumentException("A project root is required.", nameof(projectRoot));
        }

        try
        {
            return Path.GetFullPath(projectRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException("A valid project root is required.", nameof(projectRoot), ex);
        }
    }

    private static string RequireSceneKey(string scenePath)
        => EntityIconSyntax.NormalizeSceneKey(scenePath)
           ?? throw new ArgumentException("A valid scene path is required.", nameof(scenePath));

    private static string GetIconsDirectory(string projectRoot)
        => Path.GetFullPath(Path.Combine(projectRoot, "Editor", "Icons"));
}
