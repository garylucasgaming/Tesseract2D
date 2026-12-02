using System.Text.RegularExpressions;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source/bundle contracts for the Scripts tool (A25/A27/A28): the approved
/// command set (template creation, cross-tool Assets navigation, code-project
/// open, tool raising), the created-path affordance, and honest build copy.
/// </summary>
public sealed class ScriptsToolBundleTests
{
    private static readonly string[] CommandIds =
    {
        "files.list",
        "files.createScript",
        "assets.navigate",
        "project.openCode",
        "tools.open",
    };

    private static readonly string[] SourceTokens =
    {
        "Created",
        "revealInAssets",
        "Open code project",
        "project.openCode",
        "assets.navigate",
        "in your associated IDE",
    };

    [Fact]
    public void ShippedBundleContainsTheScriptsToolSurface()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains(".scripts-tool .scripts-body", bundle, StringComparison.Ordinal);
        Assert.Contains(".scripts-tool .scripts-created-path", bundle, StringComparison.Ordinal);
        Assert.Contains("Open code project", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ReactSourceUsesExactlyApprovedCommandIds()
    {
        var source = ReadSource();
        var ids = Regex.Matches(source, @"'(files\.[A-Za-z.]+|assets\.[A-Za-z.]+|project\.[A-Za-z.]+|tools\.[A-Za-z.]+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(CommandIds.OrderBy(id => id, StringComparer.Ordinal), ids.OrderBy(id => id, StringComparer.Ordinal));
        foreach (var forbidden in new[] { "fetch(", "window.fs", "Editor.Backend", "dotnet" })
        {
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReactSourceKeepsCreatedPathsAsButtonsAndHonestBuildCopy()
    {
        var source = ReadSource();

        foreach (var token in SourceTokens)
        {
            Assert.Contains(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ScriptsIdIsRoutedManifestedAndPermanentlyAddressable()
    {
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));
        Assert.Contains("import ScriptsTool from './ScriptsTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("scripts: ScriptsTool", hostSource, StringComparison.Ordinal);
        Assert.Contains("get('id')", hostSource, StringComparison.Ordinal);

        var toolDirectory = Path.Combine(BuiltInDirectory, "scripts");
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(toolDirectory, "tool.json"));
        Assert.Equal("scripts", manifest.Id);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal(
            CommandIds.OrderBy(id => id, StringComparer.Ordinal),
            manifest.Commands.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.Equal("Window/Scripts", manifest.Menu);
        Assert.False(manifest.DefaultVisible);

        var readme = File.ReadAllText(Path.Combine(toolDirectory, "README.md"));
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
        foreach (var id in CommandIds)
        {
            Assert.Contains(id, readme, StringComparison.Ordinal);
        }
        foreach (var editorEvent in new[] { "ProjectFilesChanged", "CommandFailed" })
        {
            Assert.Contains(editorEvent, readme, StringComparison.Ordinal);
        }
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string ReadSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "ScriptsTool.jsx"));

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

    private static string BuiltInDirectory
        => Path.Combine(RepositoryRoot, "Engine.Frontend", "tools", "builtins");
}
