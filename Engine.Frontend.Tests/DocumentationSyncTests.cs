using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source-contract guard for the canonical docs. Status lives in one place
/// (docs/00-status-and-scope.md); the Alpha queue owns A12 acceptance.
/// </summary>
public sealed class DocumentationSyncTests
{
    private const string CanonicalStatusPath = "docs/00-status-and-scope.md";
    private const string AlphaTodoPath = "docs/archive/14-alpha-todo.md";

    private static readonly string[] StatusDocs =
    {
        CanonicalStatusPath,
        "docs/08-react-editor-boundary.md",
        "docs/10-known-issues.md",
        AlphaTodoPath,
    };

    private static readonly string[] StaleGizmoClaims =
    {
        "gizmos/hit-testing",
        "viewport-side selection/gizmos",
        "Gizmos, selection hit-testing",
        "no gizmos, no transform tools",
        "gizmos and hit-testing overlays are still absent",
        "viewport selection/gizmo",
        "no Viewport Tools bar",
    };

    [Fact]
    public void CanonicalStatusDocRecordsLandedViewportContracts()
    {
        var doc = ReadDoc(CanonicalStatusPath);

        Assert.Contains("Viewport Tools bar", doc, StringComparison.Ordinal);
        Assert.Contains("selection gizmos", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("`Play()` saves the canonical scene", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("`Stop()` reloads it", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "Requires `TilePaint` mode + open `Tilemap` tool + paint toggle on",
            doc,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("react-dom/server` smoke", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("C# `Engine.Frontend.Tests` is source-contract only", doc, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AlphaTodoRecordsA12Accepted()
    {
        var alpha = ReadDoc(AlphaTodoPath);

        Assert.Contains("Content Gate (`A12`", alpha, StringComparison.Ordinal);
        Assert.Contains("accepted 2026-12-01", alpha, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("concurrency check accepted 2026-12-04", alpha, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusDocsDoNotClaimViewportGizmosOrToolsAreAbsent()
    {
        foreach (var relativePath in StatusDocs)
        {
            var text = ReadDoc(relativePath);
            foreach (var staleClaim in StaleGizmoClaims)
            {
                Assert.DoesNotContain(staleClaim, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void RelativeDocumentationLinksResolve()
    {
        var root = RepoRoot();

        foreach (var relativePath in DocumentationFiles(root))
        {
            var text = ReadDoc(relativePath);
            var directory = Path.GetDirectoryName(relativePath.Replace('/', Path.DirectorySeparatorChar)) ?? string.Empty;

            foreach (Match match in Regex.Matches(text, @"\]\(([^)]+)\)"))
            {
                var link = match.Groups[1].Value.Trim();
                if (link.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
                    link.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ||
                    link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                    link.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                var target = Uri.UnescapeDataString(link.Split('#')[0]);
                if (target.Length == 0)
                {
                    continue;
                }

                var full = Path.GetFullPath(
                    Path.Combine(root, directory, target.Replace('/', Path.DirectorySeparatorChar)));

                Assert.True(
                    File.Exists(full) || Directory.Exists(full),
                    $"{relativePath} has a broken link: {link}");
            }
        }
    }

    private static IEnumerable<string> DocumentationFiles(string root)
    {
        yield return "README.md";

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
        {
            yield return Path.GetRelativePath(root, file).Replace('\\', '/');
        }
    }

    private static string ReadDoc(string relativePath)
    {
        var root = RepoRoot();
        return File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static string RepoRoot()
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
