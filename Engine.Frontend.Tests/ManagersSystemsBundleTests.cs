using System.Text.RegularExpressions;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source/bundle contracts for the Managers &amp; Systems tool (A26): scoped
/// selectors, accessible controls, the approved lifecycle command set, honest
/// core-system copy, and the stable manifest/routing id.
/// </summary>
public sealed class ManagersSystemsBundleTests
{
    private static readonly string[] CommandIds =
    {
        "lifecycle.list",
        "lifecycle.addManager",
        "lifecycle.removeManager",
        "lifecycle.addSystem",
        "lifecycle.removeSystem",
        "scripts.reloadTypes",
    };

    private static readonly string[] ScopedSelectors =
    {
        ".managers-systems-tool .managers-systems-body",
        ".managers-systems-tool .lifecycle-list",
        ".managers-systems-tool .lifecycle-row",
        ".managers-systems-tool .lifecycle-remove",
        ".managers-systems-tool .lifecycle-group",
        ".managers-systems-tool .lifecycle-reload-types",
    };

    private static readonly string[] SourceTokens =
    {
        "lifecycle.list",
        "scripts.reloadTypes",
        "ScriptTypesReloaded",
        "(Already Added)",
        "is a core system and cannot be removed",
        "No scene open",
    };

    [Fact]
    public void ShippedBundleContainsScopedLifecycleSelectors()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReactSourceUsesExactlyApprovedLifecycleCommandIds()
    {
        var source = ReadSource();
        var ids = Regex.Matches(source, @"'((?:lifecycle|scripts)\.[A-Za-z.]+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(CommandIds.OrderBy(id => id, StringComparer.Ordinal), ids.OrderBy(id => id, StringComparer.Ordinal));
        foreach (var forbidden in new[] { "fetch(", "window.fs", "AddManager(", "GetQuery(" })
        {
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReactSourceKeepsTheHonestCoreSystemAndEmptyStateCopy()
    {
        var source = ReadSource();

        foreach (var token in SourceTokens)
        {
            Assert.Contains(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ManagersSystemsIdIsRoutedManifestedAndPermanentlyAddressable()
    {
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));
        Assert.Contains("import ManagersSystemsTool from './ManagersSystemsTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("'managers-systems': ManagersSystemsTool", hostSource, StringComparison.Ordinal);
        Assert.Contains("get('id')", hostSource, StringComparison.Ordinal);

        var toolDirectory = Path.Combine(BuiltInDirectory, "managers-systems");
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(toolDirectory, "tool.json"));
        Assert.Equal("managers-systems", manifest.Id);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal(
            CommandIds.OrderBy(id => id, StringComparer.Ordinal),
            manifest.Commands.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.Equal("Window/Managers & Systems", manifest.Menu);
        Assert.False(manifest.DefaultVisible);
        Assert.Contains("scene:read", manifest.Permissions);
        Assert.Contains("scene:write", manifest.Permissions);

        var readme = File.ReadAllText(Path.Combine(toolDirectory, "README.md"));
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("assembly-qualified", readme, StringComparison.OrdinalIgnoreCase);
        foreach (var id in CommandIds)
        {
            Assert.Contains(id, readme, StringComparison.Ordinal);
        }
        foreach (var editorEvent in new[] { "SceneLifecycleChanged", "ScriptTypesReloaded", "CommandFailed" })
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
            "ManagersSystemsTool.jsx"));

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

    private static string BuiltInDirectory
        => Path.Combine(RepositoryRoot, "Engine.Frontend", "tools", "builtins");
}
