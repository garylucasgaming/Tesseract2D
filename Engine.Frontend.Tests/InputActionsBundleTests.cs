using System.Text.RegularExpressions;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React input-actions artifact. The tool is routed by its
/// stable manifest id and must expose scoped, accessible table/editor/save
/// controls, exactly three approved command ids, and no direct engine or file
/// access. Assertions use exact selector/literal tokens, not generic substrings.
/// </summary>
public sealed class InputActionsBundleTests
{
    private static readonly string[] CommandIds =
    {
        "input.actions.list",
        "input.action.set",
        "input.actions.save",
    };

    private static readonly string[] ScopedSelectors =
    {
        ".input-actions-tool .actions-table",
        ".input-actions-tool .binding-cell",
        ".input-actions-tool .binding-cell-editor",
        ".input-actions-tool .input-actions-status",
        ".input-actions-tool .input-actions-save",
        ".input-actions-tool .input-actions-error",
    };

    private static readonly Dictionary<string, string> AccessibleControlPatterns = new(StringComparer.Ordinal)
    {
        ["Input Actions"] = "\"aria-label\":\"Input Actions\"",
        ["Edit binding"] = "\"aria-label\":\"Edit binding for",
        ["Binding for"] = "\"aria-label\":\"Binding for",
        ["Action scope"] = "children:\"Action scope\"",
        ["Save actions"] = "children:\"Save actions\"",
    };

    private static readonly string[] InlineEditSourceTokens =
    {
        "beginEdit",
        "commitBinding",
        "onBlur={commitBinding}",
        "onKeyDown",
        "input.action.set",
        "scope: current.scope",
        "binding-cell-editor",
        "Action scope",
    };

    private static readonly string[] RemovedBottomEditorTokens =
    {
        "binding-editor",
        "Apply binding",
        "aria-label=\"Action\"",
        "aria-label=\"Scope\"",
        "scope-select",
    };

    [Fact]
    public void ShippedBundleContainsScopedInputActionsSelectors()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessibleInputActionsControls()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("role:\"alert\"", bundle, StringComparison.Ordinal);
        foreach (var (label, pattern) in AccessibleControlPatterns)
        {
            Assert.Matches(new Regex(Regex.Escape(pattern)), bundle);
        }
    }

    [Fact]
    public void ReactSourceUsesExactlyApprovedInputCommandIds()
    {
        var source = ReadSource();
        var ids = Regex.Matches(source, @"sendCommand\(\s*'([^']+)'")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(CommandIds.OrderBy(id => id, StringComparer.Ordinal), ids.OrderBy(id => id, StringComparer.Ordinal));
        foreach (var forbidden in new[] { "fetch(", "window.fs", "InputManager", "GameManager", "Keys." })
        {
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleUsesExactlyApprovedInputCommandIds()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var ids = Regex.Matches(bundle, "\"input\\.actions?\\.[a-z]+\"")
            .Select(match => match.Value.Trim('"'))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(CommandIds.OrderBy(id => id, StringComparer.Ordinal), ids.OrderBy(id => id, StringComparer.Ordinal));
        foreach (var id in CommandIds)
        {
            Assert.Contains($"\"{id}\"", bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InputActionsIdIsRoutedManifestedAndPermanentlyAddressable()
    {
        var hostSource = File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));
        Assert.Contains("import InputActionsTool from './InputActionsTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("'input-actions': InputActionsTool", hostSource, StringComparison.Ordinal);
        Assert.Contains("get('id')", hostSource, StringComparison.Ordinal);

        var toolDirectory = Path.Combine(BuiltInDirectory, "input-actions");
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(toolDirectory, "tool.json"));
        Assert.Equal("input-actions", manifest.Id);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal("react", manifest.Surface);
        Assert.Equal(CommandIds, manifest.Commands.ToArray());

        var readme = File.ReadAllText(Path.Combine(toolDirectory, "README.md"));
        Assert.Contains("?id=input-actions", readme, StringComparison.Ordinal);
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
        foreach (var id in CommandIds)
        {
            Assert.Contains(id, readme, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReactSourceUsesInlineBindingCellCommit()
    {
        var source = ReadSource();

        foreach (var token in InlineEditSourceTokens)
        {
            Assert.Contains(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReactSourceRemovesAmbiguousBottomBindingEditor()
    {
        var source = ReadSource();

        foreach (var token in RemovedBottomEditorTokens)
        {
            Assert.DoesNotContain(token, source, StringComparison.Ordinal);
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
            "InputActionsTool.jsx"));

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

    private static string BuiltInDirectory => Path.Combine(RepositoryRoot, "Engine.Frontend", "tools", "builtins");
}
