using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Shaders;

namespace Engine.Frontend.Host;

/// <summary>Result of <c>juicefx.preview</c>: the compiled frame as a data URL plus the node-mapped diagnostics and the emitted HLSL for the tool's generated-code viewer. Preview never writes project files.</summary>
public sealed record JuiceFxPreviewResultDto(
    bool Success,
    string EffectKey,
    int Width,
    int Height,
    string DataUrl,
    string? Issue,
    IReadOnlyList<Editor.Backend.Shaders.Codegen.JuiceFxShaderDiagnostic> Diagnostics,
    string? Source);

/// <summary>
/// Registers the JuiceFX tool's preview command. The emit + temp-compile stage
/// lives in <see cref="JuiceFxShaderService"/> (Editor.Backend), while the
/// render reuses the existing B4 preview service: the temp-compiled effect
/// bytes are drawn on the same viewport device through the same
/// RenderTarget→PNG data-URL path as <c>shader.preview.render</c> — no
/// duplicated renderer, no project files touched.
/// </summary>
public static class JuiceFxPreviewCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, JuiceFxShaderService service, ShaderPreviewService preview)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(preview);

        catalog.Register(
            new CommandMetadata(
                Id: "juicefx.preview",
                Title: "Preview Shader Graph",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "nodes", "edges" } }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = input.Deserialize<PreviewInput>(InputOptions)
                    ?? throw new InvalidOperationException("Command input was empty.");

                var compile = service.CompileForPreview(new JuiceFxSaveRequest
                {
                    RelativePath = request.RelativePath,
                    Name = request.Name,
                    Nodes = request.Nodes,
                    Edges = request.Edges,
                });

                if (!compile.Success || compile.CompiledEffect is null)
                {
                    return JsonSerializer.SerializeToElement(
                        new JuiceFxPreviewResultDto(false, compile.EffectKey, 0, 0, string.Empty, "compile-failed", compile.Diagnostics, compile.Source),
                        OutputOptions);
                }

                var render = preview.RenderCompiled(new ShaderPreviewCompiledRenderRequest(
                    compile.EffectKey,
                    compile.CompiledEffect,
                    string.IsNullOrWhiteSpace(request.InputTextureKey) ? null : request.InputTextureKey,
                    request.Textures));

                return JsonSerializer.SerializeToElement(
                    new JuiceFxPreviewResultDto(
                        string.IsNullOrEmpty(render.Issue),
                        compile.EffectKey,
                        render.Width,
                        render.Height,
                        render.DataUrl,
                        render.Issue,
                        compile.Diagnostics,
                        compile.Source),
                    OutputOptions);
            });
    }

    private sealed class PreviewInput
    {
        public string? RelativePath { get; set; }

        public string? Name { get; set; }

        public List<Editor.Backend.Graphs.SaveGraphNodeRequest>? Nodes { get; set; }

        public List<Editor.Backend.Graphs.SaveGraphEdgeRequest>? Edges { get; set; }

        public string? InputTextureKey { get; set; }

        public Dictionary<string, string>? Textures { get; set; }
    }
}
