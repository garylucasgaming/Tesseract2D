using Editor.Backend.Graphs;
using Editor.Backend.Projects;
using Editor.Backend.Shaders.Codegen;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Editor.Backend.Shaders;

/// <summary>Result of <c>juicefx.list</c>.</summary>
public sealed record JuiceFxListDto(string RootPath, IReadOnlyList<JuiceFxSummaryDto> Graphs);

public sealed record JuiceFxSummaryDto(
    string RelativePath,
    string Name,
    int NodeCount,
    int EdgeCount,
    string? EffectKey,
    bool GeneratedEffectExists,
    string? Issue);

/// <summary>Result of <c>juicefx.open</c>: document plus inline validation feedback and generated-effect state.</summary>
public sealed record JuiceFxOpenDto(
    GraphDocumentDto Graph,
    IReadOnlyList<JuiceFxShaderDiagnostic> Issues,
    string EffectKey,
    bool GeneratedEffectExists);

/// <summary>Result of <c>juicefx.validate</c>.</summary>
public sealed record JuiceFxValidateDto(IReadOnlyList<JuiceFxShaderDiagnostic> Issues);

/// <summary>Result of <c>juicefx.save</c>: success or the diagnostics that blocked the write.</summary>
public sealed record JuiceFxSaveResultDto(
    bool Success,
    string? RelativePath,
    string? EffectKey,
    string? GeneratedEffectPath,
    IReadOnlyList<Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic> Diagnostics);

/// <summary>Command input for <c>juicefx.save</c> — same graph DTO the generic graph tools use.</summary>
public sealed class JuiceFxSaveRequest
{
    public string? RelativePath { get; set; }

    public string? Name { get; set; }

    public List<SaveGraphNodeRequest>? Nodes { get; set; }

    public List<SaveGraphEdgeRequest>? Edges { get; set; }
}

/// <summary>
/// Result of the preview compile stage (<c>juicefx.preview</c>): validated,
/// emitted HLSL and its temp-compiled bytes. Never touches project files —
/// the compiled bytes stay in memory and are rendered by the host's preview
/// service; the source is returned for the tool's generated-code viewer.
/// </summary>
public sealed record JuiceFxPreviewCompileResult(
    bool Success,
    string EffectName,
    string EffectKey,
    byte[]? CompiledEffect,
    string? Source,
    IReadOnlyList<Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic> Diagnostics);

/// <summary>Result of <c>juicefx.delete</c>: whether the orphaned generated effect was cleaned up.</summary>
public sealed record JuiceFxDeleteResultDto(
    string RelativePath,
    string GeneratedEffectPath,
    bool RemovedGeneratedEffect,
    string? Warning);

/// <summary>
/// Backs the JuiceFX tool: lists, loads, validates, saves and deletes
/// <c>.shaderfx</c> sprite-shader graphs. Assets are authored under the
/// project's <c>Assets/Shaders</c> folder using the shared engine graph DTO
/// (<see cref="GraphSerializer"/> — no new serialization format); the JuiceFX
/// contract (the <c>.shaderfx</c> extension and exactly one
/// <c>shader.master</c> node) is enforced here. Saving gates on a successful
/// temp compile of the emitted HLSL: a graph that fails to compile never
/// overwrites the existing <c>.shaderfx</c> or its generated
/// <c>Effects/JuiceFX/&lt;name&gt;.fx</c>.
/// </summary>
public sealed class JuiceFxShaderService
{
    private readonly Editor.Backend.Scenes.EditorSceneSession _session;
    private readonly JuiceFxTempCompileService _tempCompile;

    public JuiceFxShaderService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _tempCompile = new JuiceFxTempCompileService();
    }

    /// <summary>Lists every <c>.shaderfx</c> under the project's Shaders assets folder.</summary>
    public JuiceFxListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var shadersRoot = ShadersRoot();
        var entries = new List<JuiceFxSummaryDto>();

        if (Directory.Exists(shadersRoot))
        {
            foreach (var fullPath in Directory.EnumerateFiles(shadersRoot, "*.shaderfx", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                entries.Add(ToSummary(rootPath, fullPath));
            }
        }

        return new JuiceFxListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative <c>.shaderfx</c> as a full editing document.</summary>
    public GraphDocumentDto Get(string relativePath)
    {
        var fullPath = ResolveShaderFxFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        return ToDocument(relativePath, graph);
    }

    /// <summary>
    /// Opens one project-relative <c>.shaderfx</c> for editing: document,
    /// JuiceFX validation issues, and whether its generated effect currently
    /// exists, so the tool renders inline feedback in one round trip.
    /// </summary>
    public JuiceFxOpenDto Open(string relativePath)
    {
        var fullPath = ResolveShaderFxFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        var name = Path.GetFileNameWithoutExtension(fullPath);
        return new JuiceFxOpenDto(
            ToDocument(relativePath, graph),
            Editor.Backend.Shaders.Codegen.JuiceFxValidator.Validate(graph),
            EffectKey(name),
            File.Exists(GeneratedEffectPath(name)));
    }

    /// <summary>Validates the <c>.shaderfx</c> file on disk.</summary>
    public JuiceFxValidateDto Validate(string relativePath)
    {
        var fullPath = ResolveShaderFxFile(relativePath, mustExist: true);
        var graph = GraphSerializer.Load(fullPath);
        return new JuiceFxValidateDto(Editor.Backend.Shaders.Codegen.JuiceFxValidator.Validate(graph));
    }

    /// <summary>
    /// Validates, emits HLSL, temp-compiles, and only then writes the
    /// <c>.shaderfx</c> and the generated <c>Effects/JuiceFX/&lt;name&gt;.fx</c>.
    /// A failing graph returns <c>Success = false</c> with diagnostics and
    /// writes nothing. Generated writes are picked up by the existing
    /// <c>ShaderSourceWatcher</c> (it watches Assets/Effects recursively), so
    /// live sprites hot-reload for free.
    /// </summary>
    public JuiceFxSaveResultDto Save(JuiceFxSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var graph = new GraphToolService(_session).BuildGraph(BuildGraphRequest(request));
        var relativePath = request.RelativePath?.Replace('\\', '/').Trim();
        var fullPath = relativePath is null
            ? ResolveNewShaderFxFile(SanitizeFileName(graph.Name))
            : ResolveShaderFxFile(relativePath, mustExist: true);

        var name = Path.GetFileNameWithoutExtension(fullPath);
        var relative = ToProjectRelative(fullPath);
        var effectKey = EffectKey(name);
        var generatedPath = GeneratedEffectPath(name);

        // Gate 1: JuiceFX contract + graph sanity. Errors block everything.
        var issues = Editor.Backend.Shaders.Codegen.JuiceFxValidator.Validate(graph);
        if (issues.Any(issue => issue.Severity == "error"))
        {
            return Fail(relative, effectKey, generatedPath, issues);
        }

        // Gate 2: emit + temp compile. A failing graph never touches disk.
        var emitter = new Editor.Backend.Shaders.Codegen.JuiceFxShaderEmitter(graph, ToAssetKey(relative));
        var emitted = emitter.Emit();
        var gateIssues = issues.Concat(emitted.Diagnostics).ToList();
        if (!emitted.Success || emitted.Source is null)
        {
            return Fail(relative, effectKey, generatedPath, gateIssues);
        }

        var compile = _tempCompile.Compile(emitted.Source, name);
        if (!compile.Success)
        {
            var compileDiagnostics = compile.Diagnostics.Select(entry =>
                new Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic(
                    entry.Level == Microsoft.Xna.Framework.Content.Pipeline.LogLevel.Error ? "error" : "warning",
                    "compileFailed",
                    entry.Message,
                    Editor.Backend.Shaders.Codegen.JuiceFxTempCompileService.MapDiagnostics(
                        new[] { entry }, emitted.LineNodeMap).Single().NodeId));
            return Fail(relative, effectKey, generatedPath, gateIssues.Concat(compileDiagnostics).ToList());
        }

        // Both gates passed: persist authoring asset and generated effect.
        GraphSerializer.Save(graph, fullPath);
        Directory.CreateDirectory(Path.GetDirectoryName(generatedPath)!);
        File.WriteAllText(generatedPath, emitted.Source);

        Log.Info(
            $"[JuiceFX] Saved '{relative}' and generated '{ToProjectRelative(generatedPath)}'.",
            source: "JuiceFxShaderService",
            category: "Content");

        return new JuiceFxSaveResultDto(true, relative, effectKey, ToProjectRelative(generatedPath), gateIssues);
    }

    /// <summary>
    /// Preview compile: validates, emits HLSL, and temp-compiles exactly like
    /// <see cref="Save"/> — but never writes anything (preview never touches
    /// project files; the save gate stays the only path to disk). Diagnostics
    /// are node-mapped so the tool can highlight the owning graph node.
    /// </summary>
    public JuiceFxPreviewCompileResult CompileForPreview(JuiceFxSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var graph = new GraphToolService(_session).BuildGraph(BuildGraphRequest(request));
        var relativePath = request.RelativePath?.Replace('\\', '/').Trim();
        var name = SanitizeFileName(relativePath is null
            ? graph.Name
            : Path.GetFileNameWithoutExtension(relativePath));
        var effectKey = EffectKey(name);

        var issues = Editor.Backend.Shaders.Codegen.JuiceFxValidator.Validate(graph);
        if (issues.Any(issue => issue.Severity == "error"))
        {
            return new JuiceFxPreviewCompileResult(false, name, effectKey, null, null, issues);
        }

        var assetKey = relativePath is null ? $"Shaders/{name}.shaderfx" : ToAssetKey(relativePath);
        var emitter = new Editor.Backend.Shaders.Codegen.JuiceFxShaderEmitter(graph, assetKey);
        var emitted = emitter.Emit();
        var gateIssues = issues.Concat(emitted.Diagnostics).ToList();
        if (!emitted.Success || emitted.Source is null)
        {
            return new JuiceFxPreviewCompileResult(false, name, effectKey, null, null, gateIssues);
        }

        var compile = _tempCompile.Compile(emitted.Source, name);
        if (!compile.Success)
        {
            var compileDiagnostics = compile.Diagnostics.Select(entry =>
                new Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic(
                    entry.Level == Microsoft.Xna.Framework.Content.Pipeline.LogLevel.Error ? "error" : "warning",
                    "compileFailed",
                    entry.Message,
                    Editor.Backend.Shaders.Codegen.JuiceFxTempCompileService.MapDiagnostics(
                        new[] { entry }, emitted.LineNodeMap).Single().NodeId)).ToList();
            return new JuiceFxPreviewCompileResult(false, name, effectKey, null, emitted.Source, gateIssues.Concat(compileDiagnostics).ToList());
        }

        return new JuiceFxPreviewCompileResult(
            true, name, effectKey, compile.CompiledEffect, emitted.Source,
            gateIssues.Concat(compile.Diagnostics.Select(entry =>
                new Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic(
                    entry.Level == Microsoft.Xna.Framework.Content.Pipeline.LogLevel.Error ? "error" : "warning",
                    "compileWarning",
                    entry.Message,
                    null)).Where(entry => entry.Severity == "warning")).ToList());
    }

    /// <summary>
    /// Deletes one <c>.shaderfx</c> and its orphaned generated effect so dead
    /// entries do not accumulate in the effect picker. The authoring asset
    /// goes through the recycle-bin abstraction; the generated <c>.fx</c> is a
    /// build artifact and is removed directly.
    /// </summary>
    public JuiceFxDeleteResultDto Delete(string relativePath)
    {
        var fullPath = ResolveShaderFxFile(relativePath, mustExist: true);
        var name = Path.GetFileNameWithoutExtension(fullPath);
        var generatedPath = GeneratedEffectPath(name);
        string? warning = null;
        var removedGenerated = false;

        new RecycleBinDeleter().DeleteFile(fullPath);

        if (File.Exists(generatedPath))
        {
            try
            {
                File.Delete(generatedPath);
                removedGenerated = true;
            }
            catch (IOException exception)
            {
                warning = $"Could not remove generated effect '{ToProjectRelative(generatedPath)}': {exception.Message}";
            }
            catch (UnauthorizedAccessException exception)
            {
                warning = $"Could not remove generated effect '{ToProjectRelative(generatedPath)}': {exception.Message}";
            }
        }

        return new JuiceFxDeleteResultDto(ToProjectRelative(fullPath), ToProjectRelative(generatedPath), removedGenerated, warning);
    }

    // ---------- DTO helpers ----------

    private JuiceFxSummaryDto ToSummary(string rootPath, string fullPath)
    {
        var relative = Path.GetRelativePath(rootPath, fullPath).Replace('\\', '/');
        try
        {
            var graph = GraphSerializer.Load(fullPath);
            var name = Path.GetFileNameWithoutExtension(fullPath);
            return new JuiceFxSummaryDto(
                relative,
                graph.Name,
                graph.Nodes.Count,
                graph.Edges.Count,
                EffectKey(name),
                File.Exists(GeneratedEffectPath(name)),
                null);
        }
        catch (Exception exception)
        {
            return new JuiceFxSummaryDto(
                relative,
                Path.GetFileNameWithoutExtension(fullPath),
                0,
                0,
                null,
                false,
                exception.Message);
        }
    }

    internal GraphDocumentDto ToDocument(string relativePath, NodeGraph graph) => new(
        relativePath.Replace('\\', '/'),
        graph.Name,
        graph.DatabaseName,
        graph.Nodes.Select(node => new GraphDocumentNodeDto(
            node.Id,
            node.TypeId,
            node.X,
            node.Y,
            node.Properties,
            node.Inputs.Select(ToPortDto).ToList(),
            node.Outputs.Select(ToPortDto).ToList())).ToList(),
        graph.Edges.Select(edge => new GraphEdgeKeyDto(
            $"{edge.FromNode}.{edge.FromPort}",
            $"{edge.ToNode}.{edge.ToPort}")).ToList());

    private static Engine.Core.Serialization.GraphPortDto ToPortDto(NodePort port) => new()
    {
        Id = port.Id,
        Name = port.Name,
        Type = port.Type,
        Required = port.Required,
    };

    private SaveGraphRequest BuildGraphRequest(JuiceFxSaveRequest request) => new()
    {
        Name = request.Name,
        DatabaseName = string.Empty,
        Nodes = request.Nodes,
        Edges = request.Edges,
    };

    private static JuiceFxSaveResultDto Fail(
        string? relativePath,
        string effectKey,
        string generatedPath,
        IReadOnlyList<Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic> diagnostics) =>
        new(false, relativePath, effectKey, generatedPath, diagnostics);

    // ---------- Path resolution ----------

    private string AssetsRoot()
    {
        var rootPath = _session.RequireProjectRootPath();
        return ProjectLayout.GetAssetsPath(rootPath, _session.RequireProjectManifest());
    }

    internal string ShadersRoot() => Path.Combine(AssetsRoot(), "Shaders");

    internal string GeneratedEffectsRoot() => Path.Combine(AssetsRoot(), "Effects", "JuiceFX");

    internal string GeneratedEffectPath(string name) => Path.Combine(GeneratedEffectsRoot(), name + ".fx");

    internal string EffectKey(string name) => $"JuiceFX/{name}";

    private string ToProjectRelative(string fullPath) =>
        Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');

    /// <summary>Asset key the annotation records: project-relative, forward slashes ("Shaders/foo.shaderfx").</summary>
    private static string ToAssetKey(string projectRelative) =>
        projectRelative.StartsWith("Content/Assets/", StringComparison.OrdinalIgnoreCase)
            ? projectRelative["Content/Assets/".Length..]
            : projectRelative;

    private string ResolveShaderFxFile(string relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A shader graph path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".shaderfx", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".shaderfx";
        }

        // Two path dialects reach this service: project-relative paths from
        // juicefx.list ("Content/Assets/Shaders/foo.shaderfx") and Shaders
        // asset keys ("foo.shaderfx" or "Shaders/foo.shaderfx"). Try the
        // project root first, then the Shaders root (stripping the folder
        // prefixes), and only reject when neither exists.
        var projectRoot = _session.RequireProjectRootPath();
        var shadersRoot = Path.GetFullPath(ShadersRoot());

        var projectCandidate = Path.GetFullPath(Path.Combine(projectRoot, normalized));
        if (File.Exists(projectCandidate))
        {
            return projectCandidate;
        }

        var relativeToShaders = normalized;
        foreach (var prefix in new[] { "Content/Assets/Shaders/", "Shaders/" })
        {
            if (relativeToShaders.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                relativeToShaders = relativeToShaders[prefix.Length..];
                break;
            }
        }

        var shadersCandidate = Path.GetFullPath(Path.Combine(shadersRoot, relativeToShaders));
        if (File.Exists(shadersCandidate))
        {
            return shadersCandidate;
        }

        if (!mustExist)
        {
            return projectCandidate;
        }

        throw new FileNotFoundException($"Shader graph not found: '{relativePath}'.", projectCandidate);
    }

    private string ResolveNewShaderFxFile(string name)
    {
        var directory = ShadersRoot();
        Directory.CreateDirectory(directory);

        var candidate = Path.Combine(directory, name + ".shaderfx");
        var index = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{name} ({index}).shaderfx");
            index++;
        }

        return candidate;
    }

    internal static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".shaderfx", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".shaderfx".Length].Trim();
        }

        return cleaned.Length == 0 ? "Shader" : cleaned;
    }
}
