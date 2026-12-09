using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the ShaderComponent inspector path: the [AssetRef(typeof(Effect))]
/// picker (CLR type name to datalist id, assets.keys fetch, datalist options),
/// the colorPicker swatch, and the vector4 round-trip kind.
/// </summary>
public class ShaderBundleTests
{
    [Fact]
    public void InspectorEffectPickerMapsClrTypeAndFetchesEffectKeys()
    {
        var source = ReadComponent("InspectorTool.jsx");

        // [AssetRef(typeof(Effect))] emits "Microsoft.Xna.Framework.Graphics.Effect";
        // the picker maps it to the effect datalist (after the SoundEffect audio
        // match, which also contains "Effect").
        Assert.Contains("assetType.includes('Effect')", source, StringComparison.Ordinal);
        Assert.Contains("'inspector-effect-keys'", source, StringComparison.Ordinal);
        Assert.Contains("assetType: 'effect'", source, StringComparison.Ordinal);
        Assert.Contains("assetKeys?.effects", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorColorPickerSwatchEditsVector4Token()
    {
        var source = ReadComponent("InspectorTool.jsx");

        // ShaderComponent.Color is a Vector4 with [ColorPicker]; the swatch
        // commits the same 'r,g,b,a' token the backend vector4 kind parses.
        Assert.Contains("field.widget === 'colorPicker'", source, StringComparison.Ordinal);
        Assert.Contains("hexFromDrafts", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorVector4KindRendersFourAxes()
    {
        var source = ReadComponent("InspectorTool.jsx");

        Assert.Contains("field.kind === 'vector4' ? 4", source, StringComparison.Ordinal);
    }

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
