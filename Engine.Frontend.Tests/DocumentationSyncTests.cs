using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Source-contract guard for the 2026-11-29 viewport gizmos/tools-bar docs sync.
/// These read the docs as source of truth because no Markdown renderer is available
/// in this test project; they fail until each documented contract is corrected.
/// </summary>
public sealed class DocumentationSyncTests
{
    private const string SpecPath = "docs/superpowers/specs/2026-11-29-viewport-gizmos-and-tools-bar-design.md";
    private const string PlanPath = "docs/superpowers/plans/2026-11-29-viewport-gizmos-and-tools-bar.md";

    private const string PlayStopContract = "Play saves the canonical scene and Stop reloads it";
    private const string TilePaintGateContract =
        "Tile painting requires Tile Paint mode, an open Tilemap tool, and the paint toggle on";
    private const string GizmoContract = "selection overlays and draggable gizmos";

    private static readonly string[] SyncedDocs =
    {
        "docs/00-status-and-scope.md",
        "docs/08-react-editor-boundary.md",
        "docs/10-known-issues.md",
        "docs/12-future-roadmap.md",
        "docs/14-alpha-todo.md",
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
    public void SpecStatusRecordsApprovedAndImplemented()
    {
        Assert.Contains("**Status:** Approved · Implemented", ReadDoc(SpecPath), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryPlanTaskCheckboxIsChecked()
    {
        var plan = ReadDoc(PlanPath);
        var uncheckedSteps = Regex.Matches(plan, @"^- \[ \] \*\*Step", RegexOptions.Multiline);
        var checkedSteps = Regex.Matches(plan, @"^- \[x\] \*\*Step", RegexOptions.Multiline);

        Assert.Empty(uncheckedSteps.Select(match => match.Value));
        Assert.Equal(30, checkedSteps.Count);
    }

    [Fact]
    public void DocsNoLongerClaimViewportGizmosOrToolsAreAbsent()
    {
        foreach (var relativePath in SyncedDocs)
        {
            var text = ReadDoc(relativePath);
            foreach (var staleClaim in StaleGizmoClaims)
            {
                Assert.DoesNotContain(staleClaim, text, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Contains("Viewport Tools bar", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(GizmoContract, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DocsStateCanonicalSaveOnPlayAndReloadOnStop()
    {
        foreach (var relativePath in SyncedDocs)
        {
            var text = ReadDoc(relativePath);
            Assert.Contains(PlayStopContract, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DocsStateTheThreeTermTilePaintGate()
    {
        foreach (var relativePath in SyncedDocs)
        {
            Assert.Contains(TilePaintGateContract, ReadDoc(relativePath), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DocsDocumentAutomatedRenderSmokeAndSourceContractOnlySuite()
    {
        foreach (var relativePath in SyncedDocs)
        {
            var text = ReadDoc(relativePath);
            Assert.Contains("automated render smoke", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("C# frontend suite is source-contract only", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void AlphaTodoKeepsA12BlockedByManualGates()
    {
        var alpha = ReadDoc("docs/14-alpha-todo.md");
        Assert.Contains("[ ] A12 — Content and Alpha v1 acceptance gate", alpha, StringComparison.Ordinal);
        Assert.Contains("A12 remains blocked by manual", alpha, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadDoc(string relativePath)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    }
}
