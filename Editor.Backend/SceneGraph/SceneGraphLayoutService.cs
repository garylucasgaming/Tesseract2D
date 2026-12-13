using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Editor.Backend.Scenes;

namespace Editor.Backend.SceneGraph;

/// <summary>
/// Phase 5: layout persistence for the Scene Graph tool. The sidecar file
/// (<c>&lt;scene name&gt;.scenegraph</c>, sitting next to the scene file) stores the
/// tool's canvas metadata — node positions, disclosure modes, per-GameObject
/// component-card expansions, and group/comment boxes — keyed by node id. Node ids already carry the stable identity the
/// plan asks for (<c>go:&lt;entityGuid&gt;</c>, <c>comp:&lt;entityGuid&gt;:&lt;Type&gt;#n</c>,
/// <c>system:/manager:&lt;FullName&gt;</c>), so entries survive entity edits for as
/// long as the underlying entity exists; anything else goes stale and is
/// dropped on load, never written back to the scene.
///
/// The sidecar is tool metadata, not scene data: <see cref="Set"/> writes only
/// this file and never touches the <c>.scene</c> file or the scene dirty state
/// (the command declares <c>MutatesScene: false</c>). The frontend persists it
/// through its own explicit Save Layout action only. JSON is the format — the
/// same choice the theme sidecar (<c>user-theme.state.json</c>) made, and unlike
/// the YAML scene serializer this is frontend-consumed data that never round
/// trips through the engine.
///
/// Path safety: the sidecar path is always derived server-side from the ACTIVE
/// scene (the request's scene path only has to match it), so a client cannot
/// aim the write at an arbitrary path — the resolved scene file must stay
/// inside the project root.
/// </summary>
public sealed class SceneGraphLayoutService
{
    private const string SidecarExtension = ".scenegraph";
    private const int SidecarVersion = 1;
    private const string ExpandedMode = "expanded";
    private const string SummaryMode = "summary";
    private const double MinGroupSize = 16;

    // Abuse limits, not features: a layout file is a few hundred entries for
    // even the largest stress scene, so these caps only exist so a runaway
    // frontend cannot write an unbounded file.
    private const int MaxNodeEntries = 4096;
    private const int MaxModeEntries = 4096;
    private const int MaxExpansionEntries = 4096;
    private const int MaxGroupCount = 256;
    private const int MaxKeyLength = 200;
    private const int MaxTitleLength = 120;

    private static readonly JsonSerializerOptions FileOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed record SidecarFile(
        int Version,
        IReadOnlyDictionary<string, SceneGraphLayoutPointDto>? Nodes,
        IReadOnlyDictionary<string, string>? Modes,
        IReadOnlyList<SceneGraphGroupBoxDto>? Groups,
        IReadOnlyDictionary<string, bool>? Expansions = null,
        IReadOnlyDictionary<string, bool>? GameObjectExpansions = null);

    private readonly EditorSceneSession _session;
    private readonly SceneGraphToolService _graph;

    public SceneGraphLayoutService(EditorSceneSession session, SceneGraphToolService graph)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(graph);
        _session = session;
        _graph = graph;
    }

    /// <summary>
    /// Reads the sidecar for the active scene. When <paramref name="requestedScenePath"/>
    /// is given it must match the active scene (a response that raced a scene
    /// switch is useless to the frontend). Missing or corrupt files return an
    /// empty layout — the canvas just starts from auto-layout, and the next
    /// save rewrites the file. Stale node ids are dropped here, silently.
    /// </summary>
    public SceneGraphLayoutDto Get(string? requestedScenePath)
    {
        var (scenePath, sidecarPath) = ResolveSidecarPath(requestedScenePath, requireExplicitScenePath: false);
        var nodes = new Dictionary<string, SceneGraphLayoutPointDto>(StringComparer.Ordinal);
        var modes = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = new List<SceneGraphGroupBoxDto>();
        var expansions = new Dictionary<string, bool>(StringComparer.Ordinal);
        var gameObjectExpansions = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (!File.Exists(sidecarPath))
        {
            return new SceneGraphLayoutDto(scenePath, false, nodes, modes, groups, expansions, gameObjectExpansions);
        }

        SidecarFile? file = null;
        try
        {
            file = JsonSerializer.Deserialize<SidecarFile>(File.ReadAllText(sidecarPath), FileOptions);
        }
        catch (Exception exception) when (
            exception is JsonException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            // Corrupt OR unreadable sidecar: tolerated as empty (the next save
            // rewrites it) — the contract above promises "missing or corrupt →
            // empty layout", so access errors must not crash the projection
            // either. The filter stays explicit: anything else (e.g. a bug in
            // the deserializer) still surfaces.
        }

        if (file is null || file.Version != SidecarVersion)
        {
            return new SceneGraphLayoutDto(scenePath, true, nodes, modes, groups, expansions, gameObjectExpansions);
        }

        var liveIds = LiveNodeIds();
        if (file.Nodes is not null)
        {
            foreach (var pair in file.Nodes)
            {
                if (nodes.Count >= MaxNodeEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || !IsValidPoint(pair.Value))
                {
                    continue; // stale or malformed entry — dropped silently
                }

                nodes[pair.Key] = pair.Value;
            }
        }

        if (file.Modes is not null)
        {
            foreach (var pair in file.Modes)
            {
                if (modes.Count >= MaxModeEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || (pair.Value != SummaryMode && pair.Value != ExpandedMode))
                {
                    continue;
                }

                modes[pair.Key] = pair.Value;
            }
        }

        if (file.Groups is not null)
        {
            foreach (var group in file.Groups)
            {
                if (groups.Count >= MaxGroupCount) break;
                if (IsValidGroup(group))
                {
                    groups.Add(group);
                }
            }
        }

        if (file.Expansions is not null)
        {
            foreach (var pair in file.Expansions)
            {
                if (expansions.Count >= MaxExpansionEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || !pair.Value)
                {
                    continue; // stale, malformed, or the collapsed default — dropped
                }

                expansions[pair.Key] = true;
            }
        }

        // Child-branch disclosure: same validation shape as the component
        // expansion map, keyed by the GameObject's own node id. Only "expanded"
        // entries survive — absent means children collapsed (the default).
        if (file.GameObjectExpansions is not null)
        {
            foreach (var pair in file.GameObjectExpansions)
            {
                if (gameObjectExpansions.Count >= MaxExpansionEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || !pair.Value)
                {
                    continue;
                }

                gameObjectExpansions[pair.Key] = true;
            }
        }

        return new SceneGraphLayoutDto(scenePath, true, nodes, modes, groups, expansions, gameObjectExpansions);
    }

    /// <summary>
    /// Writes the sidecar for the active scene. The request's scene path is
    /// REQUIRED (an empty one means the caller lost the scene identity — it
    /// must never silently write whichever scene happens to be active now) and
    /// must match it. Entries for node ids outside the live projection are
    /// dropped, so stale GUIDs are never written back; group boxes are canvas
    /// metadata with no node references and persist as-is (within limits).
    /// </summary>
    public SceneGraphLayoutDto Set(SceneGraphLayoutSetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (scenePath, sidecarPath) = ResolveSidecarPath(request.ScenePath, requireExplicitScenePath: true);

        var liveIds = LiveNodeIds();
        var nodes = new Dictionary<string, SceneGraphLayoutPointDto>(StringComparer.Ordinal);
        if (request.Nodes is not null)
        {
            foreach (var pair in request.Nodes)
            {
                if (nodes.Count >= MaxNodeEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || !IsValidPoint(pair.Value))
                {
                    continue;
                }

                nodes[pair.Key] = pair.Value;
            }
        }

        var modes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (request.Modes is not null)
        {
            foreach (var pair in request.Modes)
            {
                if (modes.Count >= MaxModeEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || (pair.Value != SummaryMode && pair.Value != ExpandedMode))
                {
                    continue;
                }

                modes[pair.Key] = pair.Value;
            }
        }

        // Only non-default disclosure modes are persisted: "collapsed" is what
        // every card starts as, so storing it would just grow the file. The
        // same rule drives the component-expansion map: only "expanded"
        // GameObjects are written; absent = collapsed.
        var expansions = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (request.Expansions is not null)
        {
            foreach (var pair in request.Expansions)
            {
                if (expansions.Count >= MaxExpansionEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || !pair.Value)
                {
                    continue;
                }

                expansions[pair.Key] = true;
            }
        }

        // Child-branch disclosure: same non-default rule as component
        // expansions — only expanded GameObjects are written; absent =
        // children collapsed (the load default).
        var gameObjectExpansions = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (request.GameObjectExpansions is not null)
        {
            foreach (var pair in request.GameObjectExpansions)
            {
                if (gameObjectExpansions.Count >= MaxExpansionEntries) break;
                if (pair.Key.Length == 0
                    || pair.Key.Length > MaxKeyLength
                    || !liveIds.Contains(pair.Key)
                    || !pair.Value)
                {
                    continue;
                }

                gameObjectExpansions[pair.Key] = true;
            }
        }

        var groups = (request.Groups ?? Array.Empty<SceneGraphGroupBoxDto>())
            .Where(IsValidGroup)
            .Take(MaxGroupCount)
            .ToList();

        var file = new SidecarFile(SidecarVersion, nodes, modes, groups, expansions, gameObjectExpansions);
        File.WriteAllText(sidecarPath, JsonSerializer.Serialize(file, FileOptions));
        return new SceneGraphLayoutDto(scenePath, true, nodes, modes, groups, expansions, gameObjectExpansions);
    }

    /// <summary>
    /// Resolves the sidecar path from the ACTIVE scene only. The scene path is
    /// project-relative by construction (the session stores it that way), but
    /// the containment check is kept explicit: a resolved scene file outside
    /// the project root refuses to yield a sidecar path at all.
    /// </summary>
    private (string ScenePath, string SidecarPath) ResolveSidecarPath(
        string? requestedScenePath,
        bool requireExplicitScenePath)
    {
        if (!_session.HasActiveScene)
        {
            throw new InvalidOperationException(
                "[SceneGraph] No active scene — the layout sidecar needs one.");
        }

        var scenePath = SceneCatalog.NormalizePath(_session.ActiveScenePath!);
        if (requireExplicitScenePath && string.IsNullOrWhiteSpace(requestedScenePath))
        {
            throw new ArgumentException(
                "[SceneGraph] A scene path is required for a layout save — a save without scene identity must not write the active scene's sidecar blindly.");
        }

        if (!string.IsNullOrWhiteSpace(requestedScenePath))
        {
            var normalized = SceneCatalog.NormalizePath(requestedScenePath);
            if (!string.Equals(normalized, scenePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"[SceneGraph] Layout scene path '{requestedScenePath}' does not match the active scene '{scenePath}'.");
            }
        }

        var rootPath = _session.RequireProjectRootPath();
        var fullScenePath = Path.GetFullPath(
            Path.Combine(rootPath, scenePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(rootPath) + Path.DirectorySeparatorChar;
        if (!fullScenePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "[SceneGraph] The active scene path escapes the project root — refusing to resolve a layout sidecar for it.");
        }

        return (scenePath, Path.ChangeExtension(fullScenePath, SidecarExtension));
    }

    /// <summary>
    /// The node ids of the current projection — the only keys a sidecar entry
    /// may use. Rebuilt per call: the projection is already rebuilt per command
    /// everywhere else in this tool, and an explicit save/load is not a hot path.
    /// </summary>
    private HashSet<string> LiveNodeIds()
        => _graph.List().Nodes
            .Select(node => node.Id)
            .ToHashSet(StringComparer.Ordinal);

    private static bool IsValidPoint(SceneGraphLayoutPointDto? point)
        => point is not null
            && IsFinite(point.X)
            && IsFinite(point.Y);

    private static bool IsValidGroup(SceneGraphGroupBoxDto? group)
        => group is not null
            && !string.IsNullOrWhiteSpace(group.Id)
            && group.Id.Length <= MaxKeyLength
            && (group.Title?.Length ?? 0) <= MaxTitleLength
            && IsFinite(group.X)
            && IsFinite(group.Y)
            && IsFinite(group.Width)
            && IsFinite(group.Height)
            && group.Width >= MinGroupSize
            && group.Height >= MinGroupSize;

    private static bool IsFinite(double value)
        => !double.IsNaN(value) && !double.IsInfinity(value);
}
