using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Editor.Backend.Timelines;

/// <summary>
/// Backs the TimelineEditor tool window. All filesystem access, key validation,
/// and normalization live here; commands only validate input and serialize
/// DTOs. Timelines are authored under the project's Timelines assets folder as
/// engine-owned <c>.timeline</c> files (named event chains with waits) and are
/// never applied to the live scene: components pick them up through
/// <c>[Timeline]</c>-widget asset fields.
/// </summary>
public sealed class TimelineToolService
{
    private readonly Editor.Backend.Scenes.EditorSceneSession _session;

    public TimelineToolService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>Lists every <c>.timeline</c> under the project's Timelines folder.</summary>
    public TimelineListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var timelinesRootPath = _session.RequireTimelinesRootPath();
        var entries = new List<TimelineSummaryDto>();

        if (Directory.Exists(timelinesRootPath) && new DirectoryInfo(timelinesRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(timelinesRootPath, "*.timeline", SearchOption.AllDirectories)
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

        return new TimelineListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.timeline</c> with its resolved chains.</summary>
    public TimelineDetailDto Get(string relativePath)
    {
        var fullPath = ResolveTimelineFile(relativePath, mustExist: true);
        var timeline = TimelineSerializer.Load(fullPath);

        return new TimelineDetailDto(
            relativePath.Replace('\\', '/'),
            timeline.Name,
            timeline.Chains.Select(chain => new TimelineChainEntryDto(
                chain.Name,
                chain.Actions.Select(ToActionEntry).ToList())).ToList());
    }

    /// <summary>
    /// Writes one <c>.timeline</c>. With no <paramref name="request.RelativePath"/>
    /// the file is created under TimelinesPath from the sanitized timeline name
    /// with a numeric collision suffix; with a path, the existing file is
    /// overwritten. Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveTimelineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var timeline = new Timeline
        {
            Name = RequireName(request.Name),
        };

        var chains = request.Chains ?? new List<SaveTimelineChainRequest>();
        var seenChains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var requestChain in chains)
        {
            var chainName = RequireName(requestChain.Name, nameof(requestChain.Name));
            if (!seenChains.Add(chainName))
            {
                throw new ArgumentException(
                    $"Duplicate chain name '{chainName}': chain names must be unique within a timeline.",
                    nameof(request));
            }

            var chain = new TimelineChain { Name = chainName };
            foreach (var requestAction in requestChain.Actions ?? new List<SaveTimelineActionRequest>())
            {
                chain.Actions.Add(RequireAction(requestAction));
            }

            timeline.Chains.Add(chain);
        }

        var fullPath = request.RelativePath is null
            ? ResolveNewTimelineFile(SanitizeFileName(timeline.Name))
            : ResolveTimelineFile(request.RelativePath, mustExist: true);

        TimelineSerializer.Save(timeline, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    private static TimelineActionEntryDto ToActionEntry(TimelineAction action)
        => action.Kind switch
        {
            TimelineActionKind.Wait => new TimelineActionEntryDto(
                "wait",
                action.Seconds,
                string.Empty,
                string.Empty,
                string.Empty),
            TimelineActionKind.Event => new TimelineActionEntryDto(
                "event",
                action.Seconds,
                action.TargetGameObjectId.ToString(),
                action.TargetComponentTypeName,
                action.MethodName),
            // Unimplemented type token: report the raw token so the editor can
            // round-trip actions it cannot author yet.
            _ => new TimelineActionEntryDto(
                action.RawType,
                action.Seconds,
                action.TargetGameObjectId.ToString(),
                action.TargetComponentTypeName,
                action.MethodName),
        };

    private static TimelineAction RequireAction(SaveTimelineActionRequest? request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var type = request.Type?.Trim();
        if (string.Equals(type, "wait", StringComparison.OrdinalIgnoreCase))
        {
            return new TimelineAction
            {
                Kind = TimelineActionKind.Wait,
                Seconds = RequireSeconds(request.Seconds),
            };
        }

        if (string.Equals(type, "event", StringComparison.OrdinalIgnoreCase))
        {
            return new TimelineAction
            {
                Kind = TimelineActionKind.Event,
                TargetGameObjectId = RequireTargetId(request.TargetGameObjectId),
                TargetComponentTypeName = request.TargetComponentTypeName?.Trim() ?? string.Empty,
                MethodName = request.MethodName?.Trim() ?? string.Empty,
            };
        }

        // Any other non-empty token is preserved as an unimplemented action:
        // the payload is opaque passthrough, so future types round-trip
        // without this build having to understand their semantics.
        if (string.IsNullOrEmpty(type))
        {
            throw new ArgumentException(
                $"'{nameof(request.Type)}' must be 'wait', 'event', or a non-empty type token.",
                nameof(request));
        }

        return new TimelineAction
        {
            Kind = TimelineActionKind.Unknown,
            RawType = type,
            Seconds = float.IsNaN(request.Seconds) || float.IsInfinity(request.Seconds)
                ? 0f
                : Math.Max(0f, request.Seconds),
            TargetGameObjectId = Guid.TryParse(request.TargetGameObjectId, out var rawTargetId)
                ? rawTargetId
                : Guid.Empty,
            TargetComponentTypeName = request.TargetComponentTypeName?.Trim() ?? string.Empty,
            MethodName = request.MethodName?.Trim() ?? string.Empty,
        };
    }

    private static float RequireSeconds(float seconds)
    {
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0f)
        {
            throw new ArgumentException("A wait duration must be a finite, non-negative number of seconds.");
        }

        return seconds;
    }

    private static Guid RequireTargetId(string? targetGameObjectId)
    {
        if (string.IsNullOrWhiteSpace(targetGameObjectId) ||
            !Guid.TryParse(targetGameObjectId, out var id))
        {
            throw new ArgumentException(
                "An event action needs a valid target GameObject id (a Guid).");
        }

        return id;
    }

    private TimelineSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var timeline = TimelineSerializer.Load(file.FullName);
            return new TimelineSummaryDto(
                relativePath,
                timeline.Name,
                timeline.Chains.Count,
                timeline.Chains.Sum(chain => chain.Actions.Count),
                null);
        }
        catch (Exception exception)
        {
            return new TimelineSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                0,
                0,
                exception.Message);
        }
    }

    private string ResolveTimelineFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A timeline path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".timeline", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".timeline";
        }

        // Two path dialects reach this service: project-relative paths from
        // timeline.list ("Assets/Timelines/foo.timeline"), and Timelines-folder
        // asset keys from the inspector's [Timeline] field ("cinematics/intro")
        // — the same form Engine's Timeline.ResolvePath accepts. Try the
        // project root first, then the Timelines root, and only reject when
        // neither exists.
        var projectCandidate = CandidateUnder(_session.RequireProjectRootPath(), normalized, relativePath);
        if (File.Exists(projectCandidate))
        {
            return projectCandidate;
        }

        var timelinesCandidate = CandidateUnder(_session.RequireTimelinesRootPath(), normalized, relativePath);
        if (File.Exists(timelinesCandidate))
        {
            return timelinesCandidate;
        }

        if (!mustExist)
        {
            return projectCandidate;
        }

        throw new FileNotFoundException($"Timeline file not found: '{relativePath}'.", projectCandidate);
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
            throw new InvalidOperationException($"Timeline path '{originalPath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Timeline path '{originalPath}' is a reparse point.");
        }

        return fullPath;
    }

    private string ResolveNewTimelineFile(string fileName)
    {
        var timelinesRootPath = _session.RequireTimelinesRootPath();
        Directory.CreateDirectory(timelinesRootPath);

        var candidate = Path.Combine(timelinesRootPath, $"{fileName}.timeline");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(timelinesRootPath, $"{fileName} ({index}).timeline");
            index++;
        }

        return candidate;
    }

    private static string RequireName(string? name, string field = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException($"A {field} is required.", field);
        }

        return name.Trim();
    }

    private static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".timeline", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".timeline".Length].Trim();
        }

        return cleaned.Length == 0 ? "Timeline" : cleaned;
    }
}

/// <summary>Result of <c>timeline.list</c>.</summary>
public sealed record TimelineListDto(string RootPath, IReadOnlyList<TimelineSummaryDto> Timelines);

public sealed record TimelineSummaryDto(
    string RelativePath,
    string Name,
    int ChainCount,
    int ActionCount,
    string? Issue);

/// <summary>Result of <c>timeline.get</c>.</summary>
public sealed record TimelineDetailDto(
    string RelativePath,
    string Name,
    IReadOnlyList<TimelineChainEntryDto> Chains);

public sealed record TimelineChainEntryDto(string Name, IReadOnlyList<TimelineActionEntryDto> Actions);

public sealed record TimelineActionEntryDto(
    string Type,
    float Seconds,
    string TargetGameObjectId,
    string TargetComponentTypeName,
    string MethodName);

/// <summary>Command input for <c>timeline.save</c>.</summary>
public sealed class SaveTimelineRequest
{
    public string? RelativePath { get; set; }
    public string? Name { get; set; }
    public List<SaveTimelineChainRequest>? Chains { get; set; }
}

public sealed class SaveTimelineChainRequest
{
    public string? Name { get; set; }
    public List<SaveTimelineActionRequest>? Actions { get; set; }
}

public sealed class SaveTimelineActionRequest
{
    /// <summary>"wait" or "event".</summary>
    public string? Type { get; set; }

    /// <summary>Wait duration in seconds; Event actions ignore it.</summary>
    public float Seconds { get; set; }

    /// <summary>Target scene GameObject id as a Guid string; Wait actions ignore it.</summary>
    public string? TargetGameObjectId { get; set; }
    public string? TargetComponentTypeName { get; set; }
    public string? MethodName { get; set; }
}
