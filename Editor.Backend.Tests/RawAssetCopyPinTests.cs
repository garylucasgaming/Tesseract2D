using Engine.Content.Builder;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Content.Pipeline;
using MonoGame.Framework.Content.Pipeline.Builder;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Pins the BF20 raw-asset copy audit: every folder-scan raw data asset gets an
/// <c>IncludeCopy</c> wildcard rule in <see cref="DynamicBuilder"/>, generated
/// from the central <see cref="RawAssetExtensions"/> list, and lands in the
/// built game's content root (<c>Content/Bin/Content/...</c>) at its
/// Assets-relative path. Raw copy only — no XNB for these extensions; and
/// editor-only authoring sources (<c>.shaderfx</c>) never reach the output.
/// Runs the real builder over a scratch project once.
/// </summary>
public sealed class RawAssetCopyPinTests : IDisposable
{
    private static readonly (string Subfolder, string Extension)[] Cases =
    {
        ("Databases", ".database"),
        ("Spritesheets", ".sprsheet"),
        ("Scenes", ".scene"),
        ("Prefabs", ".prefab"),
        ("Graphs", ".graph"),
        ("Curves", ".curve"),
        ("Noises", ".noise"),
        ("Timelines", ".timeline"),
        ("AnimTrees", ".animtree"),
        ("TileRules", ".tilerules.yaml"),
        ("Shaders", ".shaderfx"), // editor-only authoring source: must NOT be copied
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"t2d-rawcopy-{Guid.NewGuid():N}");

    public RawAssetCopyPinTests()
    {
        var assets = Path.Combine(_root, "Content", "Assets");
        foreach (var (subfolder, extension) in Cases)
        {
            Directory.CreateDirectory(Path.Combine(assets, subfolder));
            File.WriteAllText(Path.Combine(assets, subfolder, "Sample" + extension), "raw");
        }

        new DynamicBuilder { Logger = new EngineContentLogger() }.Run(new ContentBuilderParams
        {
            Mode = ContentBuilderMode.Builder,
            WorkingDirectory = assets,
            SourceDirectory = assets,
            OutputDirectory = Path.Combine(_root, "Content", "Bin"),
            Platform = TargetPlatform.DesktopGL,
        });
    }

    [Fact]
    public void PatternListCoversTheCentralExtensionList()
    {
        var patterns = RawAssetExtensions.GetIncludeCopyPatterns().ToArray();

        Assert.Equal(RawAssetExtensions.Extensions.Count, patterns.Length);
        Assert.Equal(
            RawAssetExtensions.Extensions.Select(extension => "*" + extension),
            patterns);
    }

    [Fact]
    public void EveryRawDataAssetIsCopiedIntoTheBuiltContentRoot()
    {
        foreach (var (subfolder, extension) in Cases)
        {
            if (extension == ".shaderfx")
                continue;

            var copied = Path.Combine(_root, "Content", "Bin", "Content", subfolder, "Sample" + extension);
            Assert.True(
                File.Exists(copied),
                $"missing raw copy for '{extension}' under {copied}");
        }
    }

    [Fact]
    public void RawDataAssetsAreCopiedNotCompiled()
    {
        foreach (var (subfolder, extension) in Cases)
        {
            var xnb = Path.Combine(_root, "Content", "Bin", "Content", subfolder, "Sample.xnb");
            Assert.False(
                File.Exists(xnb),
                $"raw data asset '{extension}' must not be compiled to XNB ({xnb})");
        }
    }

    [Fact]
    public void ShaderFxAuthoringSourcesNeverReachTheBuiltContentRoot()
    {
        var stray = Directory
            .EnumerateFiles(Path.Combine(_root, "Content", "Bin"), "*", SearchOption.AllDirectories)
            .Where(path => path.Contains(".shaderfx", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Empty(stray);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
