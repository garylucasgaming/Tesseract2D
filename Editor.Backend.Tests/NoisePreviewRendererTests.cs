using Editor.Backend.Graphs;
using Engine.Core.Runtime;
using System;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Smoke tests for the Phase 4 <c>.noise</c> preview rasterizer (NOISE_PLAN
/// Phase 6): valid grayscale PNG structure, deterministic re-render, and
/// non-flat output for a small sample graph rendered in code.
/// </summary>
public class NoisePreviewRendererTests
{
    private static ReadOnlySpan<byte> PngSignature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private static NoisePreviewParams Params(NoisePreviewMode mode) => new(
        mode,
        Width: 64,
        Height: 64,
        Span: 64f,
        Z: 2f,
        ZMin: 0f,
        ZMax: 7f,
        Slices: 6,
        FogAlpha: 0.45f);

    /// <summary>Perlin source → remap root; coordinates hang unconnected so the
    /// preview's per-pixel coordinate injection reaches the source.</summary>
    private static NodeGraph BuildSampleGraph()
    {
        var graph = new NodeGraph { Name = "preview-smoke" };

        var perlin = new GraphNode { Id = "perlin1", TypeId = "noise.perlin" };
        perlin.Properties["seed"] = 7;
        perlin.Properties["frequency"] = 0.05f;
        perlin.Properties["normalized"] = true;
        perlin.Inputs.Add(new NodePort { Id = "x", Name = "X", Type = "data:number", Direction = NodePortDirection.Input, Required = true });
        perlin.Inputs.Add(new NodePort { Id = "y", Name = "Y", Type = "data:number", Direction = NodePortDirection.Input, Required = true });
        perlin.Inputs.Add(new NodePort { Id = "z", Name = "Z", Type = "data:number", Direction = NodePortDirection.Input });
        perlin.Outputs.Add(new NodePort { Id = "value", Name = "Value", Type = "data:number", Direction = NodePortDirection.Output });

        var remap = new GraphNode { Id = "remap1", TypeId = "noise.remap" };
        remap.Properties["inMin"] = -1f;
        remap.Properties["inMax"] = 1f;
        remap.Properties["outMin"] = 0f;
        remap.Properties["outMax"] = 1f;
        remap.Inputs.Add(new NodePort { Id = "value", Name = "Value", Type = "data:number", Direction = NodePortDirection.Input, Required = true });
        remap.Outputs.Add(new NodePort { Id = "value", Name = "Value", Type = "data:number", Direction = NodePortDirection.Output });

        graph.Nodes.Add(perlin);
        graph.Nodes.Add(remap);
        graph.Edges.Add(new GraphEdge { FromNode = "perlin1", FromPort = "value", ToNode = "remap1", ToPort = "value" });
        return graph;
    }

    private static void AssertValidGrayscalePng(NoisePreviewRaster raster, string label)
    {
        Assert.True(raster.PngBytes.AsSpan(0, 8).SequenceEqual(PngSignature),
            $"{label}: bad PNG signature.");

        // IHDR: big-endian width/height at offsets 16..23, bit depth + color type at 24/25.
        var width = (raster.PngBytes[16] << 24) | (raster.PngBytes[17] << 16) | (raster.PngBytes[18] << 8) | raster.PngBytes[19];
        var height = (raster.PngBytes[20] << 24) | (raster.PngBytes[21] << 16) | (raster.PngBytes[22] << 8) | raster.PngBytes[23];
        Assert.Equal(raster.Width, width);
        Assert.Equal(raster.Height, height);
        Assert.Equal(8, raster.PngBytes[24]); // bit depth
        Assert.Equal(0, raster.PngBytes[25]); // color type: grayscale
    }

    [Fact]
    public void RenderAllModes_ProducesValidGrayscalePng()
    {
        foreach (var mode in new[] { NoisePreviewMode.Slice2D, NoisePreviewMode.Slice3D, NoisePreviewMode.Fog })
        {
            var raster = NoisePreviewRenderer.Render(BuildSampleGraph(), Params(mode));
            Assert.Equal(64, raster.Width);
            Assert.Equal(64, raster.Height);
            Assert.NotEmpty(raster.PngBytes);
            AssertValidGrayscalePng(raster, mode.ToString());
        }
    }

    [Fact]
    public void Render_IsDeterministicByteIdentical()
    {
        foreach (var mode in new[] { NoisePreviewMode.Slice2D, NoisePreviewMode.Slice3D, NoisePreviewMode.Fog })
        {
            var first = NoisePreviewRenderer.Render(BuildSampleGraph(), Params(mode));
            var second = NoisePreviewRenderer.Render(BuildSampleGraph(), Params(mode));
            Assert.True(first.PngBytes.AsSpan().SequenceEqual(second.PngBytes),
                $"{mode}: preview re-render is not byte-identical.");
        }
    }

    [Fact]
    public void RenderSlice2D_IsNotFlat_CoordinateInjectionReachesSource()
    {
        var raster = NoisePreviewRenderer.Render(BuildSampleGraph(), Params(NoisePreviewMode.Slice2D));

        Assert.True(raster.Max - raster.Min > 0.001f,
            "Perlin slice is flat — coordinate injection did not reach the source node.");
        Assert.InRange(raster.Min, 0f, 1f);
        Assert.InRange(raster.Max, 0f, 1f);
    }

    [Fact]
    public void RenderSlice3D_AndFog_AreNotFlat()
    {
        foreach (var mode in new[] { NoisePreviewMode.Slice3D, NoisePreviewMode.Fog })
        {
            var raster = NoisePreviewRenderer.Render(BuildSampleGraph(), Params(mode));
            Assert.True(raster.Max - raster.Min > 0.001f,
                $"{mode}: preview is flat — sampling did not vary across pixels.");
        }
    }

    [Fact]
    public void Render_RejectsGraphWithoutRootOutput()
    {
        var graph = BuildSampleGraph();
        // Rewire so the root output is consumed: no unconnected output remains.
        graph.Edges.Add(new GraphEdge { FromNode = "remap1", FromPort = "value", ToNode = "perlin1", ToPort = "x" });

        Assert.Throws<InvalidOperationException>(() =>
            NoisePreviewRenderer.Render(graph, Params(NoisePreviewMode.Slice2D)));
    }
}
