using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Xunit;

namespace Engine.Tests;

public sealed class AssetManagerTests
{
    [Fact]
    public void GetAbsolutePhysicalPathMatchesBuiltContentLayout()
    {
        var root = Path.Combine(Path.GetTempPath(), "t2d-assetman-" + Guid.NewGuid().ToString("N"));
        var context = new EngineContext { CurrentProjectRoot = root };

        // Built XNB layout is <contentRoot>/Bin/Content/<subfolder>/<key>.xnb
        // (ContentManager root = ProjectPaths.GetContentRuntimeRoot). There is
        // no extra "Assets" segment in the built output.
        Assert.Equal(
            Path.Combine(root, "Content", "Bin", "Content", "Textures", "Enemies", "goblin.xnb"),
            AssetManager.GetAbsolutePhysicalPath("Enemies/goblin", AssetType.Texture, context));
        Assert.Equal(
            Path.Combine(root, "Content", "Bin", "Content", "Effects", "lighting.xnb"),
            AssetManager.GetAbsolutePhysicalPath("lighting.fx", AssetType.Effect, context));
    }

    [Fact]
    public void GetAbsolutePhysicalPathEmptyKeyReturnsEmpty()
    {
        Assert.Equal(string.Empty, AssetManager.GetAbsolutePhysicalPath(string.Empty, AssetType.Texture));
    }
}
