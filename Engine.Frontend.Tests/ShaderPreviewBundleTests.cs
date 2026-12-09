using Editor.Backend.Events;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shader-preview bundle: the manifest registers only catalog
/// commands (shader.preview.render / shader.reloadEffects), the React body is
/// wired into ToolHost, the render command returns the data-URL preview shape,
/// and the hot-reload path re-renders on ShaderEffectsReloaded.
/// </summary>
public class ShaderPreviewBundleTests
{
    [Fact]
    public void ManifestUsesTheShaderCommandPrefixAndCatalogCommands()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(ToolDirectory, "tool.json"));

        Assert.Equal("shader-preview", manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.False(manifest.DefaultVisible);
        Assert.Contains("shader.preview.render", manifest.Commands);
        Assert.Contains("shader.reloadEffects", manifest.Commands);
        Assert.Contains("assets.keys", manifest.Commands);
        Assert.Contains(EditorEventTypes.ShaderEffectsReloaded, manifest.Events);
        Assert.Contains(EditorEventTypes.ProjectFilesChanged, manifest.Events);
        Assert.All(manifest.Commands, command =>
            Assert.True(
                command.StartsWith("shader.", StringComparison.Ordinal)
                || command is "assets.keys" or "command.describe" or "tools.reload",
                $"'{command}' is not a shader-preview command and not a shared catalog command."));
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
    public void ToolBodyUsesRenderAndReloadThroughTheBridge()
    {
        var body = File.ReadAllText(Path.Combine(ComponentDirectory, "ShaderPreviewTool.jsx"));

        Assert.Contains("sendCommand('shader.preview.render'", body, StringComparison.Ordinal);
        Assert.Contains("sendCommand('shader.reloadEffects'", body, StringComparison.Ordinal);
        Assert.Contains("assets.keys", body, StringComparison.Ordinal);
        Assert.Contains("assetType: 'effect'", body, StringComparison.Ordinal);
        Assert.Contains("ShaderEffectsReloaded", body, StringComparison.Ordinal);
        Assert.Contains("dataUrl", body, StringComparison.Ordinal);

        var host = File.ReadAllText(Path.Combine(ComponentDirectory, "ToolHost.jsx"));
        Assert.Contains("'shader-preview': ShaderPreviewTool", host, StringComparison.Ordinal);
        Assert.Contains("import ShaderPreviewTool from './ShaderPreviewTool.jsx'", host, StringComparison.Ordinal);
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
            return Path.Combine(root!.FullName, "Engine.Frontend", "tools", "builtins", "shader-preview");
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
