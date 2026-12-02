using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Pins the A32 live-refresh fix: the viewport gizmo dispatches under the
/// distinguishable "viewport.gizmo" source, and the Inspector's own-source filter
/// does not exclude transform command sources (the first cut filtered out every
/// TransformChanged event and the fix silently stopped working).
/// </summary>
public sealed class InspectorLiveRefreshContractTests
{
    [Fact]
    public void GizmoDispatchCarriesTheViewportGizmoSource()
    {
        var program = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "Program.cs"));

        Assert.Contains("Source: \"viewport.gizmo\"", program, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorOwnSourceFilterDoesNotExcludeTransformCommandSources()
    {
        var inspector = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "InspectorTool.jsx"));

        Assert.Contains("TransformChanged", inspector, StringComparison.Ordinal);
        Assert.DoesNotContain("transform.translate", inspector, StringComparison.Ordinal);
        Assert.DoesNotContain("transform.scale", inspector, StringComparison.Ordinal);
        Assert.DoesNotContain("transform.size", inspector, StringComparison.Ordinal);
    }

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
