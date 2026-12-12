using System;
using System.IO;
using System.Linq;
using Editor.Backend.Shaders.Codegen;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The engine's lighting effect template (Editor/Templates/.fx/lighting.fx)
/// compiles in-process through the same content pipeline the project build
/// uses — the same probe the JuiceFX temp-compile test runs. Pins both
/// techniques plus the Phase 5 in-shader shadow uniforms surviving into the
/// compiled MGFX payload (a template edit that drops a uniform or breaks
/// compilation fails here instead of at first project build).
/// </summary>
public sealed class LightingFxTemplateCompileTests
{
    private static string TemplatePath
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
                root = root.Parent!;
            return Path.Combine(root!.FullName, "Editor.Backend", "Templates", ".fx", "lighting.fx");
        }
    }

    [Fact]
    public void LightingTemplateCompilesThroughTheInProcessPipeline()
    {
        var source = File.ReadAllText(TemplatePath);
        Assert.Contains("technique LightAccumulation", source, StringComparison.Ordinal);
        Assert.Contains("technique NormalMapping", source, StringComparison.Ordinal);

        var result = new JuiceFxTempCompileService().Compile(source, "lighting");

        Assert.True(
            result.Success,
            "lighting.fx compile failed: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.NotNull(result.CompiledEffect);

        var bytes = result.CompiledEffect!;
        Assert.Equal("MGFX", System.Text.Encoding.UTF8.GetString(bytes, 0, 4));
        var payload = System.Text.Encoding.UTF8.GetString(bytes);
        // Phase 5 in-shader shadow uniforms must survive compilation (they are
        // set by LightingSystem when the loaded effect declares them).
        Assert.Contains("ShadowMapEnabled", payload, StringComparison.Ordinal);
        Assert.Contains("ShadowMapTexture", payload, StringComparison.Ordinal);
        Assert.Contains("ShadowAngleOffset", payload, StringComparison.Ordinal);
    }
}
