using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Globalization;
using System.Linq;
using T2D.PixelGrid;

namespace Editor.Backend.Graphs;

/// <summary>Preview render mode requested for a <c>.noise</c> asset.</summary>
public enum NoisePreviewMode
{
    /// <summary>2D grayscale slice: sources sample their 2D overloads (Z stays unconnected).</summary>
    Slice2D,

    /// <summary>3D z-slice: sources sample their 3D overloads at one fixed Z, rasterized in 2D.</summary>
    Slice3D,

    /// <summary>Z-slice fog preview: the slice range is stacked from far (ZMax) to near (ZMin).</summary>
    Fog,
}

/// <summary>Resolved, clamped preview parameters.</summary>
public sealed record NoisePreviewParams(
    NoisePreviewMode Mode,
    int Width,
    int Height,
    float Span,
    float Z,
    float ZMin,
    float ZMax,
    int Slices,
    float FogAlpha)
{
    /// <summary>Tile-coordinate span covered by the preview width (and height for square previews).</summary>
    public const float DefaultSpan = 64f;

    public const int DefaultSize = 192;

    public const int MaxSize = 512;

    public const int DefaultSlices = 4;

    public const float DefaultFogAlpha = 0.45f;
}

/// <summary>One rendered preview: gray PNG bytes plus the sampled value range.</summary>
public sealed record NoisePreviewRaster(
    int Width,
    int Height,
    string Mode,
    float Min,
    float Max,
    byte[] PngBytes);

/// <summary>
/// Backend-side rasterizer for the <c>noise.preview</c> command. It renders a
/// <c>.noise</c> graph at its root output node by running the real runtime
/// graph evaluator (<see cref="GraphEvaluator"/> with the same default
/// evaluator registry) over a fixed sampling grid, so the preview shows
/// exactly what the runtime would sample — including <c>.curve</c> references
/// resolved through the host engine context.
///
/// Coordinate injection: noise source nodes take X/Y(/Z) as graph inputs. The
/// renderer wires one synthetic <c>preview.coordinates</c> node into every
/// unconnected X/Y (and Z, for the 3D modes) input and re-evaluates the graph
/// once per pixel with that pixel's tile coordinates. Already-connected
/// coordinate inputs are left untouched so authored graph wiring is respected.
/// The loaded graph is preview-owned and mutated in memory only.
/// </summary>
public static class NoisePreviewRenderer
{
    private const string CoordinateNodeId = "__preview_coords";

    /// <summary>Node-type id of the synthetic per-pixel coordinate source.</summary>
    internal const string CoordinateNodeTypeId = "preview.coordinates";

    /// <summary>
    /// Renders one preview. <paramref name="graph"/> must be owned by this call
    /// (loaded fresh or built from a request): the renderer wires preview
    /// coordinate edges into it in memory and never persists them.
    /// </summary>
    public static NoisePreviewRaster Render(
        NodeGraph graph,
        NoisePreviewParams parameters,
        IEngineContext? engineContext = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(parameters);

        var root = NoiseGraph.ValidateRootOutput(
            graph,
            string.IsNullOrWhiteSpace(graph.Name) ? "preview" : graph.Name);
        var rootPort = root.Outputs.FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"Root output node '{root.Id}' has no output port to sample.");

        var registry = BuildPreviewRegistry();
        var width = parameters.Width;
        var height = parameters.Height;
        float[] result;

        switch (parameters.Mode)
        {
            case NoisePreviewMode.Slice3D:
            {
                WireCoordinates(graph, wireZ: true);
                result = RasterSlice(
                    graph, registry, engineContext, root, rootPort.Id, parameters, parameters.Z);
                break;
            }

            case NoisePreviewMode.Fog:
            {
                WireCoordinates(graph, wireZ: true);
                result = RasterFog(
                    graph, registry, engineContext, root, rootPort.Id, parameters);
                break;
            }

            default:
            {
                WireCoordinates(graph, wireZ: false);
                result = RasterSlice(
                    graph, registry, engineContext, root, rootPort.Id, parameters, z: 0f);
                break;
            }
        }

        return new NoisePreviewRaster(
            width,
            height,
            parameters.Mode.ToString().ToLowerInvariant(),
            Min(result),
            Max(result),
            NoisePng.EncodeGray8(ToGray8(result), width, height));
    }

    /// <summary>
    /// Fixed sampling grid: pixel (x, y) maps to tile coordinates
    /// (span * x / width, span * y / height), so the preview covers
    /// <c>Span</c> tiles horizontally with square pixels. The graph evaluator
    /// runs once per pixel with the coordinates injected through the synthetic
    /// coordinate node; the root output port value is the sample.
    /// </summary>
    private static float[] RasterSlice(
        NodeGraph graph,
        NodeEvaluatorRegistry registry,
        IEngineContext? engineContext,
        GraphNode root,
        string rootPortId,
        NoisePreviewParams parameters,
        float z)
    {
        var values = new float[parameters.Width * parameters.Height];
        for (var pixelY = 0; pixelY < parameters.Height; pixelY++)
        {
            var ty = parameters.Span * pixelY / parameters.Height;
            for (var pixelX = 0; pixelX < parameters.Width; pixelX++)
            {
                var tx = parameters.Span * pixelX / parameters.Width;
                registry.Register(new CoordinateEvaluator(tx, ty, z));
                var result = GraphEvaluator.EvaluateNode(graph, root, registry, engineContext);
                values[pixelY * parameters.Width + pixelX] = result.TryGetOutput(root.Id, rootPortId, out var raw)
                    ? ToFloat(raw)
                    : 0f;
            }
        }

        return values;
    }

    /// <summary>
    /// Fog interpretation for the z range: the slices between ZMin and ZMax
    /// (evenly spaced, nearest at ZMin) are stacked back-to-front like layered
    /// fog — the farthest slice (ZMax) is the base image and every nearer
    /// slice is alpha-blended over it with <c>FogAlpha</c>, so nearby z levels
    /// dominate and deeper levels bleed through. Slices below one collapse to
    /// a single slice at ZMin.
    /// </summary>
    private static float[] RasterFog(
        NodeGraph graph,
        NodeEvaluatorRegistry registry,
        IEngineContext? engineContext,
        GraphNode root,
        string rootPortId,
        NoisePreviewParams parameters)
    {
        var slices = Math.Max(1, parameters.Slices);
        var zMin = MathF.Min(parameters.ZMin, parameters.ZMax);
        var zMax = MathF.Max(parameters.ZMin, parameters.ZMax);
        var alpha = Math.Clamp(parameters.FogAlpha, 0f, 1f);
        float[]? fogged = null;

        // Far to near: slice k = 0 sits at ZMin (near), k = slices-1 at ZMax
        // (far). The farthest slice seeds the accumulation; each nearer slice
        // is blended over it.
        for (var k = slices - 1; k >= 0; k--)
        {
            var t = slices == 1 ? 0f : (float)k / (slices - 1);
            var z = zMin + t * (zMax - zMin);
            var slice = RasterSlice(graph, registry, engineContext, root, rootPortId, parameters, z);
            if (fogged is null)
            {
                fogged = slice;
                continue;
            }

            for (var index = 0; index < fogged.Length; index++)
                fogged[index] = alpha * slice[index] + (1f - alpha) * fogged[index];
        }

        return fogged!;
    }

    /// <summary>
    /// Wires the synthetic coordinate node into every unconnected X/Y (and, on
    /// request, Z) data input of every node, then appends the coordinate node
    /// itself. Connected inputs are never overridden: authored wiring wins.
    /// </summary>
    private static void WireCoordinates(NodeGraph graph, bool wireZ)
    {
        var coordinates = new GraphNode { Id = CoordinateNodeId, TypeId = CoordinateNodeTypeId };
        coordinates.Outputs.Add(new NodePort
        {
            Id = "x",
            Name = "X",
            Type = "data:number",
            Direction = NodePortDirection.Output,
        });
        coordinates.Outputs.Add(new NodePort
        {
            Id = "y",
            Name = "Y",
            Type = "data:number",
            Direction = NodePortDirection.Output,
        });
        if (wireZ)
        {
            coordinates.Outputs.Add(new NodePort
            {
                Id = "z",
                Name = "Z",
                Type = "data:number",
                Direction = NodePortDirection.Output,
            });
        }

        foreach (var node in graph.Nodes)
        {
            if (string.Equals(node.Id, CoordinateNodeId, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var port in node.Inputs)
            {
                if (port.IsFlow || port.Direction != NodePortDirection.Input)
                    continue;

                var isCoordinate = string.Equals(port.Id, "x", StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(port.Id, "y", StringComparison.OrdinalIgnoreCase)
                                   || (wireZ && string.Equals(port.Id, "z", StringComparison.OrdinalIgnoreCase));
                if (!isCoordinate)
                    continue;

                if (graph.EdgesInto(node.Id)
                        .Any(edge => string.Equals(edge.ToPort, port.Id, StringComparison.OrdinalIgnoreCase)))
                    continue;

                graph.Edges.Add(new GraphEdge
                {
                    FromNode = CoordinateNodeId,
                    FromPort = port.Id,
                    ToNode = node.Id,
                    ToPort = port.Id,
                });
            }
        }

        graph.Nodes.Add(coordinates);
    }

    /// <summary>
    /// The same default evaluator set the runtime uses (<see
    /// cref="NodeEvaluatorRegistry.Default"/> mirrors this construction), so
    /// the preview evaluates through the production noise/math/curve
    /// evaluators.
    /// </summary>
    private static NodeEvaluatorRegistry BuildPreviewRegistry()
    {
        var registry = new NodeEvaluatorRegistry();
        SampleNodeEvaluators.RegisterInto(registry);
        DialogueNodeEvaluators.RegisterInto(registry);
        NoiseNodeEvaluators.RegisterInto(registry);
        MathNodeEvaluators.RegisterInto(registry);
        return registry;
    }

    /// <summary>
    /// Per-pixel coordinate source: its declared X/Y/Z outputs carry the tile
    /// coordinates of the pixel currently being rasterized. One instance is
    /// registered before each pixel's evaluation, so there is no ambient state
    /// and the render stays deterministic and single-pass.
    /// </summary>
    private sealed class CoordinateEvaluator : INodeEvaluator
    {
        private readonly float _x;
        private readonly float _y;
        private readonly float? _z;

        public CoordinateEvaluator(float x, float y, float? z)
        {
            _x = x;
            _y = y;
            _z = z;
        }

        public string NodeType => CoordinateNodeTypeId;

        public void Evaluate(NodeEvaluationContext context)
        {
            context.Outputs["x"] = _x;
            context.Outputs["y"] = _y;
            if (_z is { } z)
                context.Outputs["z"] = z;
        }
    }

    /// <summary>
    /// Values can arrive raw (-1..1) or normalized (0..1) depending on each
    /// source node's <c>normalized</c> property. When the slice dipped below
    /// zero it is treated as the raw flavor and shifted to 0..1; otherwise it
    /// is clamped. NaN reads as 0 so a broken input cannot blank the preview.
    /// </summary>
    private static byte[] ToGray8(float[] values)
    {
        var minimum = Min(values);
        var gray = new byte[values.Length];
        for (var index = 0; index < values.Length; index++)
        {
            var value = values[index];
            if (float.IsNaN(value))
                value = 0f;
            if (minimum < 0f)
                value = value * 0.5f + 0.5f;
            gray[index] = (byte)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f);
        }

        return gray;
    }

    private static float Min(float[] values)
    {
        var minimum = float.PositiveInfinity;
        foreach (var value in values)
            if (value < minimum)
                minimum = value;
        return float.IsFinite(minimum) ? minimum : 0f;
    }

    private static float Max(float[] values)
    {
        var maximum = float.NegativeInfinity;
        foreach (var value in values)
            if (value > maximum)
                maximum = value;
        return float.IsFinite(maximum) ? maximum : 0f;
    }

    private static float ToFloat(object? raw) => raw switch
    {
        float value => value,
        double value => (float)value,
        int value => value,
        long value => value,
        string text when float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        IConvertible convertible => convertible.ToSingle(CultureInfo.InvariantCulture),
        _ => 0f,
    };
}
