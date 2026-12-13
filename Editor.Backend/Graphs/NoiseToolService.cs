using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Editor.Backend.Graphs;

/// <summary>
/// Backs the noise editor tool's asset side, mirroring
/// <see cref="GraphToolService"/>: a <c>.noise</c> asset is a serialized node
/// graph in the shared graph DTO shape, so document building, DTOs, and
/// validation are reused; the differences are the project's Noises assets
/// folder, the <c>.noise</c> extension, and the single-root-output sampler
/// contract that <see cref="NoiseGraphSerializer"/> enforces on save/load.
/// Nothing touches the live scene — noise samplers are consumed at runtime
/// through asset keys. Preview rasterization lives in
/// <see cref="NoisePreviewRenderer"/>.
/// </summary>
public sealed class NoiseToolService
{
    private readonly Editor.Backend.Scenes.EditorSceneSession _session;
    private readonly GraphToolService _graphs;

    public NoiseToolService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _graphs = new GraphToolService(session);
    }

    /// <summary>Lists every <c>.noise</c> under the project's Noises folder.</summary>
    public GraphListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var noisesRootPath = _session.RequireNoisesRootPath();
        var entries = new List<GraphSummaryDto>();

        if (Directory.Exists(noisesRootPath) && new DirectoryInfo(noisesRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(noisesRootPath, "*.noise", SearchOption.AllDirectories)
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

        return new GraphListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.noise</c> as a full editing document.</summary>
    public GraphDocumentDto Get(string relativePath)
    {
        var fullPath = ResolveNoiseFile(relativePath, mustExist: true);
        var graph = NoiseGraphSerializer.Load(fullPath);
        return _graphs.ToDocument(relativePath, graph);
    }

    /// <summary>
    /// Opens one project-relative <c>.noise</c> for editing: the full document
    /// plus its current validation issues (including the root-output contract),
    /// so the editor can render inline feedback in the same round trip.
    /// </summary>
    public GraphOpenDto Open(string relativePath)
    {
        var fullPath = ResolveNoiseFile(relativePath, mustExist: true);
        var graph = NoiseGraphSerializer.Load(fullPath);
        return new GraphOpenDto(_graphs.ToDocument(relativePath, graph), Validate(graph).Issues);
    }

    /// <summary>
    /// Writes one <c>.noise</c> asset through <see cref="NoiseGraphSerializer"/>,
    /// which enforces the .noise extension and exactly one root output node
    /// (the sampler). With no <paramref name="request.RelativePath"/> the file
    /// is created under the Noises folder from the sanitized name with a
    /// numeric collision suffix; with a path, the existing file is overwritten.
    /// Returns the saved project-relative path.
    /// </summary>
    public string Save(SaveGraphRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var graph = _graphs.BuildGraph(request);

        var fullPath = request.RelativePath is null
            ? ResolveNewNoiseFile(GraphToolService.SanitizeFileName(graph.Name))
            : ResolveNoiseFile(request.RelativePath, mustExist: true);

        NoiseGraphSerializer.Save(graph, fullPath);
        return Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
    }

    /// <summary>
    /// Validates one project-relative <c>.noise</c>: the shared graph
    /// validation plus the root-output contract, reported as issues instead of
    /// thrown so the editor can list them inline.
    /// </summary>
    public GraphValidateDto Validate(string relativePath)
    {
        var fullPath = ResolveNoiseFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        return Validate(graph);
    }

    private GraphValidateDto Validate(NodeGraph graph)
    {
        var issues = new List<GraphIssueDto>(_graphs.ValidateGraph(graph).Issues);
        try
        {
            NoiseGraph.ValidateRootOutput(graph, graph.Name);
        }
        catch (InvalidOperationException exception)
        {
            issues.Add(new GraphIssueDto("error", "rootOutput", exception.Message, null, null));
        }

        return new GraphValidateDto(issues);
    }

    /// <summary>
    /// Rasterizes one preview PNG (see <see cref="NoisePreviewRenderer"/>) and
    /// returns it as a data URL the React preview panel can display directly.
    /// The preview is driven either by a saved <c>.noise</c> path or by the
    /// inline editing document, so the panel can re-preview unsaved edits.
    /// Curve references resolve through the host engine context, exactly as
    /// they do at runtime.
    /// </summary>
    /// <remarks>
    /// An invalid graph (broken root-output contract, broken curve reference,
    /// unevaluable node) is a normal mid-editing state — the panel just dropped
    /// a node it has not wired yet — so failures come back as
    /// <see cref="NoisePreviewDto.Error"/> instead of a thrown exception. A
    /// thrown command failure would also emit <c>CommandFailed</c>, pushing an
    /// event broadcast through the bridge on every failed re-preview; see
    /// docs/10-known-issues.md for why that surface must stay quiet.
    /// </remarks>
    public NoisePreviewDto Preview(NoisePreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Graph is null && string.IsNullOrWhiteSpace(request.Path))
        {
            throw new ArgumentException("Preview needs a .noise path or an inline graph document.", nameof(request));
        }

        NodeGraph graph;
        string? relativePath = null;
        try
        {
            if (request.Graph is not null)
            {
                graph = _graphs.BuildGraph(request.Graph);
                NoiseGraph.ValidateRootOutput(graph, string.IsNullOrWhiteSpace(graph.Name) ? "preview" : graph.Name);
            }
            else
            {
                var fullPath = ResolveNoiseFile(request.Path!, mustExist: true);
                graph = NoiseGraphSerializer.Load(fullPath);
                relativePath = Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or FileNotFoundException)
        {
            return UnableToPreview(exception.Message);
        }

        var parameters = request.FromRequest();
        try
        {
            var raster = NoisePreviewRenderer.Render(graph, parameters, _session.RequireEngineContext());
            return new NoisePreviewDto(
            "data:image/png;base64," + Convert.ToBase64String(raster.PngBytes),
            raster.Width,
            raster.Height,
            raster.Mode,
            parameters.Span,
            parameters.Z,
            parameters.ZMin,
            parameters.ZMax,
            parameters.Slices,
            parameters.FogAlpha,
            request.Graph is not null ? "inline" : "path",
            relativePath);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return UnableToPreview(exception.Message);
        }
    }

    private static NoisePreviewDto UnableToPreview(string reason)
        => new(
            string.Empty,
            0,
            0,
            "none",
            0f,
            0f,
            0f,
            0f,
            0,
            0f,
            "error",
            null,
            $"Unable to preview: {reason}");

    private GraphSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var graph = NoiseGraphSerializer.Load(file.FullName);
            return new GraphSummaryDto(
                relativePath,
                graph.Name,
                graph.Nodes.Count,
                graph.Edges.Count,
                null);
        }
        catch (Exception exception)
        {
            return new GraphSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                0,
                0,
                exception.Message);
        }
    }

    /// <summary>
    /// Resolves a <c>.noise</c> path in the two dialects the graph editor also
    /// accepts: project-relative paths from noise.list, and Noises-folder asset
    /// keys from inspector fields. A missing extension is appended.
    /// </summary>
    private string ResolveNoiseFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A noise path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".noise", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".noise";
        }

        var projectCandidate = CandidateUnder(_session.RequireProjectRootPath(), normalized, relativePath);
        if (File.Exists(projectCandidate))
        {
            return projectCandidate;
        }

        var noisesCandidate = CandidateUnder(_session.RequireNoisesRootPath(), normalized, relativePath);
        if (File.Exists(noisesCandidate))
        {
            return noisesCandidate;
        }

        if (!mustExist)
        {
            return projectCandidate;
        }

        throw new FileNotFoundException($"Noise file not found: '{relativePath}'.", projectCandidate);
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
            throw new InvalidOperationException($"Noise path '{originalPath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Noise path '{originalPath}' is a reparse point.");
        }

        return fullPath;
    }

    private string ResolveNewNoiseFile(string fileName)
    {
        if (fileName.EndsWith(".noise", StringComparison.OrdinalIgnoreCase))
        {
            fileName = fileName[..^".noise".Length].Trim();
        }

        var noisesRootPath = _session.RequireNoisesRootPath();
        Directory.CreateDirectory(noisesRootPath);

        var candidate = Path.Combine(noisesRootPath, $"{fileName}.noise");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(noisesRootPath, $"{fileName} ({index}).noise");
            index++;
        }

        return candidate;
    }
}

/// <summary>
/// Result of <c>noise.preview</c>: the rendered PNG as a data URL plus the
/// resolved parameters. <see cref="Error"/> is null for a rendered preview;
/// when the graph cannot be previewed (root-output contract broken, curve
/// reference missing, node unevaluable) it carries the reason and
/// <see cref="ImageDataUrl"/> is empty — a normal mid-editing state, not a
/// command failure, so no <c>CommandFailed</c> event is emitted.
/// </summary>
public sealed record NoisePreviewDto(
    string ImageDataUrl,
    int Width,
    int Height,
    string Mode,
    float Span,
    float Z,
    float ZMin,
    float ZMax,
    int Slices,
    float FogAlpha,
    string Source,
    string? RelativePath,
    string? Error = null);

/// <summary>Command input for <c>noise.preview</c>.</summary>
public sealed class NoisePreviewRequest
{
    /// <summary>Project-relative <c>.noise</c> path to render (used when no inline graph is sent).</summary>
    public string? Path { get; set; }

    /// <summary>Inline editing document (same shape as noise.save) so unsaved edits can be previewed.</summary>
    public SaveGraphRequest? Graph { get; set; }

    /// <summary>"slice2d" (default) | "slice3d" | "fog".</summary>
    public string? Mode { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    /// <summary>Tile-coordinate span covered by the preview width.</summary>
    public float? Span { get; set; }

    /// <summary>Fixed Z for the 3D z-slice mode.</summary>
    public float? Z { get; set; }

    /// <summary>Near end of the fog z range.</summary>
    public float? ZMin { get; set; }

    /// <summary>Far end of the fog z range.</summary>
    public float? ZMax { get; set; }

    /// <summary>Number of stacked slices for the fog mode.</summary>
    public int? Slices { get; set; }

    /// <summary>Per-step blend alpha for the fog mode (0..1).</summary>
    public float? FogAlpha { get; set; }
}

/// <summary>Parsing/clamping bridge from the request DTO to the renderer parameters.</summary>
public static class NoisePreviewRequestExtensions
{
    public static NoisePreviewParams FromRequest(this NoisePreviewRequest request)
    {
        var mode = (request.Mode ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "slice3d" => NoisePreviewMode.Slice3D,
            "fog" => NoisePreviewMode.Fog,
            _ => NoisePreviewMode.Slice2D,
        };

        var width = Math.Clamp(request.Width ?? NoisePreviewParams.DefaultSize, 16, NoisePreviewParams.MaxSize);
        var height = Math.Clamp(request.Height ?? NoisePreviewParams.DefaultSize, 16, NoisePreviewParams.MaxSize);
        var span = request.Span is { } spanValue && spanValue is > 0 and < 4096 ? spanValue : NoisePreviewParams.DefaultSpan;
        var slices = Math.Clamp(request.Slices ?? NoisePreviewParams.DefaultSlices, 1, 32);
        var fogAlpha = request.FogAlpha is { } alpha && alpha is >= 0 and <= 1 ? alpha : NoisePreviewParams.DefaultFogAlpha;

        return new NoisePreviewParams(
            mode,
            width,
            height,
            span,
            request.Z ?? 0f,
            request.ZMin ?? 0f,
            request.ZMax ?? Math.Max(7f, request.ZMin ?? 0f),
            slices,
            fogAlpha);
    }
}
