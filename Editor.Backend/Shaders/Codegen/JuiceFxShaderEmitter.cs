using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;

namespace Editor.Backend.Shaders.Codegen;

/// <summary>One emitter diagnostic. Severity is "error" or "warning".</summary>
public sealed record JuiceFxShaderDiagnostic(
    string Severity,
    string Code,
    string Message,
    string? NodeId = null,
    string? PortId = null);

/// <summary>Kind of one exposed uniform, matching the <c>shader.param.*</c> node suffixes.</summary>
public enum JuiceFxParamKind
{
    Float,
    Int,
    Bool,
    Float2,
    Float3,
    Float4,
    Color,
    Texture2D,
}

/// <summary>One exposed uniform collected from the graph's param nodes (annotation + HLSL declaration).</summary>
public sealed record JuiceFxParameter(
    string Name,
    JuiceFxParamKind Kind,
    float Number,
    Vector4 Vector);

/// <summary>Result of emitting one JuiceFX graph.</summary>
public sealed record JuiceFxShaderEmitterResult(
    bool Success,
    string? Source,
    IReadOnlyList<JuiceFxShaderDiagnostic> Diagnostics,
    IReadOnlyDictionary<int, string> LineNodeMap,
    IReadOnlyList<JuiceFxParameter> Parameters)
{
    /// <summary>True when the pixel shader needs <c>Position : SV_POSITION</c> (screen-space nodes in use).</summary>
    public bool NeedsScreenPosition =>
        Source is not null && Source.Contains("float4 Position : SV_POSITION;", StringComparison.Ordinal);
}

/// <summary>
/// Pixel-only JuiceFX HLSL emitter. Walks the graph DFS post-order from the
/// master node's inputs in canonical order, converts port types at every edge
/// (<see cref="JuiceFxHlsl.Convert"/>), declares each node's statements as
/// deterministic <c>n&lt;index&gt;</c> locals, keeps a line→node-id map for
/// compile diagnostics, and writes the single-line <c>@juicefx</c> annotation
/// next to the uniform declarations. Deterministic by construction: identical
/// graphs always emit byte-identical shaders (golden tests rely on it).
/// </summary>
public sealed class JuiceFxShaderEmitter
{
    private const string MasterType = "shader.master";
    private const string NumPort = "data:number";
    private const string F2Port = "data:float2";
    private const string F3Port = "data:float3";
    private const string F4Port = "data:float4";

    private static readonly Regex IdentifierRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
    private static readonly Regex LocalNameRegex = new("^n[0-9]+$", RegexOptions.Compiled);

    /// <summary>Names the generated file already declares or the engine binds; param names may never collide with them.</summary>
    internal static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal)
    {
        "SpriteTexture", "SpriteTextureSampler", "MainPS", "SpritePixelInput", "SpriteDrawing", "P0",
        "EngineTime", "EngineScreenSize", "EngineLightMap", "MatrixTransform", "input",
    };

    /// <summary>HLSL keywords and common intrinsics a parameter name must not shadow.</summary>
    internal static readonly HashSet<string> HlslKeywords = new(StringComparer.Ordinal)
    {
        "asm", "asm_fragment", "auto", "bool", "break", "case", "catch", "cbuffer", "centroid", "class",
        "column_major", "compile", "const", "continue", "discard", "do", "double", "dword", "else", "export",
        "extern", "false", "float", "float1", "float2", "float3", "float4", "for", "half", "if", "in", "inline",
        "inout", "int", "int1", "int2", "int3", "int4", "interface", "long", "matrix", "namespace",
        "nointerpolation", "operator", "out", "packoffset", "pass", "pixelfragment", "precise", "private",
        "protected", "public", "register", "return", "row_major", "sampler", "sampler1D", "sampler2D",
        "sampler3D", "samplerCUBE", "sampler_state", "shared", "short", "signed", "sizeof", "snorm", "static",
        "string", "struct", "switch", "technique", "template", "texture", "Texture2D", "this", "throw", "true",
        "try", "typedef", "uniform", "union", "unorm", "unsigned", "vector", "vertexfragment", "void",
        "volatile", "while",
        "abs", "atan2", "ceil", "clamp", "clip", "cos", "cross", "ddx", "ddy", "degrees", "dot", "exp", "exp2",
        "floor", "frac", "fmod", "lerp", "length", "lit", "log", "log10", "log2", "max", "min", "modf", "mul",
        "normalize", "pow", "radians", "reflect", "refract", "round", "rsqrt", "saturate", "sin", "sincos",
        "sqrt", "step", "smoothstep", "tan", "tex2D", "transpose", "trunc",
    };

    private readonly NodeGraph _graph;
    private readonly string _sourceAssetKey;
    private readonly List<JuiceFxShaderDiagnostic> _diagnostics = new();

    // Emission state: statements accumulate during the DFS (post-order), the
    // header is written afterwards, and the full file is header + struct +
    // MainPS(body) + technique.
    private readonly List<(string Line, string? Node)> _bodyLines = new();
    private readonly Dictionary<string, (string Expression, string PortType)> _outputs =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _state = new(StringComparer.OrdinalIgnoreCase); // 0=unvisited, 1=emitting, 2=done
    private readonly List<JuiceFxParameter> _parameters = new();
    private readonly HashSet<string> _needsScreenPosition = new(StringComparer.OrdinalIgnoreCase);

    private int _localCounter;
    private string? _currentNodeId;
    private bool _pendingComment;

    public JuiceFxShaderEmitter(NodeGraph graph, string sourceAssetKey)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _sourceAssetKey = sourceAssetKey ?? string.Empty;
    }

    public JuiceFxShaderEmitterResult Emit()
    {
        var masters = _graph.Nodes
            .Where(node => string.Equals(node.TypeId, MasterType, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (masters.Count == 0)
        {
            Error("missingMaster", "The graph has no shader.master node.");
            return BuildResult();
        }

        for (var index = 1; index < masters.Count; index++)
        {
            Error("extraMaster",
                $"The graph declares {masters.Count} shader.master nodes; exactly one is allowed.",
                masters[index].Id);
        }

        foreach (var node in _graph.Nodes)
        {
            _state[node.Id] = 0;
            if (!JuiceFxNodeRegistry.IsSupported(node.TypeId))
            {
                Error("unknownNodeType", $"Node '{node.Id}' uses unsupported node type '{node.TypeId}'.", node.Id);
            }
        }

        CollectParameters();

        var master = masters[0];
        var masterSpec = JuiceFxNodeRegistry.ById[MasterType];

        // DFS post-order from the master's inputs, in canonical spec order
        // (BaseColor, Normal, Lighting, Emission, Alpha, AlphaClip).
        var baseColor = ResolveInputInternal(master, masterSpec.Inputs[0]);
        var normal = ResolveInputInternal(master, masterSpec.Inputs[1]);
        var lighting = ResolveInputInternal(master, masterSpec.Inputs[2]);
        var emission = ResolveInputInternal(master, masterSpec.Inputs[3]);
        var alpha = ResolveInputInternal(master, masterSpec.Inputs[4]);
        var alphaClip = ResolveInputInternal(master, masterSpec.Inputs[5]);

        var orphanIds = _graph.Nodes
            .Where(node => !string.Equals(node.TypeId, MasterType, StringComparison.OrdinalIgnoreCase) &&
                           _state.TryGetValue(node.Id, out var state) && state != 2)
            .Select(node => node.Id)
            .ToList();
        foreach (var orphanId in orphanIds)
        {
            Warn("orphanNode", $"Node '{orphanId}' is not connected to the master; it is not emitted.", orphanId);
        }

        if (_diagnostics.Any(diagnostic => diagnostic.Severity == "error"))
        {
            return BuildResult();
        }

        _currentNodeId = master.Id;
        _pendingComment = true;
        var masterLocal = DeclareLocal("float4", F4Port,
            $"float4({baseColor}.rgb * {lighting} + {emission}, {baseColor}.a * {alpha})");

        // AlphaClip = 0 / unconnected emits no clip() at all: clip(a - 0) is
        // not a no-op — it discards texels with a == 0, punching holes in
        // transparent sprite edges, and adds cost.
        if (FindIncomingEdge(_graph, master.Id, "AlphaClip") is not null)
        {
            BodyLine($"clip({masterLocal}.a - {alphaClip});", master.Id);
        }

        BodyLine($"return {masterLocal} * input.Color;", master.Id);
        _currentNodeId = null;

        var source = AssembleSource();
        return BuildResult(source);
    }

    // ---------- Input resolution (DFS) ----------

    private string ResolveInputInternal(GraphNode node, JuiceFxPortSpec port)
    {
        var edge = FindIncomingEdge(_graph, node.Id, port.Id);

        if (edge is null)
        {
            return port.DefaultExpression ?? FallbackExpression(port.Type);
        }

        var sourceNode = _graph.FindNode(edge.FromNode);
        if (sourceNode is null)
        {
            Error("danglingEdge",
                $"Node '{node.Id}' input '{port.Id}' references missing node '{edge.FromNode}'.", node.Id, port.Id);
            return FallbackExpression(port.Type);
        }

        EmitNode(sourceNode);

        if (!_outputs.TryGetValue(Key(sourceNode.Id, edge.FromPort), out var output))
        {
            Error("missingOutput",
                $"Node '{sourceNode.Id}' has no resolvable output '{edge.FromPort}' (input '{port.Id}' on '{node.Id}').",
                node.Id, port.Id);
            return FallbackExpression(port.Type);
        }

        try
        {
            return JuiceFxHlsl.Convert(output.Expression, output.PortType, port.Type);
        }
        catch (InvalidOperationException exception)
        {
            Error("typeMismatch", exception.Message + $" (edge into '{node.Id}.{port.Id}').", node.Id, port.Id);
            return FallbackExpression(port.Type);
        }
    }

    internal string ResolveInput(JuiceFxNodeEmitContext context, string portId, string requestedType)
    {
        var spec = context.Spec.Inputs.FirstOrDefault(port =>
            string.Equals(port.Id, portId, StringComparison.OrdinalIgnoreCase));
        if (spec is null)
        {
            return FallbackExpression(requestedType);
        }

        return ResolveInputInternal(context.Node, spec);
    }

    internal (string Expression, string PortType) ResolveInputRaw(JuiceFxNodeEmitContext context, string portId)
    {
        var edge = FindIncomingEdge(_graph, context.Node.Id, portId);
        if (edge is null)
        {
            var spec = context.Spec.Inputs.FirstOrDefault(port =>
                string.Equals(port.Id, portId, StringComparison.OrdinalIgnoreCase));
            return (spec?.DefaultExpression ?? "0", "data:number");
        }

        var sourceNode = _graph.FindNode(edge.FromNode)!;
        EmitNode(sourceNode);
        if (_outputs.TryGetValue(Key(sourceNode.Id, edge.FromPort), out var output))
        {
            return output;
        }

        return ("0", "data:number");
    }

    internal GraphEdge? FindIncomingEdge(NodeGraph graph, string nodeId, string portId) =>
        graph.Edges.FirstOrDefault(edge =>
            string.Equals(edge.ToNode, nodeId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(edge.ToPort, portId, StringComparison.OrdinalIgnoreCase));

    private void EmitNode(GraphNode node)
    {
        if (_state.TryGetValue(node.Id, out var existing) && existing == 1)
        {
            Error("cycle", $"Node '{node.Id}' is part of a cycle; JuiceFX graphs must be acyclic.", node.Id);
            return;
        }

        if (_state.TryGetValue(node.Id, out var done) && done == 2)
        {
            return; // Already emitted (memoized).
        }

        if (!JuiceFxNodeRegistry.ById.TryGetValue(node.TypeId, out var spec))
        {
            _state[node.Id] = 2;
            Error("unknownNodeType", $"Node '{node.Id}' uses unsupported node type '{node.TypeId}'.", node.Id);
            return;
        }

        _state[node.Id] = 1;
        if (spec.NeedsScreenPosition)
        {
            _needsScreenPosition.Add(node.Id);
        }

        // Nested input resolution may emit deeper nodes first; restore the
        // caller's current node so its own statements still attribute to it.
        var previousNodeId = _currentNodeId;
        var previousPendingComment = _pendingComment;
        _currentNodeId = node.Id;
        _pendingComment = true;

        try
        {
            var context = new JuiceFxNodeEmitContext(this, _graph, node, spec);
            spec.Emit(context);
        }
        catch (Exception exception)
        {
            Error("emitFailed", $"Node '{node.Id}' ({node.TypeId}) failed to emit: {exception.Message}", node.Id);
        }

        _state[node.Id] = 2;
        _currentNodeId = previousNodeId;
        _pendingComment = previousPendingComment;
    }

    // ---------- Locals & parameters ----------

    /// <summary>Declares a <c>floatN nX = rhs;</c> statement and optionally registers it as one of the current node's outputs.</summary>
    internal string DeclareLocal(string hlslType, string portType, string rhs, bool registerAsOutput = false, string? portId = null)
    {
        if (_pendingComment && _currentNodeId is not null)
        {
            BodyLine($"// node:{_currentNodeId}", _currentNodeId);
            _pendingComment = false;
        }

        var name = $"n{_localCounter++}";
        BodyLine($"{hlslType} {name} = {rhs};", _currentNodeId);

        if (registerAsOutput && _currentNodeId is not null && portId is not null)
        {
            _outputs[Key(_currentNodeId, portId)] = (name, portType);
        }

        return name;
    }

    internal void SetOutput(string nodeId, string portId, string expression, string portType) =>
        _outputs[Key(nodeId, portId)] = (expression, portType);

    internal string RequireParamName(JuiceFxNodeEmitContext context)
    {
        var name = (context.Property("name") as string)?.Trim() ?? string.Empty;
        return ValidateParamName(name, context.Node.Id, out _)
            ? name
            : FallbackParamName(context.Node.Id);
    }

    internal float PropertyNumber(GraphNode node, string id, float fallback)
    {
        var value = node.Properties.TryGetValue(id, out var found) ? found : null;
        return TryGetNumber(value, out var number) ? number : fallback;
    }

    internal Vector4 PropertyColor(GraphNode node, string id, Vector4 fallback)
    {
        var value = node.Properties.TryGetValue(id, out var found) ? found : null;
        return TryGetColor(value, out var color) ? color : fallback;
    }

    private bool ValidateParamName(string name, string nodeId, out string failureCode)
    {
        failureCode = string.Empty;
        if (name.Length == 0)
        {
            Error("paramNameMissing", $"Parameter node '{nodeId}' has no Name.", nodeId);
            failureCode = "paramNameMissing";
            return false;
        }

        if (!IdentifierRegex.IsMatch(name) || ReservedNames.Contains(name) || LocalNameRegex.IsMatch(name) ||
            HlslKeywords.Contains(name))
        {
            Error("paramNameInvalid",
                $"Parameter name '{name}' on '{nodeId}' is reserved or not a valid HLSL identifier.", nodeId);
            failureCode = "paramNameInvalid";
            return false;
        }

        return true;
    }

    private string FallbackParamName(string nodeId)
    {
        var sanitized = IdentifierRegex.Replace(nodeId, "_");
        var candidate = "p_" + sanitized;
        return IdentifierRegex.IsMatch(candidate) && !ReservedNames.Contains(candidate) &&
               !HlslKeywords.Contains(candidate)
            ? candidate
            : "p_param";
    }

    private void CollectParameters()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in _graph.Nodes)
        {
            var kind = node.TypeId switch
            {
                "shader.param.float" => JuiceFxParamKind.Float,
                "shader.param.int" => JuiceFxParamKind.Int,
                "shader.param.bool" => JuiceFxParamKind.Bool,
                "shader.param.vector2" => JuiceFxParamKind.Float2,
                "shader.param.vector3" => JuiceFxParamKind.Float3,
                "shader.param.vector4" => JuiceFxParamKind.Float4,
                "shader.param.color" => JuiceFxParamKind.Color,
                "shader.param.texture2d" => JuiceFxParamKind.Texture2D,
                // Lighting param nodes expose float3 uniforms the same way.
                "shader.lightDirection" => JuiceFxParamKind.Float3,
                "shader.lightColor" => JuiceFxParamKind.Float3,
                _ => (JuiceFxParamKind?)null,
            };

            if (kind is null)
            {
                continue;
            }

            var name = (node.Properties.TryGetValue("name", out var raw) ? raw as string : null)?.Trim() ?? string.Empty;
            if (!ValidateParamName(name, node.Id, out _))
            {
                continue;
            }

            if (!seen.Add(name))
            {
                Error("paramNameDuplicate", $"Parameter name '{name}' is used by more than one param node.", node.Id);
                continue;
            }

            var number = TryGetNumber(Property(node, "default"), out var parsed) ? parsed : 0f;
            var vector = kind == JuiceFxParamKind.Color
                ? TryGetColor(Property(node, "default"), out var color) ? color : Vector4.One
                : TryGetVector(Property(node, "default"), out var parsedVector) ? parsedVector : Vector4.Zero;

            _parameters.Add(new JuiceFxParameter(name, kind.Value, number, vector));
        }
    }

    private static object? Property(GraphNode node, string id) =>
        node.Properties.TryGetValue(id, out var value) ? value : null;

    // ---------- Full-file assembly ----------

    private string AssembleSource()
    {
        var lines = new List<string>
        {
            "#if OPENGL",
            // ps_3_0 has no POSITION0 pixel-shader input semantic; the screen
            // position arrives as VPOS (MojoShader maps it to gl_FragCoord).
            "#define SV_POSITION VPOS",
            "#define PS_SHADERMODEL ps_3_0",
            "#else",
            "#define PS_SHADERMODEL ps_4_0_level_9_1",
            "#endif",
            string.Empty,
            "Texture2D SpriteTexture;",
            "sampler2D SpriteTextureSampler = sampler_state { Texture = <SpriteTexture>; };",
            string.Empty,
            "// @juicefx " + JuiceFxAnnotation.Write(_sourceAssetKey, _parameters),
            string.Empty,
        };

        var declaredUniforms = false;
        foreach (var parameter in _parameters)
        {
            declaredUniforms = true;
            switch (parameter.Kind)
            {
                case JuiceFxParamKind.Float:
                    lines.Add($"float {parameter.Name} = {JuiceFxHlsl.FormatNumber(parameter.Number)};");
                    break;

                case JuiceFxParamKind.Int:
                    lines.Add($"int {parameter.Name} = {((int)parameter.Number).ToString(CultureInfo.InvariantCulture)};");
                    break;

                case JuiceFxParamKind.Bool:
                    lines.Add($"bool {parameter.Name} = {JuiceFxHlsl.FormatBool(parameter.Number != 0)};");
                    break;

                case JuiceFxParamKind.Float2:
                    lines.Add(
                        $"float2 {parameter.Name} = float2({JuiceFxHlsl.FormatNumber(parameter.Vector.X)}, {JuiceFxHlsl.FormatNumber(parameter.Vector.Y)});");
                    break;

                case JuiceFxParamKind.Float3:
                    lines.Add(
                        $"float3 {parameter.Name} = float3({JuiceFxHlsl.FormatNumber(parameter.Vector.X)}, {JuiceFxHlsl.FormatNumber(parameter.Vector.Y)}, {JuiceFxHlsl.FormatNumber(parameter.Vector.Z)});");
                    break;

                case JuiceFxParamKind.Float4:
                case JuiceFxParamKind.Color:
                    lines.Add($"float4 {parameter.Name} = {JuiceFxHlsl.FormatVector(parameter.Vector)};");
                    break;

                case JuiceFxParamKind.Texture2D:
                    lines.Add($"Texture2D {parameter.Name};");
                    lines.Add(
                        $"sampler2D {parameter.Name}Sampler = sampler_state {{ Texture = <{parameter.Name}>; MinFilter = Linear; MagFilter = Linear; }};");
                    break;
            }
        }

        if (declaredUniforms)
        {
            lines.Add(string.Empty);
        }

        // Built-in uniforms are declared only when the emitted body actually
        // references them: the engine's binder sets them only when the effect
        // declares the parameter. EngineLightMap (B5 contract stub) is a
        // texture, so it gets a sampler alongside the declaration.
        var bodyText = string.Join("\n", _bodyLines.Select(line => line.Line));
        var builtIns = new List<string>();
        if (bodyText.Contains("EngineTime", StringComparison.Ordinal))
        {
            builtIns.Add("float EngineTime;");
        }

        if (bodyText.Contains("EngineScreenSize", StringComparison.Ordinal))
        {
            builtIns.Add("float2 EngineScreenSize;");
        }

        // Screen-space nodes build UVs from SV_POSITION (gl_FragCoord on
        // DesktopGL: bottom-up, window-relative); the engine's binder supplies
        // the device viewport origin so they divide out the letterbox/editor
        // viewport offset (see JuiceFxNodeRegistry's screenUv note).
        if (bodyText.Contains("EngineViewportOrigin", StringComparison.Ordinal))
        {
            builtIns.Add("float2 EngineViewportOrigin;");
        }

        if (bodyText.Contains("EngineLightMap", StringComparison.Ordinal))
        {
            builtIns.Add("Texture2D EngineLightMap;");
            builtIns.Add(
                "sampler2D EngineLightMapSampler = sampler_state { Texture = <EngineLightMap>; MinFilter = Linear; MagFilter = Linear; };");
        }

        if (builtIns.Count > 0)
        {
            lines.AddRange(builtIns);
            lines.Add(string.Empty);
        }

        lines.Add("struct SpritePixelInput");
        lines.Add("{");
        if (_needsScreenPosition.Count > 0)
        {
            lines.Add("    float4 Position : SV_POSITION;");
        }

        lines.Add("    float4 Color : COLOR0;");
        lines.Add("    float2 TextureCoordinates : TEXCOORD0;");
        lines.Add("};");
        lines.Add(string.Empty);
        lines.Add("float4 MainPS(SpritePixelInput input) : COLOR");
        lines.Add("{");

        foreach (var (text, _) in _bodyLines)
        {
            lines.Add("    " + text);
        }

        lines.Add("}");
        lines.Add(string.Empty);
        lines.Add("technique SpriteDrawing");
        lines.Add("{");
        lines.Add("    pass P0");
        lines.Add("    {");
        lines.Add("        PixelShader = compile PS_SHADERMODEL MainPS();");
        lines.Add("    }");
        lines.Add("};");

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    // ---------- Plumbing ----------

    private static string FallbackExpression(string portType) => JuiceFxHlsl.Rank(portType) switch
    {
        2 => "float2(0, 0)",
        3 => "float3(0, 0, 0)",
        4 => "float4(1, 1, 1, 1)",
        _ => "0",
    };

    private static string Key(string nodeId, string portId) => nodeId + "." + portId;

    private void BodyLine(string text, string? node = null) => _bodyLines.Add((text, node));

    private void Error(string code, string message, string? nodeId = null, string? portId = null) =>
        _diagnostics.Add(new JuiceFxShaderDiagnostic("error", code, message, nodeId, portId));

    private void Warn(string code, string message, string? nodeId = null, string? portId = null) =>
        _diagnostics.Add(new JuiceFxShaderDiagnostic("warning", code, message, nodeId, portId));

    private JuiceFxShaderEmitterResult BuildResult(string? source = null)
    {
        // Line map covers the assembled file (1-based), including the header
        // offset, so compile diagnostics that reference "line N" resolve to
        // the node that owns that statement.
        var headerOffset = 0;
        if (source is not null)
        {
            var sourceLines = source.Split('\n');
            headerOffset = 0;
            for (var index = 0; index < sourceLines.Length; index++)
            {
                if (sourceLines[index].TrimEnd('\r') == "float4 MainPS(SpritePixelInput input) : COLOR")
                {
                    headerOffset = index + 1; // 1-based number of the first body line
                    break;
                }
            }
        }

        var map = new Dictionary<int, string>();
        for (var index = 0; index < _bodyLines.Count; index++)
        {
            if (_bodyLines[index].Node is { } nodeId)
            {
                // The MainPS declaration line is headerOffset (1-based) and the
                // opening brace follows it, so body line i sits at
                // headerOffset + i + 2.
                map[headerOffset + index + 2] = nodeId;
            }
        }

        return new JuiceFxShaderEmitterResult(
            _diagnostics.All(diagnostic => diagnostic.Severity != "error") && source is not null,
            source,
            _diagnostics,
            map,
            _parameters);
    }

    // ---------- Property value parsing (YAML values or normalized JSON) ----------

    internal static bool TryGetNumber(object? value, out float number)
    {
        switch (value)
        {
            case bool flag:
                number = flag ? 1f : 0f;
                return true;

            case long integer:
                number = integer;
                return true;

            case int integer:
                number = integer;
                return true;

            case double real:
                number = (float)real;
                return true;

            case float real:
                number = real;
                return true;

            case string text:
                return float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);

            default:
                number = 0f;
                return false;
        }
    }

    private static bool TryGetVector(object? value, out Vector4 vector)
    {
        vector = Vector4.Zero;
        var components = new List<float>();

        switch (value)
        {
            case string text:
                foreach (var part in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    {
                        return false;
                    }

                    components.Add(number);
                }

                break;

            case IEnumerable<object?> list:
                foreach (var item in list)
                {
                    if (!TryGetNumber(item, out var number))
                    {
                        return false;
                    }

                    components.Add(number);
                }

                break;

            default:
                return false;
        }

        if (components.Count is < 1 or > 4)
        {
            return false;
        }

        var componentsArray = components.ToArray();
        vector = new Vector4(
            componentsArray.Length > 0 ? componentsArray[0] : 0f,
            componentsArray.Length > 1 ? componentsArray[1] : 0f,
            componentsArray.Length > 2 ? componentsArray[2] : 0f,
            componentsArray.Length > 3 ? componentsArray[3] : 0f);
        return true;
    }

    private static bool TryGetColor(object? value, out Vector4 color)
    {
        color = Vector4.Zero;

        if (TryGetVector(value, out var vector))
        {
            color = vector;
            return true;
        }

        if (value is not string text)
        {
            return false;
        }

        var hex = text.Trim().TrimStart('#');
        if (hex.Length is 6 or 8 && hex.All(Uri.IsHexDigit))
        {
            byte r = byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte g = byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte b = byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte a = hex.Length == 8
                ? byte.Parse(hex.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : (byte)255;
            color = new Vector4(r / 255f, g / 255f, b / 255f, a / 255f);
            return true;
        }

        return false;
    }
}
