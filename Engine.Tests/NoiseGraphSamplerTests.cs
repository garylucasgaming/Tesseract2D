using Engine.Core.ECS.Components;
using Engine.Core.Noise;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Sanity tests for the Phase 5 runtime consumption path (NOISE_PLAN Phase 6):
/// <see cref="NoiseGraphSampler"/> fast/graph path consistency and
/// <see cref="NoiseComponent"/> forgiving-failure behavior. Test assets live
/// under the OS temp folder — never in the repo or the user's saved projects.
/// </summary>
public class NoiseGraphSamplerTests : IDisposable
{
    private readonly string _tempRoot;

    public NoiseGraphSamplerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "t2d-noise-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // --- graph builders -----------------------------------------------------

    private static NodePort Port(string id, NodePortDirection direction, bool required = false) => new()
    {
        Id = id,
        Name = id.ToUpperInvariant(),
        Type = "data:number",
        Direction = direction,
        Required = required,
    };

    private static GraphNode PerlinSource(string id, int seed, float frequency, bool withZ = true)
    {
        var node = new GraphNode { Id = id, TypeId = "noise.perlin" };
        node.Properties["seed"] = seed;
        node.Properties["frequency"] = frequency;
        node.Inputs.Add(Port("x", NodePortDirection.Input, required: true));
        node.Inputs.Add(Port("y", NodePortDirection.Input, required: true));
        if (withZ)
            node.Inputs.Add(Port("z", NodePortDirection.Input));
        node.Outputs.Add(Port("value", NodePortDirection.Output));
        return node;
    }

    private static GraphNode RemapRoot()
    {
        var node = new GraphNode { Id = "remap1", TypeId = "noise.remap" };
        node.Properties["inMin"] = -1f;
        node.Properties["inMax"] = 1f;
        node.Properties["outMin"] = -1f;
        node.Properties["outMax"] = 1f;
        node.Inputs.Add(Port("value", NodePortDirection.Input, required: true));
        node.Outputs.Add(Port("value", NodePortDirection.Output));
        return node;
    }

    /// <summary>Primitive root — takes the compiled fast path.</summary>
    private static NodeGraph BuildFastPathGraph()
    {
        var graph = new NodeGraph { Name = "fast" };
        graph.Nodes.Add(PerlinSource("perlin1", 1337, 0.05f));
        return graph;
    }

    /// <summary>The same perlin source under a remap root — non-primitive root,
    /// so every call walks the graph path with injected coordinates.</summary>
    private static NodeGraph BuildGraphPathGraph()
    {
        var graph = new NodeGraph { Name = "graph-path" };
        graph.Nodes.Add(PerlinSource("perlin1", 1337, 0.05f));
        graph.Nodes.Add(RemapRoot());
        graph.Edges.Add(new GraphEdge { FromNode = "perlin1", FromPort = "value", ToNode = "remap1", ToPort = "value" });
        return graph;
    }

    private static NodeGraph BuildWhiteGraph()
    {
        var graph = new NodeGraph { Name = "white" };
        var white = new GraphNode { Id = "white1", TypeId = "noise.white" };
        white.Properties["seed"] = 5;
        white.Inputs.Add(Port("x", NodePortDirection.Input));
        white.Inputs.Add(Port("y", NodePortDirection.Input));
        white.Inputs.Add(Port("z", NodePortDirection.Input));
        white.Outputs.Add(Port("value", NodePortDirection.Output));
        graph.Nodes.Add(white);
        return graph;
    }

    private static EngineContext NewProjectContext()
    {
        var root = Path.Combine(Path.GetTempPath(), "t2d-noise-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Content", "Assets", "Noises"));
        return new EngineContext { CurrentProjectRoot = root };
    }

    // --- fast path vs graph path ----------------------------------------------

    [Fact]
    public void FastPathMatchesDirectSampler_BitIdentically()
    {
        var sampler = new NoiseGraphSampler(BuildFastPathGraph());
        var direct = Noise.Create(NoiseType.Perlin, 1337, 0.05f);

        Assert.Equal(direct.Sample(17f, -9f), sampler.Sample(17f, -9f));
        Assert.Equal(direct.Sample(3.5f, 11.25f, 2.5f), sampler.Sample(3.5f, 11.25f, 2.5f));
        Assert.Equal(direct.Sample01(17f, -9f), sampler.Sample01(17f, -9f));
    }

    [Fact]
    public void GraphPathMatchesFastPath_AcrossSamplingGrid()
    {
        var fast = new NoiseGraphSampler(BuildFastPathGraph());
        var graph = new NoiseGraphSampler(BuildGraphPathGraph());

        for (var i = 0; i < 8; i++)
        {
            var x = i * 7.25f - 20f;
            var y = -i * 3.5f + 11f;

            Assert.True(Math.Abs(fast.Sample(x, y) - graph.Sample(x, y)) < 1e-6f,
                $"2D mismatch at ({x}, {y}).");
            Assert.True(Math.Abs(fast.Sample01(x, y) - graph.Sample01(x, y)) < 1e-6f,
                $"2D 01-flavor mismatch at ({x}, {y}).");

            var z = i * 0.75f;
            Assert.True(Math.Abs(fast.Sample(x, y, z) - graph.Sample(x, y, z)) < 1e-6f,
                $"3D mismatch at ({x}, {y}, {z}).");
            Assert.True(Math.Abs(fast.Sample01(x, y, z) - graph.Sample01(x, y, z)) < 1e-6f,
                $"3D 01-flavor mismatch at ({x}, {y}, {z}).");
        }
    }

    [Fact]
    public void GraphPathMatchesGoldenCapturedVectors()
    {
        // Captured: remap-root graph (perlin seed 1337 freq 0.05 → identity remap).
        // The identity remap loses a few low bits vs the raw sampler, so this
        // also pins the whole graph-path pipeline (injection + evaluation).
        var sampler = new NoiseGraphSampler(BuildGraphPathGraph());
        Assert.Equal(-0.38059175f, sampler.Sample(17f, -9f));
        Assert.Equal(-0.07024902f, sampler.Sample(17f, -9f, 2.5f));
    }

    [Fact]
    public void WhiteRootFastPathMatchesGoldenCapturedVectors()
    {
        var sampler = new NoiseGraphSampler(BuildWhiteGraph());
        Assert.Equal(0.60563767f, sampler.Sample(3.25f, 1.75f));
        Assert.Equal(-0.28682226f, sampler.Sample(3.25f, 1.75f, 2f));
        Assert.Equal(0.80281883f, sampler.Sample01(3.25f, 1.75f));
    }

    [Fact]
    public void ConnectedCoordinateInputDefeatsFastPath_AndGraphPathStillEvaluates()
    {
        // perlin.x wired to a math.add whose a/b inputs read as 0 when
        // unconnected: the root keeps its type, but the connected x input means
        // the sampler must fall back to the graph path and sample at x = 0.
        var graph = BuildFastPathGraph();
        var add = new GraphNode { Id = "add1", TypeId = "math.add" };
        add.Inputs.Add(Port("a", NodePortDirection.Input));
        add.Inputs.Add(Port("b", NodePortDirection.Input));
        add.Outputs.Add(Port("value", NodePortDirection.Output));
        graph.Nodes.Add(add);
        graph.Edges.Add(new GraphEdge { FromNode = "add1", FromPort = "value", ToNode = "perlin1", ToPort = "x" });

        var sampler = new NoiseGraphSampler(graph);
        var expected = Noise.Create(NoiseType.Perlin, 1337, 0.05f).Sample(0f, -9f);
        Assert.True(Math.Abs(expected - sampler.Sample(17f, -9f)) < 1e-6f);
        Assert.NotEqual(-0.38059178f, sampler.Sample(17f, -9f)); // not the open-x fast-path value
    }

    [Fact]
    public void RepeatedCalls_AreDeterministic()
    {
        foreach (var graph in new[] { BuildFastPathGraph(), BuildGraphPathGraph(), BuildWhiteGraph() })
        {
            var sampler = new NoiseGraphSampler(graph);
            for (var i = 0; i < 8; i++)
            {
                var x = i * 4.5f;
                var y = -i * 2.5f;
                var z = i * 0.5f;

                Assert.Equal(sampler.Sample(x, y), sampler.Sample(x, y));
                Assert.Equal(sampler.Sample01(x, y, z), sampler.Sample01(x, y, z));
            }
        }
    }

    [Fact]
    public void Constructor_RejectsGraphWithoutRootOutput()
    {
        var graph = BuildFastPathGraph();
        graph.Edges.Add(new GraphEdge { FromNode = "perlin1", FromPort = "value", ToNode = "perlin1", ToPort = "x" });
        Assert.Throws<InvalidOperationException>(() => new NoiseGraphSampler(graph));
    }

    // --- per-node fractal -------------------------------------------------------

    /// <summary>Primitive source root carrying per-node fractal properties.</summary>
    private static GraphNode FractalSource(string id, int seed, float frequency, string fractal,
        int octaves, float lacunarity, float gain, float weightedStrength = 0f, float pingPongStrength = 2f)
    {
        var node = PerlinSource(id, seed, frequency);
        node.Properties["fractal"] = fractal;
        node.Properties["octaves"] = octaves;
        node.Properties["lacunarity"] = lacunarity;
        node.Properties["gain"] = gain;
        node.Properties["weightedStrength"] = weightedStrength;
        node.Properties["pingPongStrength"] = pingPongStrength;
        return node;
    }

    [Fact]
    public void PerNodeFractal_FastPathMatchesDirectSampler_BitIdentically()
    {
        var graph = new NodeGraph { Name = "fractal-fast" };
        graph.Nodes.Add(FractalSource("perlin1", 1337, 0.05f, "fbm", octaves: 4, lacunarity: 2.25f, gain: 0.45f));
        var sampler = new NoiseGraphSampler(graph);
        var direct = Noise.Create(NoiseType.Perlin, 1337, 0.05f).WithFbm(4, 2.25f, 0.45f);

        Assert.Equal(direct.Sample(17f, -9f), sampler.Sample(17f, -9f));
        Assert.Equal(direct.Sample(3.5f, 11.25f, 2.5f), sampler.Sample(3.5f, 11.25f, 2.5f));
        Assert.Equal(direct.Sample01(17f, -9f), sampler.Sample01(17f, -9f));
    }

    [Fact]
    public void PerNodeFractal_MatchesNoiseFbmNode_AcrossSamplingGrid()
    {
        // A perlin source with fractal=fbm must sample identically to the
        // dedicated noise.fbm node with the same underlying type and params.
        var perNode = new NodeGraph { Name = "per-node-fbm" };
        perNode.Nodes.Add(FractalSource("perlin1", 7, 0.04f, "fbm", octaves: 5, lacunarity: 2f, gain: 0.5f));

        var fbmNode = new GraphNode { Id = "fbm1", TypeId = "noise.fbm" };
        fbmNode.Properties["type"] = "perlin";
        fbmNode.Properties["seed"] = 7;
        fbmNode.Properties["frequency"] = 0.04f;
        fbmNode.Properties["octaves"] = 5;
        fbmNode.Properties["lacunarity"] = 2f;
        fbmNode.Properties["gain"] = 0.5f;
        fbmNode.Inputs.Add(Port("x", NodePortDirection.Input, required: true));
        fbmNode.Inputs.Add(Port("y", NodePortDirection.Input, required: true));
        fbmNode.Inputs.Add(Port("z", NodePortDirection.Input));
        fbmNode.Outputs.Add(Port("value", NodePortDirection.Output));
        var viaFbmNode = new NodeGraph { Name = "via-fbm-node" };
        viaFbmNode.Nodes.Add(fbmNode);

        var a = new NoiseGraphSampler(perNode);
        var b = new NoiseGraphSampler(viaFbmNode);
        for (var i = 0; i < 6; i++)
        {
            var x = i * 5.5f - 12f;
            var y = -i * 2.75f + 8f;
            var z = i * 0.5f;
            Assert.Equal(b.Sample(x, y), a.Sample(x, y));
            Assert.Equal(b.Sample01(x, y, z), a.Sample01(x, y, z));
        }
    }

    [Fact]
    public void PerNodeFractal_RidgedAndPingPong_MatchDirectChains()
    {
        var ridgedGraph = new NodeGraph { Name = "ridged" };
        ridgedGraph.Nodes.Add(FractalSource("perlin1", 42, 0.03f, "ridged", octaves: 3, lacunarity: 2f, gain: 0.6f));
        var ridged = new NoiseGraphSampler(ridgedGraph);
        var ridgedDirect = Noise.Create(NoiseType.Perlin, 42, 0.03f).WithRidged(3, 2f, 0.6f);
        Assert.Equal(ridgedDirect.Sample(11f, -4f), ridged.Sample(11f, -4f));

        var pingPongGraph = new NodeGraph { Name = "pingpong" };
        pingPongGraph.Nodes.Add(FractalSource("perlin1", 42, 0.03f, "pingpong", octaves: 2, lacunarity: 3f, gain: 0.5f, weightedStrength: 0.25f, pingPongStrength: 3f));
        var pingPong = new NoiseGraphSampler(pingPongGraph);
        var pingPongDirect = Noise.Create(NoiseType.Perlin, 42, 0.03f).WithPingPong(2, 3f, 0.5f, 0.25f, 3f);
        Assert.Equal(pingPongDirect.Sample(11f, -4f), pingPong.Sample(11f, -4f));
        Assert.Equal(pingPongDirect.Sample01(11f, -4f, 1.5f), pingPong.Sample01(11f, -4f, 1.5f));
    }

    [Fact]
    public void PerNodeFractal_GraphPathMatchesFastPath()
    {
        // Same fractal source as root (fast path) and under a remap root
        // (graph path) — the two routes must agree.
        var fastGraph = new NodeGraph { Name = "fractal-fast" };
        fastGraph.Nodes.Add(FractalSource("perlin1", 1337, 0.05f, "fbm", octaves: 4, lacunarity: 2.25f, gain: 0.45f));
        var graphGraph = new NodeGraph { Name = "fractal-graph" };
        graphGraph.Nodes.Add(FractalSource("perlin1", 1337, 0.05f, "fbm", octaves: 4, lacunarity: 2.25f, gain: 0.45f));
        graphGraph.Nodes.Add(RemapRoot());
        graphGraph.Edges.Add(new GraphEdge { FromNode = "perlin1", FromPort = "value", ToNode = "remap1", ToPort = "value" });

        var fast = new NoiseGraphSampler(fastGraph);
        var graph = new NoiseGraphSampler(graphGraph);
        for (var i = 0; i < 5; i++)
        {
            var x = i * 6.5f - 15f;
            var y = -i * 4.25f + 9f;
            Assert.True(Math.Abs(fast.Sample(x, y) - graph.Sample(x, y)) < 1e-6f);
            Assert.True(Math.Abs(fast.Sample01(x, y) - graph.Sample01(x, y)) < 1e-6f);
        }
    }

    // --- per-node amplitude -------------------------------------------------------

    [Fact]
    public void Amplitude_ScalesRawOutput_BitIdentically()
    {
        var graph = new NodeGraph { Name = "amplitude-2" };
        var node = PerlinSource("perlin1", 1337, 0.05f);
        node.Properties["amplitude"] = 2f;
        graph.Nodes.Add(node);
        var sampler = new NoiseGraphSampler(graph);
        var direct = Noise.Create(NoiseType.Perlin, 1337, 0.05f);

        Assert.Equal(direct.Sample(17f, -9f) * 2f, sampler.Sample(17f, -9f));
        Assert.Equal(direct.Sample(3.5f, 11.25f, 2.5f) * 2f, sampler.Sample(3.5f, 11.25f, 2.5f));
    }

    [Fact]
    public void Amplitude_NormalizedClampsToUnitInterval()
    {
        var graph = new NodeGraph { Name = "amplitude-3" };
        var node = PerlinSource("perlin1", 1337, 0.05f);
        node.Properties["amplitude"] = 3f;
        graph.Nodes.Add(node);
        var sampler = new NoiseGraphSampler(graph);
        var direct = Noise.Create(NoiseType.Perlin, 1337, 0.05f);

        for (var i = 0; i < 8; i++)
        {
            var x = i * 5.5f - 15f;
            var y = -i * 3.25f + 7f;
            var raw = direct.Sample(x, y) * 3f;
            var expected = Math.Clamp((raw + 1f) * 0.5f, 0f, 1f);
            var value = sampler.Sample01(x, y);
            Assert.True(Math.Abs(expected - value) < 1e-6f, $"mismatch at ({x}, {y}): {expected} vs {value}");
            Assert.InRange(value, 0f, 1f);
        }
    }

    [Fact]
    public void Amplitude_GraphPathMatchesFastPath()
    {
        var fastGraph = new NodeGraph { Name = "amp-fast" };
        var fastNode = FractalSource("perlin1", 1337, 0.05f, "fbm", octaves: 3, lacunarity: 2f, gain: 0.5f);
        fastNode.Properties["amplitude"] = 2.5f;
        fastGraph.Nodes.Add(fastNode);

        var graphGraph = new NodeGraph { Name = "amp-graph" };
        var graphNode = FractalSource("perlin1", 1337, 0.05f, "fbm", octaves: 3, lacunarity: 2f, gain: 0.5f);
        graphNode.Properties["amplitude"] = 2.5f;
        graphGraph.Nodes.Add(graphNode);
        graphGraph.Nodes.Add(RemapRoot());
        graphGraph.Edges.Add(new GraphEdge { FromNode = "perlin1", FromPort = "value", ToNode = "remap1", ToPort = "value" });

        var fast = new NoiseGraphSampler(fastGraph);
        var graph = new NoiseGraphSampler(graphGraph);
        Assert.Equal(fast.Sample(11f, -4f), graph.Sample(11f, -4f));
        Assert.Equal(fast.Sample01(11f, -4f, 1.5f), graph.Sample01(11f, -4f, 1.5f));
    }

    [Fact]
    public void Amplitude_DefaultOne_PreservesGoldenValues()
    {
        // Amplitude is new — without it (default 1) every existing golden
        // value must be untouched.
        var graph = new NodeGraph { Name = "amp-default" };
        graph.Nodes.Add(PerlinSource("perlin1", 1337, 0.05f));
        var sampler = new NoiseGraphSampler(graph);
        Assert.Equal(-0.38059178f, sampler.Sample(17f, -9f));
        Assert.Equal(-0.070249006f, sampler.Sample(17f, -9f, 2.5f));
    }

    // --- NoiseComponent -------------------------------------------------------

    [Fact]
    public void TryGetSampler_WithEmptyPath_ReturnsFalseWithoutThrowing()
    {
        var component = new NoiseComponent();
        Assert.False(component.TryGetSampler(out var sampler));
        Assert.Null(sampler);
        Assert.Equal(0.5f, component.Sample01(1f, 2f, fallback: 0.5f));
    }

    [Fact]
    public void TryGetSampler_WithUnresolvableKey_ReturnsFalseWithoutThrowing()
    {
        var context = NewProjectContext();
        var component = new NoiseComponent { NoisePath = "worldgen/missing" };

        Assert.False(component.TryGetSampler(out var sampler, context));
        Assert.Null(sampler);
        Assert.Equal(0.25f, component.Sample01(1f, 2f, 3f, fallback: 0.25f, context));
    }

    [Fact]
    public void TryGetSampler_WithValidAsset_CompilesAndSamples()
    {
        var context = NewProjectContext();
        var graph = BuildFastPathGraph();
        graph.Name = "height";
        NoiseGraphSerializer.Save(graph, Path.Combine(context.NoisesPath, "height.noise"));

        var component = new NoiseComponent { NoisePath = "height" };
        Assert.True(component.TryGetSampler(out var sampler, context));
        Assert.NotNull(sampler);

        var expected = new NoiseGraphSampler(BuildFastPathGraph()).Sample01(17f, -9f);
        Assert.Equal(expected, component.Sample01(17f, -9f, context: context));
        Assert.InRange(component.Sample01(17f, -9f, 2.5f, context: context), 0f, 1f);

        // Repeated resolution must stay deterministic (fresh compile each call).
        Assert.Equal(component.Sample01(17f, -9f, context: context), component.Sample01(17f, -9f, context: context));
    }
}
