namespace Editor.Backend.Settings;

/// <summary>
/// Editor-only icon metadata stored in user settings. It never becomes part of
/// a scene, entity, or engine manifest.
/// </summary>
public sealed record EntityIconAssignmentDto(
    string Shape,
    string? Color,
    string? ImageRelativePath);

public sealed record EntityIconViewDto(
    string Shape,
    string? Color,
    string? ImageRelativePath,
    string? ImageDataUrl,
    string? ImageIssue);

public sealed record EntityIconCatalogDto(
    string ScenePath,
    IReadOnlyDictionary<string, EntityIconViewDto> Icons,
    IReadOnlyList<string> Images);

public sealed record EntityIconSetRequest(
    string? Shape,
    string? Color,
    string? ImageRelativePath);

/// <summary>
/// Syntax rules shared by settings normalization and the icon service.
/// Filesystem existence, MIME, and size validation stay in EntityIconService.
/// </summary>
internal static class EntityIconSyntax
{
    public const string DefaultShape = "default";

    private static readonly HashSet<string> Shapes = new(StringComparer.Ordinal)
    {
        "default",
        "circle",
        "square",
        "rhombus",
        "triangle",
    };

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".gif",
        ".webp",
    };

    public static string? NormalizeSceneKey(string? scenePath)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            return null;
        }

        var normalized = scenePath.Trim().Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || IsRooted(normalized))
        {
            return null;
        }

        return normalized.Split('/').Any(segment => segment is "." or "..")
            ? null
            : normalized;
    }

    public static string? NormalizeEntityId(string? entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
        {
            return null;
        }

        var normalized = entityId.Trim();
        return normalized.Length == 0 ? null : normalized;
    }

    public static string? NormalizeEntityKey(string? entityId)
    {
        var normalized = NormalizeEntityId(entityId);
        if (normalized is null)
        {
            return null;
        }

        return Guid.TryParse(normalized, out var id) ? id.ToString("D") : normalized;
    }

    public static string RequireShape(string? shape)
    {
        if (string.IsNullOrWhiteSpace(shape))
        {
            return DefaultShape;
        }

        var normalized = shape.Trim().ToLowerInvariant();
        if (!Shapes.Contains(normalized))
        {
            throw new ArgumentException($"Unsupported entity icon shape '{shape}'.", nameof(shape));
        }

        return normalized;
    }

    public static string? RequireColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return null;
        }

        var normalized = color.Trim().ToLowerInvariant();
        if (!IsColor(normalized))
        {
            throw new ArgumentException($"Invalid entity icon color '{color}'.", nameof(color));
        }

        return normalized;
    }

    public static string? NormalizeImageFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var normalized = fileName.Trim();
        if (Path.IsPathRooted(normalized) || IsRooted(normalized))
        {
            return null;
        }

        if (normalized.Contains('/') || normalized.Contains('\\') ||
            normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        if (!Extensions.Contains(Path.GetExtension(normalized)))
        {
            return null;
        }

        return string.Equals(Path.GetFileName(normalized), normalized, StringComparison.Ordinal)
            ? normalized
            : null;
    }

    public static EntityIconAssignmentDto? NormalizeStoredAssignment(
        EntityIconAssignmentDto? assignment)
    {
        if (assignment is null || !TryNormalizeShape(assignment.Shape, out var shape))
        {
            return null;
        }

        var color = IsColor(assignment.Color) ? assignment.Color!.Trim().ToLowerInvariant() : null;
        var imagePath = NormalizeImageFileName(assignment.ImageRelativePath);
        if (shape == DefaultShape && color is null && imagePath is null)
        {
            return null;
        }

        return new EntityIconAssignmentDto(shape, color, imagePath);
    }

    private static bool TryNormalizeShape(string? shape, out string normalized)
    {
        normalized = string.IsNullOrWhiteSpace(shape)
            ? DefaultShape
            : shape.Trim().ToLowerInvariant();
        return Shapes.Contains(normalized);
    }

    private static bool IsColor(string? color)
    {
        if (color is null || color.Length != 7 || color[0] != '#')
        {
            return false;
        }

        for (var index = 1; index < color.Length; index++)
        {
            if (!Uri.IsHexDigit(color[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsRooted(string value)
        => value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':';
}
