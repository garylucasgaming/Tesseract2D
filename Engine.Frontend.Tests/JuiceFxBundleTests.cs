using Editor.Backend.Events;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the JuiceFX tool bundle: the manifest declares only registered
/// commands (juicefx.* plus the shared catalog commands), the React body is
/// wired into ToolHost, the palette is filtered to shader.* node types, the
/// preview runs through juicefx.preview, and saving goes through the gated
/// juicefx.save command.
/// </summary>
public class JuiceFxBundleTests
{
    [Fact]
    public void ManifestUsesTheJuiceFxCommandPrefixAndCatalogCommands()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(ToolDirectory, "tool.json"));

        Assert.Equal("juicefx", manifest.Id);
        Assert.Equal("Graph", manifest.Category);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal("Window/JuiceFX", manifest.Menu);
        Assert.False(manifest.DefaultVisible);
        Assert.NotNull(manifest.DefaultGeometry);
        Assert.Contains("juicefx.preview", manifest.Commands);
        Assert.Contains("juicefx.save", manifest.Commands);
        Assert.Contains("graph.nodeTypes", manifest.Commands);
        Assert.Contains("files.createScript", manifest.Commands);
        Assert.Contains(EditorEventTypes.ProjectFilesChanged, manifest.Events);
        Assert.All(manifest.Commands, command =>
            Assert.True(
                command.StartsWith("juicefx.", StringComparison.Ordinal)
                || command is "graph.nodeTypes" or "assets.keys" or "files.createScript"
                    or "command.describe" or "tools.reload",
                $"'{command}' is not a juicefx command and not a shared catalog command."));
    }

    [Fact]
    public void ReadmeListsCommandsAndEvents()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(ToolDirectory, "tool.json"));
        var readme = File.ReadAllText(Path.Combine(ToolDirectory, "README.md"));

        foreach (var command in manifest.Commands)
        {
            Assert.Contains(command, readme, StringComparison.Ordinal);
        }

        foreach (var editorEvent in manifest.Events)
        {
            Assert.Contains(editorEvent, readme, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ToolBodyUsesTheJuiceFxCommandsThroughTheBridge()
    {
        var body = File.ReadAllText(Path.Combine(ComponentDirectory, "ShaderFxTool.jsx"));

        // Graph CRUD through the P1 JuiceFX commands; the save gate surfaces
        // diagnostics instead of overwriting a failing graph.
        Assert.Contains("sendCommand('juicefx.list'", body, StringComparison.Ordinal);
        Assert.Contains("sendCommand('juicefx.open'", body, StringComparison.Ordinal);
        Assert.Contains("sendCommand('juicefx.save'", body, StringComparison.Ordinal);
        Assert.Contains("sendCommand('juicefx.validate'", body, StringComparison.Ordinal);
        Assert.Contains("sendCommand('juicefx.delete'", body, StringComparison.Ordinal);
        Assert.Contains("sendCommand('juicefx.preview'", body, StringComparison.Ordinal);
        // The inline document is sent so the preview tracks unsaved edits.
        Assert.Contains("relativePath: selectedPath || null", body, StringComparison.Ordinal);
        Assert.Contains("inputTextureKey: previewInputTextureKey || undefined", body, StringComparison.Ordinal);

        // Palette filtered to the shader.* node types from the shared catalog.
        Assert.Contains("startsWith('shader.')", body, StringComparison.Ordinal);
        Assert.Contains("'graph.nodeTypes'", body, StringComparison.Ordinal);

        // Color (swatch + hex), texture (datalist) and vector inline widgets,
        // the texture-key datalist, and the preview/code/diagnostics panel.
        Assert.Contains("property.type === 'color'", body, StringComparison.Ordinal);
        Assert.Contains("property.type === 'texture'", body, StringComparison.Ordinal);
        Assert.Contains("type=\"color\"", body, StringComparison.Ordinal);
        Assert.Contains("list=\"juicefx-texture-keys\"", body, StringComparison.Ordinal);
        Assert.Contains("assets.keys", body, StringComparison.Ordinal);
        Assert.Contains("dataUrl", body, StringComparison.Ordinal);
        Assert.Contains("GENERATED CODE", body, StringComparison.Ordinal);
        Assert.Contains("DIAGNOSTICS", body, StringComparison.Ordinal);
        Assert.Contains("New Shader Graph", body, StringComparison.Ordinal);
        Assert.Contains("files.createScript", body, StringComparison.Ordinal);
        Assert.Contains("'ShaderGraph'", body, StringComparison.Ordinal);
        // P4: the lit templates seed through the same files.createScript path,
        // and the right panel carries preview lighting controls plus the
        // preview-only EngineLightMap debug binding.
        Assert.Contains("'ShaderGraphLitDirectional'", body, StringComparison.Ordinal);
        Assert.Contains("'ShaderGraphLitLightMap'", body, StringComparison.Ordinal);
        Assert.Contains("LIGHTING (PREVIEW)", body, StringComparison.Ordinal);
        Assert.Contains("paramTextures.EngineLightMap", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolHostMapsTheJuiceFxBody()
    {
        var host = File.ReadAllText(Path.Combine(ComponentDirectory, "ToolHost.jsx"));

        Assert.Contains("juicefx: ShaderFxTool", host, StringComparison.Ordinal);
        Assert.Contains("import ShaderFxTool from './ShaderFxTool.jsx'", host, StringComparison.Ordinal);
    }

    private static string ToolDirectory
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return Path.Combine(root!.FullName, "Engine.Frontend", "tools", "builtins", "juicefx");
        }
    }

    private static string ComponentDirectory
        => Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", "components");

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
