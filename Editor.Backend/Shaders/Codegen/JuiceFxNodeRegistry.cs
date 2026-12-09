using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Editor.Backend.Shaders.Codegen;

/// <summary>One typed port in the JuiceFX codegen registry. <see cref="DefaultExpression"/> is the HLSL substituted when the port is unconnected.</summary>
public sealed record JuiceFxPortSpec(
    string Id,
    string Name,
    string Type,
    bool Required = false,
    string? DefaultExpression = null);

/// <summary>
/// Codegen shape of one JuiceFX node type: typed ports plus the C# emitter
/// that turns the node into HLSL. This registry is keyed by the same
/// <c>shader.*</c> ids as the <c>*.nodetype.yaml</c> descriptors in
/// <c>Editor.Backend/Graphs/NodeTypes/</c> — descriptors are pure editor
/// metadata, emission behavior lives here (no HLSL in YAML for v1). A
/// contract test asserts both sets stay in sync.
/// </summary>
public sealed class JuiceFxNodeSpec
{
    public required string TypeId { get; init; }

    public IReadOnlyList<JuiceFxPortSpec> Inputs { get; init; } = Array.Empty<JuiceFxPortSpec>();

    public IReadOnlyList<JuiceFxPortSpec> Outputs { get; init; } = Array.Empty<JuiceFxPortSpec>();

    /// <summary>True when the pixel shader needs <c>Position : SV_POSITION</c> (future screen-space nodes).</summary>
    public bool NeedsScreenPosition { get; init; }

    public Action<JuiceFxNodeEmitContext> Emit { get; init; } = _ => { };
}

/// <summary>
/// Per-node emission context. Inputs are resolved recursively (post-order);
/// outputs are either plain expressions or locals declared with
/// <see cref="DeclareLocal"/>, which hands out the deterministic
/// <c>n&lt;index&gt;</c> variable names.
/// </summary>
public sealed class JuiceFxNodeEmitContext
{
    private readonly JuiceFxShaderEmitter _emitter;

    internal JuiceFxNodeEmitContext(JuiceFxShaderEmitter emitter, NodeGraph graph, GraphNode node, JuiceFxNodeSpec spec)
    {
        _emitter = emitter;
        Graph = graph;
        Node = node;
        Spec = spec;
    }

    public NodeGraph Graph { get; }

    public GraphNode Node { get; }

    public JuiceFxNodeSpec Spec { get; }

    public object? Property(string id) => Node.Properties.TryGetValue(id, out var value) ? value : null;

    /// <summary>Resolves the param node's uniform name, failing validation when absent.</summary>
    public string RequireParamName() => _emitter.RequireParamName(this);

    /// <summary>Reads a numeric property, falling back when absent or unparsable.</summary>
    public float PropertyNumber(string id, float fallback) => _emitter.PropertyNumber(Node, id, fallback);

    /// <summary>Reads a color property (hex string, CSV or number array), falling back when absent.</summary>
    public Vector4 PropertyColor(string id, Vector4 fallback) => _emitter.PropertyColor(Node, id, fallback);

    /// <summary>Resolves an input port recursively and converts it to the requested port type.</summary>
    public string Input(string portId, string requestedType) => _emitter.ResolveInput(this, portId, requestedType);

    /// <summary>Resolves an input port without conversion, returning the raw expression and its port type.</summary>
    public (string Expression, string PortType) InputResolved(string portId) => _emitter.ResolveInputRaw(this, portId);

    /// <summary>True when the input port has at least one incoming edge.</summary>
    public bool IsConnected(string portId) => _emitter.FindIncomingEdge(Graph, Node.Id, portId) is not null;

    /// <summary>Registers an output as a plain HLSL expression (no local).</summary>
    public void OutputExpression(string portId, string expression)
        => _emitter.SetOutput(Node.Id, portId, expression, PortType(portId));

    /// <summary>Registers an output whose actual port type differs from the declared one (native-rank nodes).</summary>
    public void OutputExpressionTyped(string portId, string expression, string actualPortType)
        => _emitter.SetOutput(Node.Id, portId, expression, actualPortType);

    /// <summary>
    /// Declares a local <c>floatN nX = rhs;</c> statement and registers the
    /// local name as the given output port's expression.
    /// </summary>
    public string DeclareLocal(string portId, string requestedType, string rhs)
        => _emitter.DeclareLocal(HlslType(requestedType), PortTypeOf(requestedType), rhs, registerAsOutput: true, portId);

    /// <summary>Declares an intermediate <c>floatN nX = rhs;</c> statement without registering an output.</summary>
    public string DeclareScratch(string requestedType, string rhs)
        => _emitter.DeclareLocal(HlslType(requestedType), PortTypeOf(requestedType), rhs);

    private static string HlslType(string requestedType) => requestedType switch
    {
        "data:float2" => "float2",
        "data:float3" => "float3",
        "data:float4" => "float4",
        _ => "float",
    };

    private string PortType(string portId)
    {
        var port = Spec.Outputs.First(port => string.Equals(port.Id, portId, StringComparison.OrdinalIgnoreCase));
        return port.Type;
    }

    private static string PortTypeOf(string requestedType)
        => requestedType switch
        {
            "data:float2" => "data:float2",
            "data:float3" => "data:float3",
            "data:float4" => "data:float4",
            _ => "data:number",
        };
}

/// <summary>
/// HLSL helpers shared by the emitter: numeric-family conversion (scalar→vector
/// broadcast, vector→scalar <c>.x</c>, float4→float3 <c>.rgb</c>, float3→float4
/// append 1, float2→float3 append 0) and invariant-culture number formatting.
/// </summary>
public static class JuiceFxHlsl
{
    public const string SpriteTextureName = "SpriteTexture";
    public const string SpriteTextureSamplerName = "SpriteTextureSampler";

    /// <summary>Port-type rank: 1 = scalar (number/float), 2..4 = floatN. 0 = non-numeric.</summary>
    public static int Rank(string portType) => (portType ?? string.Empty).ToLowerInvariant() switch
    {
        "data:number" or "data:float" => 1,
        "data:float2" => 2,
        "data:float3" => 3,
        "data:float4" => 4,
        _ => 0,
    };

    public static bool IsTextureType(string portType) =>
        string.Equals(portType, "data:texture2d", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Converts an expression of <paramref name="fromType"/> into
    /// <paramref name="toType"/>. Both must be the numeric family; texture
    /// ports pass through unchanged (they are only ever texture→texture).
    /// </summary>
    public static string Convert(string expression, string fromType, string toType)
    {
        if (IsTextureType(fromType) || IsTextureType(toType))
        {
            if (!IsTextureType(fromType) || !IsTextureType(toType))
            {
                throw new InvalidOperationException("Texture ports only connect to texture ports.");
            }

            return expression;
        }

        var from = Rank(fromType);
        var to = Rank(toType);
        if (from == 0 || to == 0)
        {
            throw new InvalidOperationException($"Cannot convert port type '{fromType}' to '{toType}'.");
        }

        if (from == to)
        {
            return expression;
        }

        if (from == 1)
        {
            // Scalar → vector broadcast.
            return to switch
            {
                2 => $"float2({expression}, {expression})",
                3 => $"float3({expression}, {expression}, {expression})",
                _ => $"float4({expression}, {expression}, {expression}, {expression})",
            };
        }

        if (to == 1)
        {
            // Vector → scalar: .x
            return $"{expression}.x";
        }

        if (from > to)
        {
            // Truncate: float4→float3 = .rgb, float3/float4→float2 = .xy
            return to == 3 ? $"{expression}.rgb" : $"{expression}.xy";
        }

        // Vector widen: float2→float3 append 0, float3→float4 append 1,
        // float2→float4 append (0, 1).
        return to switch
        {
            3 when from == 2 => $"float3({expression}, 0)",
            4 when from == 3 => $"float4({expression}, 1)",
            4 => $"float4({expression}, 0, 1)",
            _ => throw new InvalidOperationException($"Cannot convert port type '{fromType}' to '{toType}'."),
        };
    }

    public static string FormatNumber(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string FormatBool(bool value) => value ? "true" : "false";

    public static string FormatVector(Vector4 value) =>
        $"float4({FormatNumber(value.X)}, {FormatNumber(value.Y)}, {FormatNumber(value.Z)}, {FormatNumber(value.W)})";
}

/// <summary>
/// Registry of every JuiceFX v1 node type the codegen can emit. The set must
/// match the <c>shader.*</c> descriptors (contract test).
/// </summary>
public static class JuiceFxNodeRegistry
{
    private const string Num = "data:number";
    private const string F2 = "data:float2";
    private const string F3 = "data:float3";
    private const string F4 = "data:float4";
    private const string Tex = "data:texture2d";

    private const string DefaultUv = "input.TextureCoordinates";
    private const string White = "float4(1, 1, 1, 1)";

    public static IReadOnlyList<JuiceFxNodeSpec> All { get; } = Build();

    public static IReadOnlyDictionary<string, JuiceFxNodeSpec> ById { get; } =
        All.ToDictionary(spec => spec.TypeId, StringComparer.Ordinal);

    public static bool IsSupported(string typeId) => ById.ContainsKey(typeId ?? string.Empty);

    private static JuiceFxPortSpec In(string id, string name, string type, bool required = false, string? fallback = null) =>
        new(id, name, type, required, fallback);

    private static JuiceFxPortSpec Out(string id, string name, string type) => new(id, name, type, false, null);    private static List<JuiceFxNodeSpec> Build()
    {
        var specs = new List<JuiceFxNodeSpec>();

        // ---------- Input ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.spriteTexture",
            Inputs = new[] { In("uv", "UV", F2, false, DefaultUv) },
            Outputs = new[]
            {
                Out("rgba", "RGBA", F4), Out("rgb", "RGB", F3),
                Out("r", "R", Num), Out("g", "G", Num), Out("b", "B", Num), Out("a", "A", Num),
            },
            Emit = context =>
            {
                var uv = context.Input("uv", F2);
                var local = context.DeclareLocal("rgba", F4, $"tex2D({JuiceFxHlsl.SpriteTextureSamplerName}, {uv})");
                context.OutputExpression("rgb", $"{local}.rgb");
                context.OutputExpression("r", $"{local}.r");
                context.OutputExpression("g", $"{local}.g");
                context.OutputExpression("b", $"{local}.b");
                context.OutputExpression("a", $"{local}.a");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.uv",
            Outputs = new[] { Out("uv", "UV", F2) },
            Emit = context => context.OutputExpression("uv", DefaultUv),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.vertexColor",
            Outputs = new[] { Out("color", "Color", F4) },
            Emit = context => context.OutputExpression("color", "input.Color"),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            // Screen UV needs the pixel shader's SV_POSITION input; the emitter
            // adds the struct field and the built-in uniforms only when a
            // screen-space node is present. On DesktopGL SV_POSITION is
            // gl_FragCoord: bottom-up and window-relative, so the expression
            // divides out the device viewport origin (EngineViewportOrigin —
            // (0,0) in render-target-bound paths) and flips Y back to the
            // top-left-origin space every engine render target uses (the
            // alignment convention documented at LightingSystem's composite).
            TypeId = "shader.screenUv",
            NeedsScreenPosition = true,
            Outputs = new[] { Out("uv", "UV", F2) },
            Emit = context => context.DeclareLocal(
                "uv",
                F2,
                "float2(input.Position.x - EngineViewportOrigin.x, EngineScreenSize.y - (input.Position.y - EngineViewportOrigin.y)) / EngineScreenSize"),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.time",
            Outputs = new[] { Out("time", "Time", Num) },
            Emit = context => context.OutputExpression("time", "EngineTime"),
        });

        // ---------- Params (uniform property nodes) ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.float",
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.int",
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.bool",
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.vector2",
            Outputs = new[] { Out("value", "Value", F2) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.vector3",
            Outputs = new[] { Out("value", "Value", F3) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.vector4",
            Outputs = new[] { Out("value", "Value", F4) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.color",
            Outputs = new[] { Out("value", "Value", F4) },
            Emit = context => context.OutputExpression("value", context.RequireParamName()),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.param.texture2d",
            Outputs = new[] { Out("tex", "Texture", Tex) },
            Emit = context => context.OutputExpression("tex", context.RequireParamName()),
        });

        // ---------- Constants ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.const.float",
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context => context.OutputExpression(
                "value", JuiceFxHlsl.FormatNumber(context.PropertyNumber("value", 0f))),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.const.color",
            Outputs = new[] { Out("color", "Color", F4) },
            Emit = context => context.OutputExpression(
                "color", JuiceFxHlsl.FormatVector(context.PropertyColor("value", Vector4.One))),
        });

        // ---------- UV ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.uv.tilingOffset",
            Inputs = new[]
            {
                In("uv", "UV", F2, false, DefaultUv),
                In("tiling", "Tiling", F2, false, "float2(1, 1)"),
                In("offset", "Offset", F2, false, "float2(0, 0)"),
            },
            Outputs = new[] { Out("uv", "UV", F2) },
            Emit = context =>
            {
                var uv = context.Input("uv", F2);
                var tiling = context.Input("tiling", F2);
                var offset = context.Input("offset", F2);
                var local = context.DeclareLocal("uv", F2, $"{uv} * {tiling} + {offset}");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.uv.rotate",
            Inputs = new[]
            {
                In("uv", "UV", F2, false, DefaultUv),
                In("angle", "Angle", Num, false, "0"),
                In("center", "Center", F2, false, "float2(0.5, 0.5)"),
            },
            Outputs = new[] { Out("uv", "UV", F2) },
            Emit = context =>
            {
                var uv = context.Input("uv", F2);
                var angle = context.Input("angle", Num);
                var center = context.Input("center", F2);
                var delta = context.DeclareScratch(F2, $"{uv} - {center}");
                var cos = context.DeclareScratch(Num, $"cos({angle})");
                var sin = context.DeclareScratch(Num, $"sin({angle})");
                context.DeclareLocal("uv", F2,
                    $"{center} + float2({delta}.x * {cos} - {delta}.y * {sin}, {delta}.x * {sin} + {delta}.y * {cos})");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.uv.polar",
            Inputs = new[]
            {
                In("uv", "UV", F2, false, DefaultUv),
                In("center", "Center", F2, false, "float2(0.5, 0.5)"),
            },
            Outputs = new[] { Out("uv", "UV", F2) },
            Emit = context =>
            {
                var uv = context.Input("uv", F2);
                var center = context.Input("center", F2);
                var delta = context.DeclareScratch(F2, $"{uv} - {center}");
                context.DeclareLocal("uv", F2,
                    $"float2(length({delta}), atan2({delta}.y, {delta}.x) * 0.15915494 + 0.5)");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.uv.scroll",
            Inputs = new[]
            {
                In("uv", "UV", F2, false, DefaultUv),
                In("speed", "Speed", F2, false, "float2(0, 0)"),
            },
            Outputs = new[] { Out("uv", "UV", F2) },
            Emit = context =>
            {
                var uv = context.Input("uv", F2);
                var speed = context.Input("speed", F2);
                context.DeclareLocal("uv", F2, $"{uv} + {speed} * EngineTime");
            },
        });

        // ---------- Math ----------

        BinaryMath(specs, "shader.math.add", (a, b) => $"{a} + {b}");
        BinaryMath(specs, "shader.math.subtract", (a, b) => $"{a} - {b}");
        BinaryMath(specs, "shader.math.multiply", (a, b) => $"{a} * {b}");
        BinaryMath(specs, "shader.math.divide", (a, b) => $"{a} / {b}");
        BinaryMath(specs, "shader.math.lerp", (a, b) => throw new NotSupportedException(), third: "t",
            fallbackT: "0.5", three: (a, b, t) => $"lerp({a}, {b}, {t})");
        BinaryMath(specs, "shader.math.min", (a, b) => $"min({a}, {b})");
        BinaryMath(specs, "shader.math.max", (a, b) => $"max({a}, {b})");

        UnaryMath(specs, "shader.math.saturate", x => $"saturate({x})");
        UnaryMath(specs, "shader.math.abs", x => $"abs({x})");
        UnaryMath(specs, "shader.math.sin", x => $"sin({x})");
        UnaryMath(specs, "shader.math.cos", x => $"cos({x})");

        // Length/Normalize preserve the input's native rank (a float3 in gives
        // a float3 out) instead of truncating through the scalar port type.
        specs.Add(NativeRankMath("shader.math.length", x => $"length({x})", _ => 1));
        specs.Add(NativeRankMath("shader.math.normalize", x => $"normalize({x})", rank => rank));

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.math.clamp",
            Inputs = new[]
            {
                In("x", "X", Num, true, "0"),
                In("min", "Min", Num, true, "0"),
                In("max", "Max", Num, true, "1"),
            },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var x = context.Input("x", Num);
                var min = context.Input("min", Num);
                var max = context.Input("max", Num);
                context.DeclareLocal("value", Num, $"clamp({x}, {min}, {max})");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.math.power",
            Inputs = new[]
            {
                In("x", "X", Num, true, "0"),
                In("exponent", "Exponent", Num, true, "2"),
            },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var x = context.Input("x", Num);
                var exponent = context.Input("exponent", Num);
                context.DeclareLocal("value", Num, $"pow({x}, {exponent})");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.math.step",
            Inputs = new[]
            {
                In("edge", "Edge", Num, true, "0"),
                In("x", "X", Num, true, "0"),
            },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var edge = context.Input("edge", Num);
                var x = context.Input("x", Num);
                context.DeclareLocal("value", Num, $"step({edge}, {x})");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.math.smoothstep",
            Inputs = new[]
            {
                In("edge0", "Edge0", Num, true, "0"),
                In("edge1", "Edge1", Num, true, "1"),
                In("x", "X", Num, true, "0"),
            },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var edge0 = context.Input("edge0", Num);
                var edge1 = context.Input("edge1", Num);
                var x = context.Input("x", Num);
                context.DeclareLocal("value", Num, $"smoothstep({edge0}, {edge1}, {x})");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.math.remap",
            Inputs = new[]
            {
                In("value", "Value", Num, true, "0"),
                In("inMin", "In Min", Num, false, "-1"),
                In("inMax", "In Max", Num, false, "1"),
                In("outMin", "Out Min", Num, false, "0"),
                In("outMax", "Out Max", Num, false, "1"),
            },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var value = context.Input("value", Num);
                var inMin = context.Input("inMin", Num);
                var inMax = context.Input("inMax", Num);
                var outMin = context.Input("outMin", Num);
                var outMax = context.Input("outMax", Num);
                context.DeclareLocal(
                    "value",
                    Num,
                    $"{outMin} + ({value} - {inMin}) * ({outMax} - {outMin}) / ({inMax} - {inMin})");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            // Dot converts both operands to the wider of the two types so a
            // float3 dot does not silently become a float4 dot with a padded 1.
            TypeId = "shader.math.dot",
            Inputs = new[]
            {
                In("a", "A", Num, true, "0"),
                In("b", "B", Num, true, "0"),
            },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var (exprA, typeA) = context.InputResolved("a");
                var (exprB, typeB) = context.InputResolved("b");
                var rank = Math.Max(JuiceFxHlsl.Rank(typeA), JuiceFxHlsl.Rank(typeB));
                var wide = rank switch { 2 => F2, 3 => F3, 4 => F4, _ => Num };
                var a = rank > 1 ? JuiceFxHlsl.Convert(exprA, typeA, wide) : exprA;
                var b = rank > 1 ? JuiceFxHlsl.Convert(exprB, typeB, wide) : exprB;
                context.DeclareLocal("value", Num, $"dot({a}, {b})");
            },
        });

        // ---------- Vector ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.vector.split",
            Inputs = new[] { In("rgba", "RGBA", F4, false, White) },
            Outputs = new[]
            {
                Out("r", "R", Num), Out("g", "G", Num), Out("b", "B", Num), Out("a", "A", Num),
                Out("rgb", "RGB", F3), Out("rgba", "RGBA", F4),
            },
            Emit = context =>
            {
                var rgba = context.Input("rgba", F4);
                context.OutputExpression("rgba", rgba);
                context.OutputExpression("rgb", $"{rgba}.rgb");
                context.OutputExpression("r", $"{rgba}.r");
                context.OutputExpression("g", $"{rgba}.g");
                context.OutputExpression("b", $"{rgba}.b");
                context.OutputExpression("a", $"{rgba}.a");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.vector.combine",
            Inputs = new[]
            {
                In("r", "R", Num, false, "0"),
                In("g", "G", Num, false, "0"),
                In("b", "B", Num, false, "0"),
                In("a", "A", Num, false, "1"),
            },
            Outputs = new[] { Out("rgba", "RGBA", F4), Out("rgb", "RGB", F3), Out("rg", "RG", F2) },
            Emit = context =>
            {
                var r = context.Input("r", Num);
                var g = context.Input("g", Num);
                var b = context.Input("b", Num);
                var a = context.Input("a", Num);
                var local = context.DeclareLocal("rgba", F4, $"float4({r}, {g}, {b}, {a})");
                context.OutputExpression("rgb", $"{local}.rgb");
                context.OutputExpression("rg", $"{local}.rg");
            },
        });

        // ---------- Color ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.color.grayscale",
            Inputs = new[] { In("color", "Color", F4, false, White) },
            Outputs = new[] { Out("gray", "Gray", F3) },
            Emit = context =>
            {
                var color = context.Input("color", F4);
                context.DeclareLocal("gray", F3, $"dot({color}.rgb, float3(0.299, 0.587, 0.114)).xxx");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.color.posterize",
            Inputs = new[]
            {
                In("color", "Color", F4, false, White),
                In("steps", "Steps", Num, false, "4"),
            },
            Outputs = new[] { Out("color", "Color", F4) },
            Emit = context =>
            {
                var color = context.Input("color", F4);
                var steps = context.Input("steps", Num);
                context.DeclareLocal("color", F4,
                    $"float4(floor({color}.rgb * {steps}) / max({steps}, 1), {color}.a)");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.color.contrastBrightness",
            Inputs = new[]
            {
                In("color", "Color", F4, false, White),
                In("contrast", "Contrast", Num, false, "1"),
                In("brightness", "Brightness", Num, false, "0"),
            },
            Outputs = new[] { Out("color", "Color", F4) },
            Emit = context =>
            {
                var color = context.Input("color", F4);
                var contrast = context.Input("contrast", Num);
                var brightness = context.Input("brightness", Num);
                context.DeclareLocal("color", F4,
                    $"float4(({color}.rgb - 0.5) * {contrast} + 0.5 + {brightness}, {color}.a)");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.color.tint",
            Inputs = new[]
            {
                In("color", "Color", F4, false, White),
                In("tint", "Tint", F4, false, White),
            },
            Outputs = new[] { Out("color", "Color", F4) },
            Emit = context =>
            {
                var color = context.Input("color", F4);
                var tint = context.Input("tint", F4);
                context.DeclareLocal("color", F4, $"{color} * {tint}");
            },
        });

        // ---------- Texture ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.sampleTexture",
            Inputs = new[]
            {
                In("tex", "Texture", Tex, true),
                In("uv", "UV", F2, false, DefaultUv),
            },
            Outputs = new[]
            {
                Out("rgba", "RGBA", F4), Out("rgb", "RGB", F3),
                Out("r", "R", Num), Out("g", "G", Num), Out("b", "B", Num), Out("a", "A", Num),
            },
            Emit = context =>
            {
                var tex = context.Input("tex", Tex);
                var uv = context.Input("uv", F2);
                var local = context.DeclareLocal("rgba", F4, $"tex2D({tex}Sampler, {uv})");
                context.OutputExpression("rgb", $"{local}.rgb");
                context.OutputExpression("r", $"{local}.r");
                context.OutputExpression("g", $"{local}.g");
                context.OutputExpression("b", $"{local}.b");
                context.OutputExpression("a", $"{local}.a");
            },
        });

        specs.Add(new JuiceFxNodeSpec
        {
            // Normal maps unpack RGB-only (locked decision #6): DirectX assumes
            // +Y up, the OpenGL variant flips the green channel. DXT5nm and the
            // premultiply import problems are B5 integration work.
            TypeId = "shader.sampleNormalMap",
            Inputs = new[]
            {
                In("tex", "Texture", Tex, true),
                In("uv", "UV", F2, false, DefaultUv),
                In("strength", "Strength", Num, false, "1"),
            },
            Outputs = new[] { Out("normal", "Normal", F3) },
            Emit = context =>
            {
                var tex = context.Input("tex", Tex);
                var uv = context.Input("uv", F2);
                var strength = context.Input("strength", Num);
                var sampled = context.DeclareScratch(F4, $"tex2D({tex}Sampler, {uv})");
                var openGl = string.Equals(
                    context.Property("unpack") as string, "RGB-OpenGL", StringComparison.OrdinalIgnoreCase);
                var unpacked = context.DeclareScratch(
                    F3,
                    openGl
                        ? $"float3({sampled}.r * 2 - 1, 1 - {sampled}.g * 2, {sampled}.b * 2 - 1)"
                        : $"{sampled}.rgb * 2 - 1");
                // Strength blends the unpacked normal toward flat (0, 0, 1).
                context.DeclareLocal("normal", F3, $"lerp(float3(0, 0, 1), {unpacked}, saturate({strength}))");
            },
        });

        // ---------- Lighting ----------

        // Light direction/color are param-shaped nodes: their `name` property
        // becomes the uniform, they join the @juicefx annotation as float3
        // parameters, and the Inspector edits them like any other param.
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.lightDirection",
            Outputs = new[] { Out("direction", "Direction", F3) },
            Emit = context => context.OutputExpression("direction", context.RequireParamName()),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.lightColor",
            Outputs = new[] { Out("color", "Color", F3) },
            Emit = context => context.OutputExpression("color", context.RequireParamName()),
        });

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.lightAmbient",
            Outputs = new[] { Out("color", "Color", F3) },
            Emit = context =>
            {
                var color = context.PropertyColor("value", new Vector4(0.2f, 0.2f, 0.2f, 1f));
                context.OutputExpression(
                    "color",
                    $"float3({JuiceFxHlsl.FormatNumber(color.X)}, {JuiceFxHlsl.FormatNumber(color.Y)}, {JuiceFxHlsl.FormatNumber(color.Z)})");
            },
        });

        specs.Add(LambertNode("shader.lightNL", dot => $"saturate({dot})"));
        specs.Add(LambertNode("shader.lightHalfLambert", dot => $"saturate({dot} * 0.5 + 0.5)"));

        specs.Add(new JuiceFxNodeSpec
        {
            // Samples the reserved EngineLightMap built-in (B5 Tier 2) at
            // screen UV. The LightingSystem binds the accumulated lightmap
            // (decision 16: white fallback when nothing was accumulated this
            // frame; the preview's debug texture wins there). The screen UV
            // normalizes gl_FragCoord the same way shader.screenUv does —
            // viewport origin + Y flip to the engine's top-left-origin lightmap
            // space (alignment convention documented at LightingSystem).
            TypeId = "shader.lightMap",
            NeedsScreenPosition = true,
            Inputs = new[] { In("strength", "Strength", Num, false, "1") },
            Outputs = new[] { Out("light", "Light", F3) },
            Emit = context =>
            {
                var strength = context.Input("strength", Num);
                var screenUv = context.DeclareScratch(
                    F2,
                    "float2(input.Position.x - EngineViewportOrigin.x, EngineScreenSize.y - (input.Position.y - EngineViewportOrigin.y)) / EngineScreenSize");
                context.DeclareLocal("light", F3, $"tex2D(EngineLightMapSampler, {screenUv}).rgb * {strength}");
            },
        });

        // ---------- Master ----------

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = "shader.master",
            Inputs = new[]
            {
                In("BaseColor", "Base Color", F4, true, White),
                In("Normal", "Normal", F3, false, "float3(0, 0, 1)"),
                In("Lighting", "Lighting", F3, false, "float3(1, 1, 1)"),
                In("Emission", "Emission", F3, false, "float3(0, 0, 0)"),
                In("Alpha", "Alpha", Num, false, "1"),
                In("AlphaClip", "Alpha Clip", Num, false, "0"),
            },
            Outputs = Array.Empty<JuiceFxPortSpec>(),
            Emit = _ => throw new InvalidOperationException("The master node is emitted by the emitter, not the registry."),
        });

        return specs;
    }

    private static void BinaryMath(
        List<JuiceFxNodeSpec> specs,
        string typeId,
        Func<string, string, string> render,
        string? third = null,
        string? fallbackT = null,
        Func<string, string, string, string>? three = null)
    {
        var inputs = new List<JuiceFxPortSpec>
        {
            In("a", "A", Num, true, "0"),
            In("b", "B", Num, true, "0"),
        };
        if (third is not null)
        {
            inputs.Add(In(third, "T", Num, true, fallbackT));
        }

        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = typeId,
            Inputs = inputs,
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var a = context.Input("a", Num);
                var b = context.Input("b", Num);
                var expression = three is not null
                    ? three(a, b, context.Input(third!, Num))
                    : render(a, b);
                context.DeclareLocal("value", Num, expression);
            },
        });
    }

    private static void UnaryMath(List<JuiceFxNodeSpec> specs, string typeId, Func<string, string> render) =>
        specs.Add(new JuiceFxNodeSpec
        {
            TypeId = typeId,
            Inputs = new[] { In("x", "X", Num, true, "0") },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context => context.DeclareLocal("value", Num, render(context.Input("x", Num))),
        });

    /// <summary>
    /// N·L / Half-Lambert: saturate(dot(normal, direction)) shaped by the
    /// lambert callback, scaled by the light color and offset by ambient. v1
    /// has no float3 math nodes, so the color/ambient composition lives on the
    /// node's optional float3 inputs (all defaulting to neutral).
    /// </summary>
    private static JuiceFxNodeSpec LambertNode(string typeId, Func<string, string> shape) => new()
    {
        TypeId = typeId,
        Inputs = new[]
        {
            In("normal", "Normal", F3, false, "float3(0, 0, 1)"),
            In("direction", "Light Direction", F3, false, "float3(0, 0, 1)"),
            In("color", "Light Color", F3, false, "float3(1, 1, 1)"),
            In("ambient", "Ambient", F3, false, "float3(0, 0, 0)"),
        },
        Outputs = new[] { Out("light", "Light", F3) },
        Emit = context =>
        {
            var normal = context.Input("normal", F3);
            var direction = context.Input("direction", F3);
            var color = context.Input("color", F3);
            var ambient = context.Input("ambient", F3);
            context.DeclareLocal(
                "light", F3,
                $"{ambient} + {color} * {shape($"dot({normal}, {direction})")}.xxx");
        },
    };

    private static JuiceFxNodeSpec NativeRankMath(string typeId, Func<string, string> render, Func<int, int> outputRank) =>
        new()
        {
            TypeId = typeId,
            Inputs = new[] { In("x", "X", Num, true, "0") },
            Outputs = new[] { Out("value", "Value", Num) },
            Emit = context =>
            {
                var (expression, sourceType) = context.InputResolved("x");
                var rank = Math.Max(1, JuiceFxHlsl.Rank(sourceType));
                var actualType = outputRank(rank) switch { 2 => F2, 3 => F3, 4 => F4, _ => Num };
                context.OutputExpressionTyped("value", render(expression), actualType);
            },
        };
}
