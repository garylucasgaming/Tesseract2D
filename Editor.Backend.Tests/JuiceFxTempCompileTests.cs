using Editor.Backend.Shaders.Codegen;
using Engine.Core.Runtime;
using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Temp one-file compile smoke: one real generated .fx compiled in-process
/// through the same content pipeline the project build uses (no mgfxc spawn),
/// verifying a compiled .mgfx is produced and — the plan's open risk — that
/// uniform defaults emitted as HLSL initializers survive into the compiled
/// effect.
/// </summary>
public sealed class JuiceFxTempCompileTests
{
    private static (NodeGraph Graph, string Source) EmitSource()
    {
        var graph = new NodeGraph
        {
            Name = "Smoke",
            Nodes =
            {
                Node("sprite", "shader.spriteTexture"),
                Node("boost", "shader.param.float", new()
                {
                    ["name"] = "Boost",
                    ["default"] = "1234.5",
                }),
                Node("master", "shader.master"),
            },
            Edges = { Edge("sprite", "rgba", "master", "BaseColor"), Edge("boost", "value", "master", "Alpha") },
        };

        var emitted = new JuiceFxShaderEmitter(graph, "Shaders/Smoke.shaderfx").Emit();
        Assert.True(emitted.Success, string.Join("; ", emitted.Diagnostics.Select(d => d.Message)));
        return (graph, emitted.Source!);
    }

    private static GraphNode Node(string id, string typeId, Dictionary<string, object?>? properties = null)
    {
        var node = new GraphNode { Id = id, TypeId = typeId };
        if (properties is not null)
        {
            node.Properties = properties;
        }

        if (JuiceFxNodeRegistry.ById.TryGetValue(typeId, out var spec))
        {
            foreach (var port in spec.Inputs)
            {
                node.Inputs.Add(new NodePort { Id = port.Id, Name = port.Name, Type = port.Type, Direction = NodePortDirection.Input, Required = port.Required });
            }

            foreach (var port in spec.Outputs)
            {
                node.Outputs.Add(new NodePort { Id = port.Id, Name = port.Name, Type = port.Type, Direction = NodePortDirection.Output });
            }
        }

        return node;
    }

    private static GraphEdge Edge(string fromNode, string fromPort, string toNode, string toPort) => new()
    {
        FromNode = fromNode,
        FromPort = fromPort,
        ToNode = toNode,
        ToPort = toPort,
    };

    [Fact]
    public void CompilesRealGeneratedFxInProcessAndUniformDefaultsSurvive()
    {
        var (_, source) = EmitSource();
        Assert.Contains("float Boost = 1234.5;", source, StringComparison.Ordinal);

        var service = new JuiceFxTempCompileService();
        var result = service.Compile(source, "Smoke");

        Assert.True(
            result.Success,
            "compile failed: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.NotNull(result.CompiledEffect);

        // Risk check (plan doc "Risks / gotchas"): do HLSL uniform
        // initializers survive into the compiled effect? Empirically on the
        // DesktopGL pipeline they do NOT — the MGFX blob carries the parameter
        // name but its default bytes are zeroed. Consequence: the runtime
        // cannot rely on effect defaults, so parameter defaults must be
        // seeded on the ShaderComponent by the Inspector (P3), exactly the
        // fallback the plan anticipated. If a future pipeline preserves
        // initializers, this assertion fails and flags the behavior change.
        var bytes = result.CompiledEffect!;
        // The preview path constructs Effect(device, bytes) directly, which
        // requires the raw MGFX payload — the pipeline's XNB container trips
        // its magic-byte check ("does not appear to be a MonoGame mgfx file").
        Assert.Equal("MGFX", Encoding.UTF8.GetString(bytes, 0, 4));
        var expectedDefault = BitConverter.GetBytes(1234.5f);
        Assert.Contains("Boost", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.True(
            IndexOf(bytes, expectedDefault) < 0,
            "The pipeline now PRESERVES the 1234.5 uniform default; re-verify the Inspector-seeding fallback decision (plan risk note).");
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {        for (var start = 0; start <= haystack.Length - needle.Length; start++)
        {
            var match = true;
            for (var index = 0; index < needle.Length; index++)
            {
                if (haystack[start + index] != needle[index])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return start;
            }
        }

        return -1;
    }
}

/// <summary>
/// Verifies the project content build's <c>*</c> wildcard tolerates
/// <c>.shaderfx</c> authoring files under <c>Assets/Shaders</c> (plan risk:
/// unknown extensions hit the wildcard). Runs the real DynamicBuilder over a
/// scratch assets folder once.
/// </summary>
public sealed class JuiceFxContentBuildWildcardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"t2d-juicefx-wild-{Guid.NewGuid():N}");

    public JuiceFxContentBuildWildcardTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Shaders"));
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Effects"));
        File.WriteAllText(
            Path.Combine(_root, "Assets", "Shaders", "Sample.shaderfx"),
            "Version: 1\nName: Sample\nNodes: []\nEdges: []\n");
        File.WriteAllText(
            Path.Combine(_root, "Assets", "Effects", "Sample.fx"),
            """
            #if OPENGL
            #define PS_SHADERMODEL ps_3_0
            #else
            #define PS_SHADERMODEL ps_4_0_level_9_1
            #endif
            float4 MainPS() : COLOR { return 0; }
            technique SpriteDrawing { pass P0 { PixelShader = compile PS_SHADERMODEL MainPS(); } };
            """);
    }

    [Fact]
    public void ContentBuildWildcardToleratesShaderFxSources()
    {
        var builder = new Engine.Content.Builder.DynamicBuilder { Logger = new Engine.Content.Builder.EngineContentLogger() };
        builder.Run(new MonoGame.Framework.Content.Pipeline.Builder.ContentBuilderParams
        {
            Mode = MonoGame.Framework.Content.Pipeline.Builder.ContentBuilderMode.Builder,
            WorkingDirectory = Path.Combine(_root, "Assets"),
            SourceDirectory = Path.Combine(_root, "Assets"),
            OutputDirectory = Path.Combine(_root, "Bin"),
            Platform = Microsoft.Xna.Framework.Content.Pipeline.TargetPlatform.DesktopGL,
        });

        var compiled = Directory
            .EnumerateFiles(Path.Combine(_root, "Bin"), "*.xnb", SearchOption.AllDirectories)
            .ToList();

        // The effect builds; the .shaderfx authoring file must not abort the
        // build (whether it is skipped silently or copied is the builder's
        // own default-importer decision).
        Assert.Contains(compiled, path => Path.GetFileName(path).Equals("Sample.xnb", StringComparison.OrdinalIgnoreCase));

        // No .shaderfx compiled artifact: authoring sources never become game content.
        Assert.DoesNotContain(compiled, path => path.Contains(".shaderfx", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(compiled, path => Path.GetFileName(path).Equals("Sample.xnb", StringComparison.OrdinalIgnoreCase) &&
                                                path.Contains("Shaders", StringComparison.OrdinalIgnoreCase));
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
