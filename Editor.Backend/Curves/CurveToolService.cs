using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Editor.Backend.Curves;

/// <summary>
/// Backs the CurveEditor tool window. All filesystem access, key validation,
/// and normalization live here; commands only validate input and serialize
/// DTOs. Curves are authored under the project's Curves assets folder as
/// engine-owned <c>.curve</c> files (one curve per file) and are never applied
/// to the live scene: components pick them up through <c>[Curve]</c>-widget
/// asset fields.
/// </summary>
public sealed class CurveToolService
{
    private readonly Editor.Backend.Scenes.EditorSceneSession _session;

    public CurveToolService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>Lists every <c>.curve</c> under the project's Curves folder.</summary>
    public CurveListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var curvesRootPath = _session.RequireCurvesRootPath();
        var entries = new List<CurveSummaryDto>();

        if (Directory.Exists(curvesRootPath) && new DirectoryInfo(curvesRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(curvesRootPath, "*.curve", SearchOption.AllDirectories)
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

        return new CurveListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.curve</c> with its resolved keyframes.</summary>
    public CurveDetailDto Get(string relativePath)
    {
        var fullPath = ResolveCurveFile(relativePath, mustExist: true);
        var curve = CurveSerializer.Load(fullPath);

        return new CurveDetailDto(
            relativePath.Replace('\\', '/'),
            curve.Name,
            curve.DefaultMode.ToString(),
            curve.Keyframes.Select(key => new CurveKeyEntryDto(
                key.Time,
                key.Value,
                key.Interpolation.ToString())).ToList());
    }

    /// <summary>
    /// Writes one <c>.curve</c>. With no <paramref name="request.RelativePath"/>
    /// the file is created under CurvesPath from the sanitized curve name with a
    /// numeric collision suffix; with a path, the existing file is overwritten.
    /// Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveCurveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var curve = new Curve
        {
            Name = RequireName(request.Name),
            DefaultMode = RequireMode(request.DefaultMode, nameof(request.DefaultMode)),
        };

        var keys = request.Keys ?? new List<SaveCurveKeyRequest>();
        if (keys.Count == 0)
        {
            throw new ArgumentException("A curve needs at least one keyframe.", nameof(request));
        }

        for (var i = 0; i < keys.Count; i++)
        {
            var requestKey = keys[i];
            if (float.IsNaN(requestKey.Time) || float.IsInfinity(requestKey.Time))
            {
                throw new ArgumentException($"Keyframe {i} has a non-finite time.", nameof(request));
            }

            if (float.IsNaN(requestKey.Value) || float.IsInfinity(requestKey.Value))
            {
                throw new ArgumentException($"Keyframe {i} has a non-finite value.", nameof(request));
            }

            curve.Keyframes.Add(new CurveKeyframe
            {
                Time = requestKey.Time,
                Value = requestKey.Value,
                Interpolation = string.IsNullOrWhiteSpace(requestKey.Interpolation)
                    ? curve.DefaultMode
                    : RequireMode(requestKey.Interpolation, nameof(requestKey.Interpolation)),
            });
        }

        curve.Normalize();

        var fullPath = request.RelativePath is null
            ? ResolveNewCurveFile(SanitizeFileName(curve.Name))
            : ResolveCurveFile(request.RelativePath, mustExist: true);

        CurveSerializer.Save(curve, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    private CurveSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var curve = CurveSerializer.Load(file.FullName);
            return new CurveSummaryDto(
                relativePath,
                curve.Name,
                curve.DefaultMode.ToString(),
                curve.Keyframes.Count,
                null);
        }
        catch (Exception exception)
        {
            return new CurveSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                string.Empty,
                0,
                exception.Message);
        }
    }

    private string ResolveCurveFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A curve path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".curve", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".curve";
        }

        // Two path dialects reach this service: project-relative paths from
        // curve.list ("Assets/Curves/foo.curve"), and Curves-folder asset keys
        // from the inspector's [Curve] field ("combat/damage-falloff") — the
        // same form Engine's Curve.ResolvePath accepts. Try the project root
        // first, then the Curves root, and only reject when neither exists.
        var projectCandidate = CandidateUnder(_session.RequireProjectRootPath(), normalized, relativePath);
        if (File.Exists(projectCandidate))
        {
            return projectCandidate;
        }

        var curvesCandidate = CandidateUnder(_session.RequireCurvesRootPath(), normalized, relativePath);
        if (File.Exists(curvesCandidate))
        {
            return curvesCandidate;
        }

        if (!mustExist)
        {
            return projectCandidate;
        }

        throw new FileNotFoundException($"Curve file not found: '{relativePath}'.", projectCandidate);
    }

    /// <summary>
    /// Resolves <paramref name="normalized"/> under <paramref name="rootPath"/>,
    /// rejecting paths that escape the root or are reparse points.
    /// </summary>
    private static string CandidateUnder(string rootPath, string normalized, string originalPath)
    {
        var root = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Curve path '{originalPath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Curve path '{originalPath}' is a reparse point.");
        }

        return fullPath;
    }

    private string ResolveNewCurveFile(string fileName)
    {
        var curvesRootPath = _session.RequireCurvesRootPath();
        Directory.CreateDirectory(curvesRootPath);

        var candidate = Path.Combine(curvesRootPath, $"{fileName}.curve");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(curvesRootPath, $"{fileName} ({index}).curve");
            index++;
        }

        return candidate;
    }

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A curve name is required.", nameof(name));
        }

        return name.Trim();
    }

    private static CurveInterpolationMode RequireMode(string? mode, string field)
    {
        if (string.IsNullOrWhiteSpace(mode) ||
            !Enum.TryParse<CurveInterpolationMode>(mode.Trim(), ignoreCase: true, out var parsed))
        {
            throw new ArgumentException(
                $"'{field}' must be one of: {string.Join(", ", Enum.GetNames<CurveInterpolationMode>())}.",
                field);
        }

        return parsed;
    }

    private static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".curve", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".curve".Length].Trim();
        }

        return cleaned.Length == 0 ? "Curve" : cleaned;
    }
}

/// <summary>Result of <c>curve.list</c>.</summary>
public sealed record CurveListDto(string RootPath, IReadOnlyList<CurveSummaryDto> Curves);

public sealed record CurveSummaryDto(
    string RelativePath,
    string Name,
    string DefaultMode,
    int KeyCount,
    string? Issue);

/// <summary>Result of <c>curve.get</c>.</summary>
public sealed record CurveDetailDto(
    string RelativePath,
    string Name,
    string DefaultMode,
    IReadOnlyList<CurveKeyEntryDto> Keys);

public sealed record CurveKeyEntryDto(float Time, float Value, string Interpolation);

/// <summary>Command input for <c>curve.save</c>.</summary>
public sealed class SaveCurveRequest
{
    public string? RelativePath { get; set; }
    public string? Name { get; set; }
    public string? DefaultMode { get; set; }
    public List<SaveCurveKeyRequest>? Keys { get; set; }
}

public sealed class SaveCurveKeyRequest
{
    public float Time { get; set; }
    public float Value { get; set; }

    /// <summary>Empty means "use the curve's default mode".</summary>
    public string? Interpolation { get; set; }
}
