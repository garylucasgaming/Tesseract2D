using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the SpriteEditor tool: its ToolHost body registration, the five
/// <c>spritesheet.*</c> commands it dispatches, the manifest/README contracts,
/// and the canvas/slice CSS that ships with the bundle.
/// </summary>
public class SpriteEditorBundleTests
{
    [Fact]
    public void ToolHostRegistersTheSpriteEditorBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("'sprite-editor': SpriteEditorTool", host, StringComparison.Ordinal);
        Assert.Contains("import SpriteEditorTool from './SpriteEditorTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void SpriteEditorSourceWiresAllFiveSpritesheetCommands()
    {
        var source = ReadSpriteEditorSource();

        foreach (var commandId in new[]
                 {
                     "spritesheet.list",
                     "spritesheet.get",
                     "spritesheet.save",
                     "spritesheet.previewTexture",
                     "spritesheet.textures",
                 })
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        // Saving never mutates the scene: only asset files and ProjectFilesChanged.
        Assert.Contains("relativePath: selectedPath || undefined", source, StringComparison.Ordinal);
        Assert.Contains("SELF_SOURCES = new Set(['spritesheet.save'])", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SpriteEditorSourceRendersGridCanvasAndSliceTable()
    {
        var source = ReadSpriteEditorSource();

        Assert.Contains("sprite-editor-canvas", source, StringComparison.Ordinal);
        Assert.Contains("sprite-editor-grid-line", source, StringComparison.Ordinal);
        Assert.Contains("sprite-editor-cell-selected", source, StringComparison.Ordinal);
        Assert.Contains("computeGrid", source, StringComparison.Ordinal);
        Assert.Contains("addSliceForSelectedCell", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Spritesheet name\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Texture asset key\"", source, StringComparison.Ordinal);
        Assert.Contains("aria-label={`Grid ${field}`}", source, StringComparison.Ordinal);
        Assert.Contains("Texture preview requires a PNG source", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsSpriteEditorCommandsAndCanvasClasses()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        foreach (var commandId in new[]
                 {
                     "spritesheet.list",
                     "spritesheet.get",
                     "spritesheet.save",
                     "spritesheet.previewTexture",
                     "spritesheet.textures",
                 })
        {
            Assert.Contains($"\"{commandId}\"", bundle, StringComparison.Ordinal);
        }

        Assert.Contains(".sprite-editor-canvas", bundle, StringComparison.Ordinal);
        Assert.Contains(".sprite-editor-cell-selected", bundle, StringComparison.Ordinal);
        Assert.Contains(".sprite-editor-slice-row", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void SpriteEditorManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "sprite-editor", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "sprite-editor", "README.md"));

        foreach (var commandId in new[]
                 {
                     "spritesheet.list",
                     "spritesheet.get",
                     "spritesheet.save",
                     "spritesheet.previewTexture",
                     "spritesheet.textures",
                 })
        {
            Assert.Contains($"\"{commandId}\"", manifest, StringComparison.Ordinal);
            Assert.Contains($"`{commandId}`", readme, StringComparison.Ordinal);
        }

        Assert.Contains("\"files:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"files:write\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"surface\": \"react\"", manifest, StringComparison.Ordinal);
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SpriteEditorCssDeclaresCanvasGridAndSelectedCell()
    {
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));

        Assert.Contains(".sprite-editor-canvas {", css, StringComparison.Ordinal);
        Assert.Contains(".sprite-editor-grid-line {", css, StringComparison.Ordinal);
        Assert.Contains(".sprite-editor-cell-selected {", css, StringComparison.Ordinal);
        Assert.Contains(".sprite-editor-layout {", css, StringComparison.Ordinal);
        Assert.Contains(
            "vector-effect: non-scaling-stroke",
            FindCssRule(css, ".sprite-editor-grid-line"),
            StringComparison.Ordinal);
    }

    private static string ReadSpriteEditorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "SpriteEditorTool.jsx"));

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

    private static string FindCssRule(string css, string selector)
    {
        var index = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(index >= 0, $"Missing CSS rule for {selector}.");
        var end = css.IndexOf('}', index);
        Assert.True(end > index, $"Unclosed CSS rule for {selector}.");
        return css.Substring(index, end - index);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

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
