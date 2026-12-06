using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the CurveEditor tool: its ToolHost body registration, the three
/// <c>curve.*</c> commands it dispatches, and the manifest/README contracts.
/// </summary>
public class CurveBundleTests
{
    [Fact]
    public void ToolHostRegistersTheCurveEditorBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("'curve-editor': CurveEditorTool", host, StringComparison.Ordinal);
        Assert.Contains("import CurveEditorTool from './CurveEditorTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void CurveEditorSourceWiresAllThreeCurveCommands()
    {
        var source = ReadCurveEditorSource();

        foreach (var commandId in new[]
                 {
                     "curve.list",
                     "curve.get",
                     "curve.save",
                 })
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        // Saving never mutates the scene: only asset files and ProjectFilesChanged.
        Assert.Contains("SELF_SOURCES = new Set(['curve.save'])", source, StringComparison.Ordinal);
    }

    [Fact]
    public void CurveEditorSourceMirrorsEngineEvaluationAndKeyInteraction()
    {
        var source = ReadCurveEditorSource();
        var math = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "curveMath.js"));

        // The live preview must mirror Engine's Curve.Evaluate. The mirror now
        // lives in curveMath.js, shared with the inspector preview; the editor
        // imports it rather than re-deriving the Hermite math.
        Assert.Contains("import { evaluateCurve } from '../curveMath.js'", source, StringComparison.Ordinal);
        Assert.Contains("const evaluate = evaluateCurve", source, StringComparison.Ordinal);
        Assert.Contains("function evaluateCurve(", math, StringComparison.Ordinal);
        Assert.Contains("monotoneTangents", math, StringComparison.Ordinal);
        Assert.Contains("smoothTangents", math, StringComparison.Ordinal);

        // Keys drag on the pointer, double-click adds one.
        Assert.Contains("onPointerMove={onPointerMove}", source, StringComparison.Ordinal);
        Assert.Contains("onDoubleClick={addKeyAt}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void CurveEditorManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "curve-editor", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "curve-editor", "README.md"));

        foreach (var commandId in new[]
                 {
                     "curve.list",
                     "curve.get",
                     "curve.save",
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
    public void InspectorCurveWidgetBranchesRenderPickerAndToolLink()
    {
        var source = ReadComponent("InspectorTool.jsx");

        // The [Curve] widget branch and the generic curve-key picker list.
        Assert.Contains("field.widget === 'curve'", source, StringComparison.Ordinal);
        Assert.Contains("'inspector-curve-keys'", source, StringComparison.Ordinal);
        Assert.Contains("assetType: 'curve'", source, StringComparison.Ordinal);
        Assert.Contains("tools.open', { id: 'curve-editor' }", source, StringComparison.Ordinal);
    }

    private static string ReadCurveEditorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "CurveEditorTool.jsx"));

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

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
