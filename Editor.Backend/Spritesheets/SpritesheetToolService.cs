using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Editor.Backend.Spritesheets;

/// <summary>
/// Backs the SpriteEditor tool window. All filesystem access, texture-key
/// resolution, PNG preview decoding, and validation live here; commands only
/// validate input and serialize DTOs. Sheets are authored under the project's
/// Spritesheets assets folder as engine-owned <c>.sprsheet</c> files and are
/// never applied to the live scene: sprites pick them up through
/// <c>SpriteComponent.SpriteSheetPath</c>.
/// </summary>
public sealed class SpritesheetToolService
{
    private static readonly string[] TextureExtensions = { ".png", ".jpg", ".jpeg", ".tga", ".bmp" };

    private readonly Editor.Backend.Scenes.EditorSceneSession _session;

    public SpritesheetToolService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>Lists every <c>.sprsheet</c> under the project's Spritesheets folder.</summary>
    public SpritesheetListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var sheetsRootPath = _session.RequireSpritesheetsRootPath();
        var entries = new List<SpritesheetSummaryDto>();

        if (Directory.Exists(sheetsRootPath) && new DirectoryInfo(sheetsRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(sheetsRootPath, "*.sprsheet", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                {
                    continue;
                }

                entries.Add(ToSummary(rootPath, file));
            }
        }

        return new SpritesheetListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.sprsheet</c> plus texture preview info.</summary>
    public SpritesheetDetailDto Get(string relativePath)
    {
        var fullPath = ResolveSheetFile(relativePath, mustExist: true);
        var sheet = SpritesheetSerializer.Load(fullPath);
        var (width, height, dataUrl, issue) = ReadTexturePreview(sheet.TexturePath);
        var (columns, rows) = Spritesheet.ComputeGrid(
            sheet.CellWidth, sheet.CellHeight, sheet.Spacing, sheet.Margin, width, height);

        return new SpritesheetDetailDto(
            relativePath.Replace('\\', '/'),
            sheet.Name,
            sheet.TexturePath,
            sheet.CellWidth,
            sheet.CellHeight,
            sheet.Spacing,
            sheet.Margin,
            sheet.Slices.Select(slice => new SpritesheetSliceEntryDto(slice.Name, slice.Index)).ToList(),
            width,
            height,
            columns,
            rows,
            columns * rows,
            dataUrl,
            issue);
    }

    /// <summary>
    /// Resolves one texture asset key to its source file under the project's
    /// Textures folder and returns PNG preview info. Non-PNG sources report an
    /// issue instead of a data URL: Alpha preview is PNG-only.
    /// </summary>
    public SpritesheetTextureDto PreviewTexture(string texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath))
        {
            throw new ArgumentException("A texture asset key is required.", nameof(texturePath));
        }

        var (width, height, dataUrl, issue) = ReadTexturePreview(texturePath!);
        return new SpritesheetTextureDto(
            texturePath.Replace('\\', '/').Trim(),
            width,
            height,
            dataUrl,
            issue);
    }

    /// <summary>Lists texture asset keys the project's Textures folder provides.</summary>
    public SpritesheetTextureKeysDto ListTextures()
    {
        var rootPath = _session.RequireProjectRootPath();
        var texturesRootPath = Path.Combine(_session.RequireAssetsRootPath(), "Textures");
        var keys = new List<string>();

        if (Directory.Exists(texturesRootPath) && new DirectoryInfo(texturesRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.GetFiles(texturesRootPath, "*.*", SearchOption.AllDirectories))
            {
                var extension = Path.GetExtension(fullPath).ToLowerInvariant();
                if (!TextureExtensions.Contains(extension))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(texturesRootPath, fullPath);
                keys.Add(AssetManager.StripExtension(relative).Replace('\\', '/'));
            }
        }

        keys.Sort(StringComparer.OrdinalIgnoreCase);
        return new SpritesheetTextureKeysDto(rootPath, keys);
    }

    /// <summary>
    /// Lists spritesheet asset keys relative to the project's Spritesheets
    /// folder (extensionless) — the form <c>SpriteSheetPath</c> fields expect.
    /// </summary>
    public SpritesheetKeysDto ListSheetKeys()
    {
        var rootPath = _session.RequireProjectRootPath();
        var sheetsRootPath = _session.RequireSpritesheetsRootPath();
        var keys = new List<string>();

        if (Directory.Exists(sheetsRootPath) && new DirectoryInfo(sheetsRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.GetFiles(sheetsRootPath, "*.sprsheet", SearchOption.AllDirectories))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                {
                    continue;
                }

                var relative = Path.GetRelativePath(sheetsRootPath, fullPath);
                var cleanKey = relative[..^".sprsheet".Length].Replace('\\', '/');
                if (cleanKey.Length > 0)
                {
                    keys.Add(cleanKey);
                }
            }
        }

        keys.Sort(StringComparer.OrdinalIgnoreCase);
        return new SpritesheetKeysDto(rootPath, keys);
    }

    /// <summary>
    /// Writes one <c>.sprsheet</c>. With no <paramref name="relativePath"/> the
    /// file is created under SpritesheetsPath from the sanitized sheet name with
    /// a numeric collision suffix; with a path, the existing file is overwritten.
    /// Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveSheetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sheet = new Spritesheet
        {
            Name = RequireName(request.Name),
            TexturePath = RequireTexturePath(request.TexturePath),
            CellWidth = RequirePositive(request.CellWidth, nameof(request.CellWidth)),
            CellHeight = RequirePositive(request.CellHeight, nameof(request.CellHeight)),
            Spacing = RequireNonNegative(request.Spacing, nameof(request.Spacing)),
            Margin = RequireNonNegative(request.Margin, nameof(request.Margin)),
        };

        foreach (var slice in request.Slices ?? new List<SaveSliceRequest>())
        {
            var name = slice.Name?.Trim()
                ?? throw new ArgumentException("Every slice needs a name.", nameof(request));
            if (name.Length == 0)
            {
                throw new ArgumentException("Every slice needs a name.", nameof(request));
            }

            if (slice.Index < 0)
            {
                throw new ArgumentException($"Slice '{name}' has a negative cell index.", nameof(request));
            }

            sheet.Slices.Add(new SpritesheetSlice { Name = name, Index = slice.Index });
        }

        var fullPath = request.RelativePath is null
            ? ResolveNewSheetFile(SanitizeFileName(sheet.Name))
            : ResolveSheetFile(request.RelativePath, mustExist: true);

        SpritesheetSerializer.Save(sheet, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    private SpritesheetSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var sheet = SpritesheetSerializer.Load(file.FullName);
            return new SpritesheetSummaryDto(
                relativePath,
                sheet.Name,
                sheet.TexturePath,
                sheet.CellWidth,
                sheet.CellHeight,
                sheet.Spacing,
                sheet.Margin,
                null);
        }
        catch (Exception exception)
        {
            return new SpritesheetSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                string.Empty,
                0,
                0,
                0,
                0,
                exception.Message);
        }
    }

    /// <summary>
    /// Resolves a texture asset key to its source file under the project's
    /// Textures folder. Returns an empty path with an issue when no source file
    /// matches a supported texture extension.
    /// </summary>
    private (int Width, int Height, string DataUrl, string? Issue) ReadTexturePreview(string texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath))
        {
            return (0, 0, string.Empty, "missing");
        }

        var fullPath = ResolveTextureFile(texturePath);
        if (fullPath.Length == 0)
        {
            return (0, 0, string.Empty, "missing");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            return (0, 0, string.Empty, "missing");
        }

        var bytes = ReadFileSafely(fullPath);
        if (bytes is null)
        {
            return (0, 0, string.Empty, "missing");
        }

        if (!TryReadPngDimensions(bytes, out var width, out var height))
        {
            return (0, 0, string.Empty, "not-png");
        }

        return (width, height, PngDataUrlPrefix + Convert.ToBase64String(bytes), null);
    }

    private string ResolveTextureFile(string texturePath)
    {
        var texturesRootPath = Path.Combine(_session.RequireAssetsRootPath(), "Textures");
        var cleanKey = texturePath.Replace('\\', '/').Trim().TrimStart('/');
        foreach (var extension in TextureExtensions)
        {
            if (cleanKey.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                cleanKey = cleanKey[..^extension.Length];
            }
        }

        cleanKey = cleanKey.Replace('/', Path.DirectorySeparatorChar);
        foreach (var extension in TextureExtensions)
        {
            var candidate = Path.Combine(texturesRootPath, cleanKey + extension);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    private string ResolveSheetFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A spritesheet path is required.", nameof(relativePath));
        }

        var rootPath = _session.RequireProjectRootPath();
        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".sprsheet", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".sprsheet";
        }

        var root = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Spritesheet path '{relativePath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Spritesheet path '{relativePath}' is a reparse point.");
        }

        if (mustExist && !file.Exists)
        {
            throw new FileNotFoundException($"Spritesheet file not found: '{relativePath}'.", fullPath);
        }

        return fullPath;
    }

    private string ResolveNewSheetFile(string fileName)
    {
        var sheetsRootPath = _session.RequireSpritesheetsRootPath();
        Directory.CreateDirectory(sheetsRootPath);

        var candidate = Path.Combine(sheetsRootPath, $"{fileName}.sprsheet");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(sheetsRootPath, $"{fileName} ({index}).sprsheet");
            index++;
        }

        return candidate;
    }

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A spritesheet name is required.", nameof(name));
        }

        return name.Trim();
    }

    private static string RequireTexturePath(string? texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath))
        {
            throw new ArgumentException("A texture asset key is required.", nameof(texturePath));
        }

        return texturePath.Replace('\\', '/').Trim();
    }

    private static int RequirePositive(int value, string field)
    {
        if (value <= 0)
        {
            throw new ArgumentException($"'{field}' must be greater than zero.", field);
        }

        return value;
    }

    private static int RequireNonNegative(int value, string field)
    {
        if (value < 0)
        {
            throw new ArgumentException($"'{field}' must not be negative.", field);
        }

        return value;
    }

    private static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".sprsheet", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".sprsheet".Length].Trim();
        }

        return cleaned.Length == 0 ? "Spritesheet" : cleaned;
    }

    private static byte[]? ReadFileSafely(string fullPath)
    {
        try
        {
            return File.ReadAllBytes(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// PNG IHDR dimension check plus CSP-safe data URL construction; mirrors the
    /// tilemap picker's approach so the webview can render the byte source.
    /// </summary>
    private static bool TryReadPngDimensions(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        return bytes.Length >= 24 &&
               bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G' &&
               bytes[12] == (byte)'I' && bytes[13] == (byte)'H' && bytes[14] == (byte)'D' && bytes[15] == (byte)'R' &&
               (width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19]) >= 0 &&
               (height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23]) >= 0;
    }

    private const string PngDataUrlPrefix = "data:image/png;base64,";

    /// <summary>Command input for <c>spritesheet.save</c>.</summary>
    public sealed class SaveSheetRequest
    {
        public string? RelativePath { get; set; }
        public string? Name { get; set; }
        public string? TexturePath { get; set; }
        public int CellWidth { get; set; }
        public int CellHeight { get; set; }
        public int Spacing { get; set; }
        public int Margin { get; set; }
        public List<SaveSliceRequest>? Slices { get; set; }
    }

    public sealed class SaveSliceRequest
    {
        public string? Name { get; set; }
        public int Index { get; set; }
    }
}
