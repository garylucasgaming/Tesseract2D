using Editor.Backend.Graphs;
using Editor.Backend.Shaders.Codegen;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Golden emitter output per node (deterministic), the numeric-family port
/// compatibility rule, the validation matrix, and the <c>@juicefx</c>
/// annotation round-trip.
/// </summary>
public sealed class JuiceFxCodegenTests
{
    // ---------- shared graph helpers ----------

    private static GraphNode Node(string id, string typeId, Dictionary<string, object?>? properties = null)
    {
        var node = new GraphNode { Id = id, TypeId = typeId, X = 0, Y = 0 };
        if (properties is not null)
        {
            node.Properties = properties;
        }

        StampPorts(node, typeId);
        return node;
    }

    private static void StampPorts(GraphNode node, string typeId)
    {
        if (!JuiceFxNodeRegistry.ById.TryGetValue(typeId, out var spec))
        {
            return;
        }

        foreach (var port in spec.Inputs)
        {
            node.Inputs.Add(new NodePort { Id = port.Id, Name = port.Name, Type = port.Type, Direction = NodePortDirection.Input, Required = port.Required });
        }

        foreach (var port in spec.Outputs)
        {
            node.Outputs.Add(new NodePort { Id = port.Id, Name = port.Name, Type = port.Type, Direction = NodePortDirection.Output });
        }
    }

    private static GraphEdge Edge(string fromNode, string fromPort, string toNode, string toPort) => new()
    {
        FromNode = fromNode,
        FromPort = fromPort,
        ToNode = toNode,
        ToPort = toPort,
    };

    private static JuiceFxShaderEmitterResult Emit(NodeGraph graph, string sourceKey = "Shaders/Golden.shaderfx")
        => new JuiceFxShaderEmitter(graph, sourceKey).Emit();

    /// <summary>The statement line a node emitted (the line after its node comment).</summary>
    private static string? FragmentOf(string? source, string nodeId)
    {
        if (source is null)
        {
            return null;
        }

        var lines = source.Split('\n');
        for (var index = 0; index < lines.Length - 1; index++)
        {
            if (lines[index].Trim() == $"// node:{nodeId}")
            {
                return lines[index + 1].Trim();
            }
        }

        return null;
    }

    private static GraphNode Master() => Node("master", "shader.master");

    private static Dictionary<string, object?> Props(params (string Key, object? Value)[] values) =>
        values.ToDictionary(pair => pair.Key, pair => pair.Value);

    // ---------- descriptor/codegen contract ----------

    [Fact]
    public void CodegenRegistryMatchesShaderDescriptors()
    {
        var registry = new NodeTypeRegistry();
        var directory = NodeTypeRegistry.ResolveDefaultDescriptorDirectory();
        Assert.NotNull(directory);
        registry.RegisterDirectory(directory!);

        var descriptorIds = registry.List()
            .Select(descriptor => descriptor.Id)
            .Where(id => id.StartsWith("shader.", StringComparison.Ordinal))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        var codegenIds = JuiceFxNodeRegistry.All.Select(spec => spec.TypeId).OrderBy(id => id, StringComparer.Ordinal).ToList();

        Assert.Equal(codegenIds, descriptorIds);

        foreach (var descriptor in registry.List().Where(descriptor => descriptor.Id.StartsWith("shader.", StringComparison.Ordinal)))
        {
            var spec = JuiceFxNodeRegistry.ById[descriptor.Id];

            Assert.Equal(
                descriptor.Inputs.Select(port => (port.Id, port.Type)).OrderBy(port => port.Id).ToList(),
                spec.Inputs.Select(port => (port.Id, port.Type)).OrderBy(port => port.Id).ToList());

            Assert.Equal(
                descriptor.Outputs.Select(port => (port.Id, port.Type)).OrderBy(port => port.Id).ToList(),
                spec.Outputs.Select(port => (port.Id, port.Type)).OrderBy(port => port.Id).ToList());
        }
    }

    // ---------- numeric-family port compatibility ----------

    [Theory]
    [InlineData("data:number", "data:float4", true)]
    [InlineData("data:float4", "data:number", true)]
    [InlineData("data:float2", "data:float3", true)]
    [InlineData("data:float", "data:number", true)]
    [InlineData("data:texture2d", "data:texture2d", true)]
    [InlineData("data:texture2d", "data:float4", false)]
    [InlineData("data:float4", "data:texture2d", false)]
    [InlineData("data:float4", "data:string", false)]
    public void NumericPortFamilyIsMutuallyCompatible(string from, string to, bool expected)
    {
        Assert.Equal(expected, NodeGraph.ArePortTypesCompatible(from, to));
    }

    // ---------- golden: full file ----------

    [Fact]
    public void UnlitSpriteGraphEmitsGoldenFile()
    {
        var graph = new NodeGraph
        {
            Name = "Golden",
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Node("tintParam", "shader.param.color", Props(("name", "Tint"), ("default", "#ff0000"))),
                Master(),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor") },
        };

        var result = Emit(graph);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(ExpectedGolden, Normalize(result.Source!));
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd();

    private const string ExpectedGolden = """
        #if OPENGL
        #define SV_POSITION VPOS
        #define PS_SHADERMODEL ps_3_0
        #else
        #define PS_SHADERMODEL ps_4_0_level_9_1
        #endif

        Texture2D SpriteTexture;
        sampler2D SpriteTextureSampler = sampler_state { Texture = <SpriteTexture>; };

        // @juicefx {"version":1,"source":"Shaders/Golden.shaderfx","parameters":[{"name":"Tint","kind":"color","default":[1,0,0,1]}]}

        float4 Tint = float4(1, 0, 0, 1);

        struct SpritePixelInput
        {
            float4 Color : COLOR0;
            float2 TextureCoordinates : TEXCOORD0;
        };

        float4 MainPS(SpritePixelInput input) : COLOR
        {
            // node:sprite
            float4 n0 = tex2D(SpriteTextureSampler, input.TextureCoordinates);
            // node:master
            float4 n1 = float4(n0.rgb * float3(1, 1, 1) + float3(0, 0, 0), n0.a * 1);
            return n1 * input.Color;
        }

        technique SpriteDrawing
        {
            pass P0
            {
                PixelShader = compile PS_SHADERMODEL MainPS();
            }
        };
        """;

    [Fact]
    public void EmissionIsDeterministic()
    {
        var graph = new NodeGraph
        {
            Name = "Golden",
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Node("tintParam", "shader.param.color", Props(("name", "Tint"), ("default", "#ff0000"))),
                Master(),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor") },
        };

        var first = Emit(graph);
        var second = Emit(graph);

        Assert.Equal(Normalize(first.Source!), Normalize(second.Source!));
    }

    // ---------- golden: per-node fragments ----------

    [Fact]
    public void MathNodeFragmentsAreDeterministic()
    {
        AssertFragment("shader.math.add", "float n0 = 2 + 3;", ("a", "float", "2"), ("b", "float", "3"));
        AssertFragment("shader.math.subtract", "float n0 = 2 - 3;", ("a", "float", "2"), ("b", "float", "3"));
        AssertFragment("shader.math.multiply", "float n0 = 2 * 3;", ("a", "float", "2"), ("b", "float", "3"));
        AssertFragment("shader.math.divide", "float n0 = 6 / 3;", ("a", "float", "6"), ("b", "float", "3"));
        AssertFragment("shader.math.lerp", "float n0 = lerp(1, 2, 0.5);", ("a", "float", "1"), ("b", "float", "2"), ("t", "float", "0.5"));
        AssertFragment("shader.math.min", "float n0 = min(2, 3);", ("a", "float", "2"), ("b", "float", "3"));
        AssertFragment("shader.math.max", "float n0 = max(2, 3);", ("a", "float", "2"), ("b", "float", "3"));
        AssertFragment("shader.math.saturate", "float n0 = saturate(0.5);", ("x", "float", "0.5"));
        AssertFragment("shader.math.clamp", "float n0 = clamp(0.5, 0, 1);", ("x", "float", "0.5"), ("min", "float", "0"), ("max", "float", "1"));
        AssertFragment("shader.math.power", "float n0 = pow(2, 3);", ("x", "float", "2"), ("exponent", "float", "3"));
        AssertFragment("shader.math.abs", "float n0 = abs(-0.5);", ("x", "float", "-0.5"));
        AssertFragment("shader.math.sin", "float n0 = sin(0.5);", ("x", "float", "0.5"));
        AssertFragment("shader.math.cos", "float n0 = cos(0.5);", ("x", "float", "0.5"));
        AssertFragment("shader.math.dot", "float n0 = dot(1, 2);", ("a", "float", "1"), ("b", "float", "2"));
        AssertFragment("shader.math.step", "float n0 = step(0.5, 1);", ("edge", "float", "0.5"), ("x", "float", "1"));
        AssertFragment("shader.math.smoothstep", "float n0 = smoothstep(0, 1, 0.5);", ("edge0", "float", "0"), ("edge1", "float", "1"), ("x", "float", "0.5"));
        AssertFragment("shader.math.remap", "float n0 = 0 + (0.5 - -1) * (1 - 0) / (1 - -1);", ("value", "float", "0.5"));
    }

    [Fact]
    public void NativeRankMathPreservesVectorTypes()
    {
        // combine (float4) → length: length stays scalar over the whole float4.
        var graph = new NodeGraph
        {
            Name = "Length",
            Nodes =
            {
                Node("combine", "shader.vector.combine"),
                Node("length", "shader.math.length"),
                Master(),
            },
            Edges = { Edge("combine", "rgba", "length", "x"), Edge("length", "value", "master", "Alpha") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("float4 n0 = float4(0, 0, 0, 1);", FragmentOf(result.Source, "combine"));
        // Length is expression-only over the whole float4; it lands in the
        // master's Alpha slot (native scalar result).
        Assert.Contains("length(n0)", FragmentOf(result.Source, "master")!, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalizeKeepsNativeVectorRank()
    {
        var graph = new NodeGraph
        {
            Name = "Normalize",
            Nodes =
            {
                Node("combine", "shader.vector.combine", Props(("r", "0"), ("g", "0"), ("b", "1"))),
                Node("normalize", "shader.math.normalize"),
                Master(),
            },
            Edges = { Edge("combine", "rgba", "normalize", "x"), Edge("normalize", "value", "master", "Lighting") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));

        // float4 output truncates to .rgb for the master's float3 Lighting —
        // no bogus broadcast of a whole float3 into each component.
        var masterFragment = FragmentOf(result.Source, "master");
        Assert.Contains("* normalize(n0).rgb +", masterFragment, StringComparison.Ordinal);
    }

    [Fact]
    public void DotConvertsBothOperandsToTheWiderType()
    {
        var graph = new NodeGraph
        {
            Name = "Dot",
            Nodes =
            {
                Node("combine", "shader.vector.combine", Props(("r", "1"), ("g", "0"), ("b", "0"))),
                Node("dot", "shader.math.dot"),
                Master(),
            },
            Edges = { Edge("combine", "rgba", "dot", "a"), Edge("dot", "value", "master", "Alpha") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        // A is float4; scalar B converts up to float4(0, 0, 0, 0), not the other way round.
        Assert.Equal("float n1 = dot(n0, float4(0, 0, 0, 0));", FragmentOf(result.Source, "dot"));
    }

    [Fact]
    public void SpriteTextureAndSampleTextureFragments()
    {
        AssertFragment("shader.spriteTexture", "float4 n0 = tex2D(SpriteTextureSampler, input.TextureCoordinates);");

        var graph = new NodeGraph
        {
            Name = "Sample",
            Nodes =
            {
                Node("texParam", "shader.param.texture2d", Props(("name", "MyTexture"))),
                Node("sample", "shader.sampleTexture"),
                Master(),
            },
            Edges = { Edge("texParam", "tex", "sample", "tex"), Edge("sample", "rgba", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("float4 n0 = tex2D(MyTextureSampler, input.TextureCoordinates);", FragmentOf(result.Source, "sample"));
        Assert.Contains("Texture2D MyTexture;", result.Source, StringComparison.Ordinal);
        Assert.Contains(
            "sampler2D MyTextureSampler = sampler_state { Texture = <MyTexture>; MinFilter = Linear; MagFilter = Linear; };",
            result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void UvNodeFragments()
    {
        AssertFragment("shader.uv.tilingOffset", "float2 n0 = input.TextureCoordinates * float2(1, 1) + float2(0, 0);");
        AssertFragment("shader.uv.scroll", "float2 n0 = input.TextureCoordinates + float2(0, 0) * EngineTime;");
        AssertFragment("shader.uv.polar", "float2 n0 = input.TextureCoordinates - float2(0.5, 0.5);");
    }

    [Fact]
    public void UvRotateFragments()
    {
        var graph = new NodeGraph
        {
            Name = "Rotate",
            Nodes = { Node("rotate", "shader.uv.rotate"), Master() },
            Edges = { Edge("rotate", "uv", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));

        var lines = result.Source!.Split('\n').Select(line => line.Trim()).ToList();
        var commentIndex = lines.IndexOf("// node:rotate");
        Assert.Equal("float2 n0 = input.TextureCoordinates - float2(0.5, 0.5);", lines[commentIndex + 1]);
        Assert.Equal("float n1 = cos(0);", lines[commentIndex + 2]);
        Assert.Equal("float n2 = sin(0);", lines[commentIndex + 3]);
        Assert.Equal(
            "float2 n3 = float2(0.5, 0.5) + float2(n0.x * n1 - n0.y * n2, n0.x * n2 + n0.y * n1);",
            lines[commentIndex + 4]);
    }

    [Fact]
    public void VectorNodeFragments()
    {
        AssertFragment("shader.vector.combine", "float4 n0 = float4(0, 0, 0, 1);");

        // Split emits no statement: its outputs are expressions on the input.
        var graph = new NodeGraph
        {
            Name = "Split",
            Nodes = { Node("split", "shader.vector.split"), Master() },
            Edges = { Edge("split", "a", "master", "Alpha") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Null(FragmentOf(result.Source, "split"));
        // Split.a feeds the master's Alpha: expression-only, no local.
        Assert.Contains(
            "float4(1, 1, 1, 1).a * float4(1, 1, 1, 1).a",
            FragmentOf(result.Source, "master")!,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ColorNodeFragments()
    {
        AssertFragment("shader.color.grayscale", "float3 n0 = dot(float4(1, 1, 1, 1).rgb, float3(0.299, 0.587, 0.114)).xxx;");
        AssertFragment(
            "shader.color.posterize",
            "float4 n0 = float4(floor(float4(1, 1, 1, 1).rgb * 4) / max(4, 1), float4(1, 1, 1, 1).a);");
        AssertFragment(
            "shader.color.contrastBrightness",
            "float4 n0 = float4((float4(1, 1, 1, 1).rgb - 0.5) * 1 + 0.5 + 0, float4(1, 1, 1, 1).a);");
        AssertFragment("shader.color.tint", "float4 n0 = float4(1, 1, 1, 1) * float4(1, 1, 1, 1);");
    }

    // ---------- P4 lighting & normal-map nodes ----------

    [Fact]
    public void LightingNodeFragments()
    {
        AssertFragment(
            "shader.screenUv",
            "float2 n0 = float2(input.Position.x - EngineViewportOrigin.x, EngineScreenSize.y - (input.Position.y - EngineViewportOrigin.y)) / EngineScreenSize;");

        // N·L with every port unwired uses the neutral defaults: flat normal,
        // light pointing at the sprite, white light, no ambient.
        AssertFragment(
            "shader.lightNL",
            "float3 n0 = float3(0, 0, 0) + float3(1, 1, 1) * saturate(dot(float3(0, 0, 1), float3(0, 0, 1))).xxx;");
        AssertFragment(
            "shader.lightHalfLambert",
            "float3 n0 = float3(0, 0, 0) + float3(1, 1, 1) * saturate(dot(float3(0, 0, 1), float3(0, 0, 1)) * 0.5 + 0.5).xxx;");
    }

    [Fact]
    public void AmbientNodeBakesAFloat3Literal()
    {
        // Ambient is expression-only (no local); its literal shows up in the
        // master's Lighting slot. PropertyColor fallback when the hex property
        // is absent: 0.2/0.2/0.2.
        var graph = new NodeGraph
        {
            Name = "Ambient",
            Nodes = { Node("ambient", "shader.lightAmbient"), Master() },
            Edges = { Edge("ambient", "color", "master", "Lighting") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains(
            "float3(0.2, 0.2, 0.2)",
            FragmentOf(result.Source, "master")!,
            StringComparison.Ordinal);

        // A hex property bakes exactly (invariant culture).
        var hex = new NodeGraph
        {
            Name = "Ambient",
            Nodes = { Node("ambient", "shader.lightAmbient", Props(("value", "#8040ff"))), Master() },
            Edges = { Edge("ambient", "color", "master", "Lighting") },
        };

        var hexResult = Emit(hex);
        Assert.True(hexResult.Success, string.Join("; ", hexResult.Diagnostics.Select(d => d.Message)));
        Assert.Contains(
            "float3(0.5019608, 0.2509804, 1)",
            FragmentOf(hexResult.Source, "master")!,
            StringComparison.Ordinal);
    }

    [Fact]
    public void SampleNormalMapUnpacksRgbAndBlendsTowardFlat()
    {
        // Default (RGB-DirectX): decode rgb * 2 - 1, strength 1 keeps it.
        var graph = new NodeGraph
        {
            Name = "Normal",
            Nodes =
            {
                Node("texParam", "shader.param.texture2d", Props(("name", "NormalMap"))),
                Node("normal", "shader.sampleNormalMap"),
                Master(),
            },
            Edges =
            {
                Edge("texParam", "tex", "normal", "tex"),
                Edge("normal", "normal", "master", "Normal"),
            },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var lines = result.Source!.Split('\n').Select(line => line.Trim()).ToList();
        var commentIndex = lines.IndexOf("// node:normal");
        Assert.Equal("float4 n0 = tex2D(NormalMapSampler, input.TextureCoordinates);", lines[commentIndex + 1]);
        Assert.Equal("float3 n1 = n0.rgb * 2 - 1;", lines[commentIndex + 2]);
        Assert.Equal("float3 n2 = lerp(float3(0, 0, 1), n1, saturate(1));", lines[commentIndex + 3]);

        // RGB-OpenGL flips the green channel while decoding (1 - g*2).
        var openGl = new NodeGraph
        {
            Name = "Normal",
            Nodes =
            {
                Node("texParam", "shader.param.texture2d", Props(("name", "NormalMap"))),
                Node("normal", "shader.sampleNormalMap", Props(("unpack", "RGB-OpenGL"))),
                Node("half", "shader.const.float", Props(("value", "0.5"))),
                Master(),
            },
            Edges =
            {
                Edge("texParam", "tex", "normal", "tex"),
                Edge("half", "value", "normal", "strength"),
                Edge("normal", "normal", "master", "Normal"),
            },
        };

        var flipped = Emit(openGl);
        Assert.True(flipped.Success, string.Join("; ", flipped.Diagnostics.Select(d => d.Message)));
        var flippedLines = flipped.Source!.Split('\n').Select(line => line.Trim()).ToList();
        var flippedIndex = flippedLines.IndexOf("// node:normal");
        Assert.Equal(
            "float3 n1 = float3(n0.r * 2 - 1, 1 - n0.g * 2, n0.b * 2 - 1);",
            flippedLines[flippedIndex + 2]);
        // Strength blends the unpacked normal toward flat (0, 0, 1).
        Assert.Equal("float3 n2 = lerp(float3(0, 0, 1), n1, saturate(0.5));", flippedLines[flippedIndex + 3]);
    }

    [Fact]
    public void LightParamNodesDeclareFloat3UniformsAndJoinTheAnnotation()
    {
        var graph = new NodeGraph
        {
            Name = "Lit",
            Nodes =
            {
                Node("dir", "shader.lightDirection", Props(("name", "LightDirection"), ("default", new List<object?> { 0, 0, 1 }))),
                Node("col", "shader.lightColor", Props(("name", "LightColor"))),
                Master(),
            },
            Edges = { Edge("dir", "direction", "master", "Lighting") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));

        // Both param-shaped lighting nodes declare float3 uniforms, even the
        // unconnected one (param nodes always declare; a raw node with no
        // `default` property bakes the zero vector, matching shader.param.*).
        Assert.Contains("float3 LightDirection = float3(0, 0, 1);", result.Source, StringComparison.Ordinal);
        Assert.Contains("float3 LightColor = float3(0, 0, 0);", result.Source, StringComparison.Ordinal);
        Assert.Contains("* LightDirection +", FragmentOf(result.Source, "master")!, StringComparison.Ordinal);

        // They join the @juicefx annotation as float3 parameters, so the
        // Inspector can edit them at runtime like any other param.
        var document = JuiceFxAnnotation.Parse(result.Source!);
        Assert.NotNull(document);
        Assert.Contains(document!.Parameters, parameter => parameter.Name == "LightDirection" && parameter.Kind == "float3");
        Assert.Contains(document.Parameters, parameter => parameter.Name == "LightColor" && parameter.Kind == "float3");
    }

    [Fact]
    public void ScreenSpaceNodesDeclarePositionAndBuiltInUniforms()
    {
        var graph = new NodeGraph
        {
            Name = "Screen",
            Nodes =
            {
                Node("lightmap", "shader.lightMap"),
                Master(),
            },
            Edges = { Edge("lightmap", "light", "master", "Lighting") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));

        // Screen-space nodes need the SV_POSITION shim and only declare the
        // built-ins the body actually references.
        Assert.Contains("float4 Position : SV_POSITION;", result.Source, StringComparison.Ordinal);
        Assert.Contains("float2 EngineScreenSize;", result.Source, StringComparison.Ordinal);
        Assert.Contains("float2 EngineViewportOrigin;", result.Source, StringComparison.Ordinal);
        Assert.Contains("Texture2D EngineLightMap;", result.Source, StringComparison.Ordinal);
        Assert.Contains(
            "sampler2D EngineLightMapSampler = sampler_state { Texture = <EngineLightMap>; MinFilter = Linear; MagFilter = Linear; };",
            result.Source, StringComparison.Ordinal);
        Assert.DoesNotContain("float EngineTime;", result.Source, StringComparison.Ordinal);

        var lines = result.Source!.Split('\n').Select(line => line.Trim()).ToList();
        var commentIndex = lines.IndexOf("// node:lightmap");
        Assert.Equal(
            "float2 n0 = float2(input.Position.x - EngineViewportOrigin.x, EngineScreenSize.y - (input.Position.y - EngineViewportOrigin.y)) / EngineScreenSize;",
            lines[commentIndex + 1]);
        Assert.Equal("float3 n1 = tex2D(EngineLightMapSampler, n0).rgb * 1;", lines[commentIndex + 2]);
    }

    [Fact]
    public void TimeNodeDeclaresTheEngineTimeBuiltIn()
    {
        var graph = new NodeGraph
        {
            Name = "Timed",
            Nodes = { Node("time", "shader.time"), Master() },
            Edges = { Edge("time", "time", "master", "Alpha") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains("float EngineTime;", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void LightingPortsConvertAtEdges()
    {
        // A float4 const color feeding N·L's float3 Normal truncates to .rgb.
        var graph = new NodeGraph
        {
            Name = "Convert",
            Nodes =
            {
                Node("white", "shader.const.color", Props(("value", "#ffffff"))),
                Node("nl", "shader.lightNL"),
                Master(),
            },
            Edges =
            {
                Edge("white", "color", "nl", "normal"),
                Edge("nl", "light", "master", "Lighting"),
            },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(
            "float3 n0 = float3(0, 0, 0) + float3(1, 1, 1) * saturate(dot(float4(1, 1, 1, 1).rgb, float3(0, 0, 1))).xxx;",
            FragmentOf(result.Source, "nl"));

        // A float2 Screen UV output into the master's scalar Alpha takes .x.
        var scalar = new NodeGraph
        {
            Name = "Scalar",
            Nodes = { Node("screen", "shader.screenUv"), Master() },
            Edges = { Edge("screen", "uv", "master", "Alpha") },
        };

        var scalarResult = Emit(scalar);
        Assert.True(scalarResult.Success, string.Join("; ", scalarResult.Diagnostics.Select(d => d.Message)));
        Assert.Contains(
            "float4(1, 1, 1, 1).a * n0.x",
            FragmentOf(scalarResult.Source, "master")!,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LightParamNodesFollowTheParamNameContract()
    {
        // Missing name.
        var noName = new NodeGraph { Nodes = { Node("dir", "shader.lightDirection"), Master() } };
        Assert.Contains(
            JuiceFxValidator.Validate(noName),
            issue => issue.Severity == "error" && issue.Code == "paramNameMissing");

        // Reserved names (the built-in uniforms) stay forbidden.
        var reserved = new NodeGraph
        {
            Nodes = { Node("dir", "shader.lightColor", Props(("name", "EngineLightMap"))), Master() },
        };
        Assert.Contains(
            JuiceFxValidator.Validate(reserved),
            issue => issue.Code == "paramNameInvalid");

        // A valid lighting param name raises no name diagnostics.
        var valid = new NodeGraph
        {
            Nodes =
            {
                Node("dir", "shader.lightDirection", Props(("name", "LightDirection"))),
                Master(),
            },
            Edges = { Edge("dir", "direction", "master", "Lighting") },
        };
        Assert.DoesNotContain(
            JuiceFxValidator.Validate(valid),
            issue => issue.Code is "paramNameMissing" or "paramNameInvalid" or "paramNameDuplicate");
    }

    [Fact]
    public void ParamNodesDeclareUniformsWithHlslInitializers()
    {
        var graph = new NodeGraph
        {
            Name = "Params",
            Nodes =
            {
                Node("pFloat", "shader.param.float", Props(("name", "Speed"), ("default", "1.5"))),
                Node("pInt", "shader.param.int", Props(("name", "Count"), ("default", "3"))),
                Node("pBool", "shader.param.bool", Props(("name", "Enable"), ("default", true))),
                Node("pVec2", "shader.param.vector2", Props(("name", "Offset"), ("default", new List<object?> { 0.25, -0.5 }))),
                Node("pVec3", "shader.param.vector3", Props(("name", "Axis"))),
                Node("pVec4", "shader.param.vector4", Props(("name", "Vec"))),
                Node("pColor", "shader.param.color", Props(("name", "Glow"))),
                Node("pTex", "shader.param.texture2d", Props(("name", "Mask"))),
                Master(),
            },
            Edges = { Edge("pFloat", "value", "master", "Alpha") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));

        Assert.Contains("float Speed = 1.5;", result.Source, StringComparison.Ordinal);
        Assert.Contains("int Count = 3;", result.Source, StringComparison.Ordinal);
        Assert.Contains("bool Enable = true;", result.Source, StringComparison.Ordinal);
        Assert.Contains("float2 Offset = float2(0.25, -0.5);", result.Source, StringComparison.Ordinal);
        Assert.Contains("float3 Axis = float3(0, 0, 0);", result.Source, StringComparison.Ordinal);
        Assert.Contains("float4 Vec = float4(0, 0, 0, 0);", result.Source, StringComparison.Ordinal);
        Assert.Contains("float4 Glow = float4(1, 1, 1, 1);", result.Source, StringComparison.Ordinal);
        Assert.Contains("Texture2D Mask;", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void ConstantColorNodesFormatInvariantHexValues()
    {
        var graph = new NodeGraph
        {
            Name = "ConstColor",
            Nodes =
            {
                Node("color", "shader.const.color", Props(("value", "#8040ff"))),
                Master(),
            },
            Edges = { Edge("color", "color", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains("float4(0.5019608, 0.2509804, 1, 1)", result.Source, StringComparison.Ordinal);
    }

    // ---------- port conversion at edges ----------

    [Fact]
    public void ScalarToVectorBroadcastsAndFloat4ToFloat2Truncates()
    {
        var graph = new NodeGraph
        {
            Name = "Convert",
            Nodes =
            {
                Node("tiling", "shader.const.float", Props(("value", "2"))),
                Node("offset", "shader.const.color", Props(("value", "#ffffff"))),
                Node("tilingOffset", "shader.uv.tilingOffset"),
                Master(),
            },
            Edges =
            {
                Edge("tilingOffset", "uv", "master", "BaseColor"),
                Edge("tiling", "value", "tilingOffset", "tiling"),
                Edge("offset", "color", "tilingOffset", "offset"),
            },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(
            "float2 n0 = input.TextureCoordinates * float2(2, 2) + float4(1, 1, 1, 1).xy;",
            FragmentOf(result.Source, "tilingOffset"));
    }

    [Fact]
    public void Float3ToFloat4AppendsOne()
    {
        var graph = new NodeGraph
        {
            Name = "Widen",
            Nodes =
            {
                Node("combine", "shader.vector.combine"),
                Master(),
            },
            Edges = { Edge("combine", "rgb", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        // float3 output feeds a float4 input: append 1 (not 0 — an appended 0
        // alpha would punch the sprite invisible).
        Assert.Contains("float4(n0.rgb, 1)", FragmentOf(result.Source, "master")!, StringComparison.Ordinal);
    }

    // ---------- master contract ----------

    [Fact]
    public void AlphaClipUnconnectedEmitsNoClip()
    {
        var graph = new NodeGraph
        {
            Name = "NoClip",
            Nodes = { Master() },
            Edges = { },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain("clip(", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void LineNodeMapResolvesStatementsToNodes()
    {
        var graph = new NodeGraph
        {
            Name = "Golden",
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Master(),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success);

        var sourceLines = result.Source!.Split('\n');
        var statementLine = -1;
        for (var index = 0; index < sourceLines.Length; index++)
        {
            if (sourceLines[index].Contains("tex2D(SpriteTextureSampler", StringComparison.Ordinal))
            {
                statementLine = index + 1; // 1-based, matching compile diagnostics
                break;
            }
        }

        Assert.True(statementLine > 0);
        Assert.Equal("sprite", result.LineNodeMap[statementLine]);
    }

    [Fact]
    public void AlphaClipConnectedEmitsClip()
    {
        var graph = new NodeGraph
        {
            Name = "Clip",
            Nodes =
            {
                Node("threshold", "shader.const.float", Props(("value", "0.5"))),
                Master(),
            },
            Edges = { Edge("threshold", "value", "master", "AlphaClip") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains("clip(", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void EmissionIsTintedByVertexColor()
    {
        var graph = new NodeGraph
        {
            Name = "Tint",
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Master(),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains("return n1 * input.Color;", result.Source, StringComparison.Ordinal);
    }

    // ---------- orphan nodes & cycles ----------

    [Fact]
    public void OrphanNodesWarnAndAreNotEmitted()
    {
        var graph = new NodeGraph
        {
            Name = "Orphan",
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Node("unused", "shader.time"),
                Master(),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor") },
        };

        var result = Emit(graph);
        Assert.True(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Severity == "warning" && d.Code == "orphanNode" && d.NodeId == "unused");
        Assert.DoesNotContain("// node:unused", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void CyclesFailEmission()
    {
        var graph = new NodeGraph
        {
            Name = "Cycle",
            Nodes =
            {
                Node("split", "shader.vector.split"),
                Node("combine", "shader.vector.combine"),
                Master(),
            },
            Edges =
            {
                Edge("combine", "rgba", "split", "rgba"),
                Edge("split", "r", "combine", "r"),
                Edge("combine", "rgba", "master", "BaseColor"),
            },
        };

        var result = Emit(graph);
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "cycle");
    }

    // ---------- validation matrix ----------

    [Fact]
    public void ValidationMatrix()
    {
        // No master at all.
        var noMaster = EmitOnlyNodeGraph();
        Assert.Contains(
            JuiceFxValidator.Validate(noMaster),
            issue => issue.Severity == "error" && issue.Code == "missingMaster");

        // Two masters.
        var twoMasters = new NodeGraph { Nodes = { Master(), Node("master2", "shader.master") } };
        Assert.Contains(
            JuiceFxValidator.Validate(twoMasters),
            issue => issue.Code == "extraMaster");

        // Unknown node type (an unregistered shader.* id).
        var unknown = new NodeGraph
        {
            Nodes = { Node("light", "shader.notAType"), Master() },
            Edges = { Edge("light", "direction", "master", "Lighting") },
        };
        Assert.Contains(
            JuiceFxValidator.Validate(unknown),
            issue => issue.Severity == "error" && issue.Code == "unknownNodeType" && issue.NodeId == "light");

        // Texture cannot feed a numeric port.
        var mismatch = new NodeGraph
        {
            Nodes = { Node("tex", "shader.param.texture2d", Props(("name", "Mask"))), Master() },
            Edges = { Edge("tex", "tex", "master", "Alpha") },
        };
        Assert.Contains(
            JuiceFxValidator.Validate(mismatch),
            issue => issue.Severity == "error" && issue.Code == "typeMismatch");

        // Reserved / keyword / local-shaped param names.
        Assert.Contains(
            ValidateParamName("SpriteTexture"),
            issue => issue.Code == "paramNameInvalid");
        Assert.Contains(
            ValidateParamName("lerp"),
            issue => issue.Code == "paramNameInvalid");
        Assert.Contains(
            ValidateParamName("n0"),
            issue => issue.Code == "paramNameInvalid");

        // Duplicate param names.
        var duplicates = new NodeGraph
        {
            Nodes =
            {
                Node("p1", "shader.param.float", Props(("name", "Speed"))),
                Node("p2", "shader.param.float", Props(("name", "Speed"))),
                Master(),
            },
            Edges = { Edge("p1", "value", "master", "Alpha") },
        };
        Assert.Contains(
            JuiceFxValidator.Validate(duplicates),
            issue => issue.Code == "paramNameDuplicate");

        // Fan-in warns.
        var fanIn = new NodeGraph
        {
            Nodes =
            {
                Node("a", "shader.const.float", Props(("value", "1"))),
                Node("b", "shader.const.float", Props(("value", "2"))),
                Master(),
            },
            Edges =
            {
                Edge("a", "value", "master", "Alpha"),
                Edge("b", "value", "master", "Alpha"),
            },
        };
        Assert.Contains(
            JuiceFxValidator.Validate(fanIn),
            issue => issue.Severity == "warning" && issue.Code == "multipleInputs");

        // Valid minimal graph: no errors.
        var valid = new NodeGraph
        {
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Master(),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor") },
        };
        Assert.DoesNotContain(JuiceFxValidator.Validate(valid), issue => issue.Severity == "error");
    }

    private static NodeGraph EmitOnlyNodeGraph() => new()
    {
        Nodes = { Node("sprite", "shader.spriteTexture") },
    };

    private static IReadOnlyList<JuiceFxShaderDiagnostic> ValidateParamName(string name)
    {
        var graph = new NodeGraph
        {
            Nodes =
            {
                Node("param", "shader.param.float", Props(("name", name))),
                Master(),
            },
            Edges = { Edge("param", "value", "master", "Alpha") },
        };
        return JuiceFxValidator.Validate(graph);
    }

    // ---------- @juicefx annotation round-trip ----------

    [Fact]
    public void AnnotationRoundTripsFromEmittedSource()
    {
        var graph = new NodeGraph
        {
            Name = "Params",
            Nodes =
            {
                Node("pFloat", "shader.param.float", Props(("name", "Speed"), ("default", "1.5"))),
                Node("pInt", "shader.param.int", Props(("name", "Count"), ("default", "3"))),
                Node("pBool", "shader.param.bool", Props(("name", "Enable"), ("default", true))),
                Node("pColor", "shader.param.color", Props(("name", "Glow"), ("default", "#ff0000"))),
                Node("pTex", "shader.param.texture2d", Props(("name", "Mask"))),
                Master(),
            },
            Edges = { Edge("pFloat", "value", "master", "Alpha") },
        };

        var result = Emit(graph);
        Assert.True(result.Success);

        var document = JuiceFxAnnotation.Parse(result.Source!);
        Assert.NotNull(document);
        Assert.Equal(1, document!.Version);
        Assert.Equal("Shaders/Golden.shaderfx", document.Source);

        Assert.Collection(document.Parameters,
            parameter =>
            {
                Assert.Equal("Speed", parameter.Name);
                Assert.Equal("float", parameter.Kind);
                Assert.Equal(1.5, Convert.ToDouble(parameter.Default, System.Globalization.CultureInfo.InvariantCulture));
            },
            parameter =>
            {
                Assert.Equal("Count", parameter.Name);
                Assert.Equal("int", parameter.Kind);
                Assert.Equal(3L, Assert.IsType<long>(parameter.Default));
            },
            parameter =>
            {
                Assert.Equal("Enable", parameter.Name);
                Assert.Equal("bool", parameter.Kind);
                Assert.Equal(true, parameter.Default);
            },
            parameter =>
            {
                Assert.Equal("Glow", parameter.Name);
                Assert.Equal("color", parameter.Kind);
                var vector = Assert.IsType<List<object?>>(parameter.Default);
                Assert.Equal(1.0, Convert.ToDouble(vector[0], System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(0.0, Convert.ToDouble(vector[1], System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(0.0, Convert.ToDouble(vector[2], System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(1.0, Convert.ToDouble(vector[3], System.Globalization.CultureInfo.InvariantCulture));
            },
            parameter =>
            {
                Assert.Equal("Mask", parameter.Name);
                Assert.Equal("texture2d", parameter.Kind);
                Assert.Null(parameter.Default);
            });
    }

    [Fact]
    public void AnnotationParsesFromHandWrittenFxSource()
    {
        const string source = """
            #if OPENGL
            #define PS_SHADERMODEL ps_3_0
            #endif

            // @juicefx {"version":1,"source":"Shaders/Handmade.shaderfx","parameters":[{"name":"Strength","kind":"float","default":2}]}
            float Strength = 2;

            float4 MainPS() : COLOR { return 0; }
            """;

        var document = JuiceFxAnnotation.Parse(source);
        Assert.NotNull(document);
        Assert.Equal("Shaders/Handmade.shaderfx", document!.Source);
        var parameter = Assert.Single(document.Parameters);
        Assert.Equal("Strength", parameter.Name);
        Assert.Equal("float", parameter.Kind);
        Assert.Equal(2.0, Convert.ToDouble(parameter.Default, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AnnotationIsAbsentFromFilesWithoutOne()
    {
        Assert.Null(JuiceFxAnnotation.Parse("float4 MainPS() : COLOR { return 0; }"));
    }

    // ---------- helpers ----------

    private static void AssertFragment(string typeId, string expected, params (string InputPort, string Kind, object? Value)[] inputs)
    {
        var graph = new NodeGraph { Name = "Fragment", Nodes = { Node("target", typeId), Master() } };

        // Wire constants into the named input ports so the fragment reflects
        // meaningful values instead of port defaults.
        foreach (var (port, kind, value) in inputs)
        {
            var sourceId = $"in_{port}";
            var sourceType = kind == "color" ? "shader.const.color" : "shader.const.float";
            graph.Nodes.Add(Node(sourceId, sourceType, Props(("value", value))));
            graph.Edges.Add(Edge(sourceId, kind == "color" ? "color" : "value", "target", port));
        }

        // Route the node's first output into the master so it is reachable.
        var spec = JuiceFxNodeRegistry.ById[typeId];
        var outputPort = spec.Outputs.First().Id;
        var masterInput = PickMasterInput(spec);
        graph.Edges.Add(Edge("target", outputPort, "master", masterInput));

        var result = Emit(graph);
        Assert.True(result.Success, $"{typeId}: {string.Join("; ", result.Diagnostics.Select(d => d.Message))}");
        Assert.Equal(expected, FragmentOf(result.Source, "target"));
    }

    private static string PickMasterInput(JuiceFxNodeSpec spec) => JuiceFxHlsl.Rank(spec.Outputs.First().Type) switch
    {
        4 => "BaseColor",
        3 => "Lighting",
        _ => "Alpha",
    };
}
