using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Round-trip and contract tests for <see cref="NoiseGraphSerializer"/> and
/// <see cref="NoiseGraph"/> (NOISE_PLAN Phase 6). Test assets live under the
/// OS temp folder — never in the repo or the user's saved projects.
/// </summary>
public class NoiseGraphSerializerTests : IDisposable
{
    private readonly string _tempRoot;

    public NoiseGraphSerializerTests()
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

    private static GraphNode NoiseSource(string id, string typeId, int seed, float frequency)
    {
        var node = new GraphNode { Id = id, TypeId = typeId, X = id.Length * 10f, Y = -7f };
        node.Properties["seed"] = seed;
        node.Properties["frequency"] = frequency;
        node.Inputs.Add(Port("x", NodePortDirection.Input, required: true));
        node.Inputs.Add(Port("y", NodePortDirection.Input, required: true));
        node.Inputs.Add(Port("z", NodePortDirection.Input));
        node.Outputs.Add(Port("value", NodePortDirection.Output));
        return node;
    }

    private static GraphNode Remap(string id)
    {
        var node = new GraphNode { Id = id, TypeId = "noise.remap", X = 220f, Y = 0f };
        node.Properties["inMin"] = -1f;
        node.Properties["inMax"] = 1f;
        node.Properties["outMin"] = 0f;
        node.Properties["outMax"] = 1f;
        node.Inputs.Add(Port("value", NodePortDirection.Input, required: true));
        node.Outputs.Add(Port("value", NodePortDirection.Output));
        return node;
    }

    /// <summary>Perlin → remap; the remap is the single root output.</summary>
    private static NodeGraph BuildSamplerGraph(string name = "heightmap")
    {
        var graph = new NodeGraph { Name = name, DatabaseName = string.Empty };
        graph.Nodes.Add(NoiseSource("perlin1", "noise.perlin", 1337, 0.05f));
        graph.Nodes.Add(Remap("remap1"));
        graph.Edges.Add(new GraphEdge { FromNode = "perlin1", FromPort = "value", ToNode = "remap1", ToPort = "value" });
        return graph;
    }

    /// <summary>Two unconnected sources — two root outputs, invalid for .noise.</summary>
    private static NodeGraph BuildTwoRootGraph()
    {
        var graph = new NodeGraph { Name = "two-roots" };
        graph.Nodes.Add(NoiseSource("perlin1", "noise.perlin", 1, 0.05f));
        graph.Nodes.Add(NoiseSource("simplex1", "noise.simplex", 2, 0.05f));
        return graph;
    }

    /// <summary>A → B → A cycle: every output is connected, so there is no root.</summary>
    private static NodeGraph BuildNoRootGraph()
    {
        var graph = new NodeGraph { Name = "no-roots" };
        graph.Nodes.Add(NoiseSource("a", "noise.perlin", 1, 0.05f));
        graph.Nodes.Add(NoiseSource("b", "noise.perlin", 2, 0.05f));
        graph.Edges.Add(new GraphEdge { FromNode = "a", FromPort = "value", ToNode = "b", ToPort = "x" });
        graph.Edges.Add(new GraphEdge { FromNode = "b", FromPort = "value", ToNode = "a", ToPort = "x" });
        return graph;
    }

    private string TempFile(string fileName) => Path.Combine(_tempRoot, fileName);

    // --- save/load round trip ------------------------------------------------

    [Fact]
    public void SaveThenLoad_RoundTripsTheGraphDto()
    {
        var path = TempFile("roundtrip.noise");
        var original = BuildSamplerGraph();

        NoiseGraphSerializer.Save(original, path);
        var loaded = NoiseGraphSerializer.Load(path);

        Assert.Equal(original.Name, loaded.Name);
        Assert.Equal(original.DatabaseName, loaded.DatabaseName);
        Assert.Equal(original.Nodes.Count, loaded.Nodes.Count);

        for (var i = 0; i < original.Nodes.Count; i++)
        {
            var expected = original.Nodes[i];
            var actual = loaded.Nodes[i];

            Assert.Equal(expected.Id, actual.Id);
            Assert.Equal(expected.TypeId, actual.TypeId);
            Assert.Equal(expected.X, actual.X);
            Assert.Equal(expected.Y, actual.Y);
            Assert.Equal(expected.Properties.Count, actual.Properties.Count);
            foreach (var (key, value) in expected.Properties)
            {
                Assert.True(actual.Properties.TryGetValue(key, out var loadedValue),
                    $"Property '{key}' missing after round trip.");
                Assert.True(SameProperty(value, loadedValue),
                    $"Property '{key}' changed: '{value}' -> '{loadedValue}'.");
            }

            Assert.Equal(expected.Inputs.Count, actual.Inputs.Count);
            for (var p = 0; p < expected.Inputs.Count; p++)
            {
                Assert.Equal(expected.Inputs[p].Id, actual.Inputs[p].Id);
                Assert.Equal(expected.Inputs[p].Type, actual.Inputs[p].Type);
                Assert.Equal(expected.Inputs[p].Direction, actual.Inputs[p].Direction);
                Assert.Equal(expected.Inputs[p].Required, actual.Inputs[p].Required);
            }

            Assert.Equal(expected.Outputs.Count, actual.Outputs.Count);
            for (var p = 0; p < expected.Outputs.Count; p++)
                Assert.Equal(expected.Outputs[p].Id, actual.Outputs[p].Id);
        }

        Assert.Equal(original.Edges.Count, loaded.Edges.Count);
        for (var i = 0; i < original.Edges.Count; i++)
        {
            Assert.Equal(original.Edges[i].FromNode, loaded.Edges[i].FromNode);
            Assert.Equal(original.Edges[i].FromPort, loaded.Edges[i].FromPort);
            Assert.Equal(original.Edges[i].ToNode, loaded.Edges[i].ToNode);
            Assert.Equal(original.Edges[i].ToPort, loaded.Edges[i].ToPort);
        }
    }

    // --- extension enforcement ------------------------------------------------

    [Fact]
    public void Save_RejectsNonNoiseExtension()
    {
        var graph = BuildSamplerGraph();
        var ex = Assert.Throws<ArgumentException>(() =>
            NoiseGraphSerializer.Save(graph, TempFile("heightmap.graph")));
        Assert.Contains(".noise", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_RejectsNonNoiseExtension()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            NoiseGraphSerializer.Load(TempFile("heightmap.graph")));
        Assert.Contains(".noise", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Extension_IsCaseInsensitive()
    {
        var path = TempFile("uppercase.NOISE");
        NoiseGraphSerializer.Save(BuildSamplerGraph(), path);
        Assert.True(File.Exists(path));
        Assert.NotNull(NoiseGraphSerializer.Load(path));
    }

    // --- root-output contract -------------------------------------------------

    [Fact]
    public void Save_RejectsGraphWithNoRootOutput()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            NoiseGraphSerializer.Save(BuildNoRootGraph(), TempFile("no-roots.noise")));
        Assert.Contains("no root output", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(TempFile("no-roots.noise"))); // nothing touched the disk
    }

    [Fact]
    public void Save_RejectsGraphWithTwoRootOutputs()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            NoiseGraphSerializer.Save(BuildTwoRootGraph(), TempFile("two-roots.noise")));
        Assert.Contains("2 root output nodes", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'perlin1'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'simplex1'", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(TempFile("two-roots.noise")));
    }

    [Fact]
    public void Load_RejectsFileWithNoRootOutput()
    {
        // GraphSerializer bypasses the .noise contract; the load-side validation
        // must still reject the broken asset.
        var path = TempFile("broken-roots.noise");
        GraphSerializer.Save(BuildNoRootGraph(), path);

        var ex = Assert.Throws<InvalidOperationException>(() => NoiseGraphSerializer.Load(path));
        Assert.Contains("no root output", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_RejectsFileWithTwoRootOutputs()
    {
        var path = TempFile("broken-two-roots.noise");
        GraphSerializer.Save(BuildTwoRootGraph(), path);

        var ex = Assert.Throws<InvalidOperationException>(() => NoiseGraphSerializer.Load(path));
        Assert.Contains("2 root output nodes", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // --- NoiseGraph.ResolvePath / TryLoad -------------------------------------

    [Fact]
    public void ResolvePath_ResolvesAssetKeyWithAndWithoutExtension()
    {
        using var context = new ProjectContextScope(_tempRoot);
        var noisesPath = context.Context.NoisesPath;

        // Path.Combine keeps the key's own separators; normalize before comparing.
        var expected = Path.Combine(noisesPath, "worldgen", "heightmap.noise");
        Assert.Equal(expected, Path.GetFullPath(NoiseGraph.ResolvePath("worldgen/heightmap", context.Context)!));
        Assert.Equal(expected, Path.GetFullPath(NoiseGraph.ResolvePath("worldgen/heightmap.noise", context.Context)!));
        Assert.Equal(expected, Path.GetFullPath(NoiseGraph.ResolvePath(@"worldgen\heightmap", context.Context)!));
        Assert.Equal(expected, Path.GetFullPath(NoiseGraph.ResolvePath("/worldgen/heightmap", context.Context)!));
    }

    [Fact]
    public void ResolvePath_ReturnsNullWithoutProjectOrKey()
    {
        Assert.Null(NoiseGraph.ResolvePath("heightmap", new EngineContext())); // no project mounted
        using var context = new ProjectContextScope(_tempRoot);
        Assert.Null(NoiseGraph.ResolvePath("", context.Context));
        Assert.Null(NoiseGraph.ResolvePath("   ", context.Context));
    }

    [Fact]
    public void TryLoad_MissingFileReturnsNullWithoutThrowing()
    {
        using var context = new ProjectContextScope(_tempRoot);
        Assert.Null(NoiseGraph.TryLoad("worldgen/missing", context.Context));
    }

    [Fact]
    public void TryLoad_BrokenRootContractReturnsNull()
    {
        using var context = new ProjectContextScope(_tempRoot);
        var path = Path.Combine(context.Context.NoisesPath, "broken.noise");
        GraphSerializer.Save(BuildTwoRootGraph(), path);

        Assert.Null(NoiseGraph.TryLoad("broken", context.Context));
    }

    [Fact]
    public void TryLoad_ValidAssetLoadsGraphWithRoot()
    {
        using var context = new ProjectContextScope(_tempRoot);
        NoiseGraphSerializer.Save(BuildSamplerGraph("height"), Path.Combine(context.Context.NoisesPath, "height.noise"));

        var graph = NoiseGraph.TryLoad("height", context.Context);
        Assert.NotNull(graph);
        Assert.Equal("height", graph!.Name);
        Assert.Equal("remap1", NoiseGraph.FindRootOutput(graph)!.Id);
    }

    // --- helpers --------------------------------------------------------------

    /// <summary>
    /// Property values may change runtime type through the YAML DTO (float →
    /// double, etc.); compare numerically with a tolerance, else by string.
    /// </summary>
    private static bool SameProperty(object? expected, object? actual)
    {
        if (expected is null || actual is null)
            return expected is null && actual is null;

        if (expected.GetType() == actual.GetType())
            return Equals(expected, actual);

        try
        {
            var a = Convert.ToSingle(expected, CultureInfo.InvariantCulture);
            var b = Convert.ToSingle(actual, CultureInfo.InvariantCulture);
            return Math.Abs(a - b) < 1e-6f;
        }
        catch (Exception)
        {
            return string.Equals(
                Convert.ToString(expected, CultureInfo.InvariantCulture),
                Convert.ToString(actual, CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }
    }

    // --- version guard (BF42) --------------------------------------------------

    [Fact]
    public void LegacyFileWithoutVersionMemberLoadsAsOldestFormatVersion()
    {
        var path = TempFile("legacy-no-version.noise");
        NoiseGraphSerializer.Save(BuildSamplerGraph(), path);

        // Simulate a legacy asset written before the Version member existed:
        // strip the Version line from the serialized graph DTO.
        var lines = File.ReadAllLines(path);
        var withoutVersion = lines.Where(line => !line.TrimStart().StartsWith("Version:", StringComparison.Ordinal)).ToArray();
        Assert.NotEqual(lines.Length, withoutVersion.Length);
        File.WriteAllLines(path, withoutVersion);

        // The noise load path re-asserts the graph version guard; a missing
        // Version member reads as the oldest format version (the pinned DTO
        // default) and must load cleanly.
        var loaded = NoiseGraphSerializer.Load(path);
        Assert.Equal("heightmap", loaded.Name);
        Assert.Single(loaded.Edges);
    }

    [Fact]
    public void NoiseFormatVersionAliasStaysPinnedToGraphFormatVersion()
    {
        // A .noise file is a graph file: the alias must track the graph
        // serializer's pinned constant (never an initializer from
        // SerializationVersion.Current — guarded by SerializationSourceScanTests).
        Assert.Equal(GraphSerializer.FormatVersion, NoiseGraphSerializer.FormatVersion);
    }

    /// <summary>
    /// Mounts a project context on a temp directory for the scope of a test and
    /// unmounts it afterwards so no engine-global state leaks between tests.
    /// </summary>
    private sealed class ProjectContextScope : IDisposable
    {
        public ProjectContextScope(string root)
        {
            Directory.CreateDirectory(Path.Combine(root, "Content", "Assets", "Noises"));
            Context = new EngineContext { CurrentProjectRoot = root };
        }

        public EngineContext Context { get; }

        public void Dispose()
        {
            // A fresh EngineContext replaces the ambient default; EngineContext
            // instances are plain mutable data, so nothing else to release.
        }
    }
}
