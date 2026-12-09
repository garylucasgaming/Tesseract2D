using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the P3 Shader Parameters frontend: the shared typed editor
/// (ShaderParameterEditor.jsx) is reused by BOTH the Inspector's dedicated
/// section and the JuiceFX tool's PARAMETERS panel, the section drives the
/// shader.params.* commands, and the legacy Color/Strength fields hide while
/// a same-named parameter exists.
/// </summary>
public class ShaderParamsBundleTests
{
    [Fact]
    public void SharedEditorExposesControlEditorAndInspectorSection()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ShaderParameterEditor.jsx"));

        Assert.Contains("export function ShaderParameterControl(", source, StringComparison.Ordinal);
        Assert.Contains("export default function ShaderParameterEditor(", source, StringComparison.Ordinal);
        Assert.Contains("export function ShaderParametersSection(", source, StringComparison.Ordinal);

        // One value contract: hex strings for colors, arrays for vectors,
        // numbers for float/int, booleans for bool, asset keys for textures.
        Assert.Contains("AXIS_COUNT", source, StringComparison.Ordinal);
        Assert.Contains("toHexColor", source, StringComparison.Ordinal);
        Assert.Contains("hexToRgba", source, StringComparison.Ordinal);
        // The section drives the backend commands and reports shadowed legacy fields.
        Assert.Contains("sendCommand('shader.params.get'", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('shader.params.describe'", source, StringComparison.Ordinal);
        Assert.Contains("sendCommand('shader.params.set'", source, StringComparison.Ordinal);
        Assert.Contains("onLegacyShadowNames", source, StringComparison.Ordinal);
        // Float slider bounds from the annotation's min/max.
        Assert.Contains("type=\"range\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorHostsTheDedicatedShaderParametersSection()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "InspectorTool.jsx"));

        Assert.Contains("import ShaderParametersSection from './ShaderParameterEditor.jsx'", source, StringComparison.Ordinal);
        Assert.Contains("isShaderCard", source, StringComparison.Ordinal);
        Assert.Contains("<ShaderParametersSection", source, StringComparison.Ordinal);
        Assert.Contains("shaderParamShadow", source, StringComparison.Ordinal);
        // Legacy fields are hidden (not removed from storage) while shadowed.
        Assert.Contains("shadowedLegacyFields", source, StringComparison.Ordinal);
    }

    [Fact]
    public void JuiceFxToolReusesTheSharedControlForParamNodeDefaults()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ShaderFxTool.jsx"));

        Assert.Contains("import { ShaderParameterControl } from './ShaderParameterEditor.jsx'", source, StringComparison.Ordinal);
        Assert.Contains("paramNodeKind", source, StringComparison.Ordinal);
        Assert.Contains("<ShaderParameterControl", source, StringComparison.Ordinal);
        // Only the param-node default is routed through the shared control;
        // the generic node property widgets stay in place.
        Assert.Contains("property.id === 'default' && sharedKind", source, StringComparison.Ordinal);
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
