using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Editor.Backend.Shaders.Codegen;

/// <summary>
/// One parameter entry parsed from a generated <c>.fx</c>'s <c>@juicefx</c>
/// annotation. <see cref="Default"/> is a JSON-shaped value: number (float /
/// int), bool, number array (vector/color), or null (texture).
/// </summary>
/// <summary>
/// One parameter entry parsed from a generated <c>.fx</c>'s <c>@juicefx</c>
/// annotation. <see cref="Default"/> is a JSON-shaped value: number (float /
/// int), bool, number array (vector/color), or null (texture). <see cref="Min"/>
/// and <see cref="Max"/> are the optional slider bounds of the annotation's
/// <c>min</c>/<c>max</c> fields (null = unbounded; the Inspector renders a plain
/// numeric field when absent).
/// </summary>
public sealed record JuiceFxAnnotationParameter(
    string Name,
    string Kind,
    object? Default,
    double? Min = null,
    double? Max = null);

/// <summary>
/// The <c>@juicefx</c> metadata contract inside a generated shader: a
/// single-line JSON object on its own comment line. It is parsed from the
/// <c>.fx</c> <em>source text on disk</em> — never from the compiled effect
/// (comments do not survive compilation) — so hand-written effects can expose
/// parameters by adding the same line. Written by
/// <see cref="JuiceFxShaderEmitter"/>; parsed by the JuiceFX tool and the
/// Inspector (P3).
/// </summary>
public static class JuiceFxAnnotation
{
    public const string Prefix = "// @juicefx ";

    /// <summary>Serializes the annotation payload to its single-line JSON form (without the comment prefix).</summary>
    public static string Write(string sourceAssetKey, IReadOnlyList<JuiceFxParameter> parameters)
    {
        var parameterPayload = parameters.Select(parameter => new Dictionary<string, object?>
        {
            ["name"] = parameter.Name,
            ["kind"] = KindToString(parameter.Kind),
            ["default"] = ToJsonValue(parameter),
        });

        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["version"] = 1,
            ["source"] = sourceAssetKey,
            ["parameters"] = parameterPayload,
        });

        return payload;
    }

    /// <summary>
    /// Parses the <c>@juicefx</c> line out of a shader source text. Returns
    /// null when the file carries no annotation; throws when the annotation
    /// exists but is not valid single-line JSON.
    /// </summary>
    public static JuiceFxAnnotationDocument? Parse(string fxSourceText)
    {
        if (string.IsNullOrEmpty(fxSourceText))
        {
            return null;
        }

        string? line = null;
        foreach (var rawLine in fxSourceText.Split('\n'))
        {
            var trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith(Prefix, StringComparison.Ordinal))
            {
                line = trimmed[Prefix.Length..].Trim();
                break;
            }
        }

        if (line is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;

        var parameters = new List<JuiceFxAnnotationParameter>();
        if (root.TryGetProperty("parameters", out var parameterArray) &&
            parameterArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in parameterArray.EnumerateArray())
            {
                var name = entry.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                var kind = entry.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() : null;
                var hasDefault = entry.TryGetProperty("default", out var defaultElement);
                var defaultValue = hasDefault && defaultElement.ValueKind != JsonValueKind.Null
                    ? ToPlainValue(defaultElement)
                    : null;
                var min = entry.TryGetProperty("min", out var minElement) && minElement.ValueKind == JsonValueKind.Number
                    ? minElement.GetDouble()
                    : (double?)null;
                var max = entry.TryGetProperty("max", out var maxElement) && maxElement.ValueKind == JsonValueKind.Number
                    ? maxElement.GetDouble()
                    : (double?)null;

                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(kind))
                {
                    parameters.Add(new JuiceFxAnnotationParameter(name!, kind!, defaultValue, min, max));
                }
            }
        }

        return new JuiceFxAnnotationDocument(
            root.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.Number
                ? versionElement.GetInt32()
                : 1,
            root.TryGetProperty("source", out var sourceElement) ? sourceElement.GetString() ?? string.Empty : string.Empty,
            parameters);
    }

    private static string KindToString(JuiceFxParamKind kind) => kind switch
    {
        JuiceFxParamKind.Float => "float",
        JuiceFxParamKind.Int => "int",
        JuiceFxParamKind.Bool => "bool",
        JuiceFxParamKind.Float2 => "float2",
        JuiceFxParamKind.Float3 => "float3",
        JuiceFxParamKind.Float4 => "float4",
        JuiceFxParamKind.Color => "color",
        JuiceFxParamKind.Texture2D => "texture2d",
        _ => "float",
    };

    private static object? ToJsonValue(JuiceFxParameter parameter) => parameter.Kind switch
    {
        JuiceFxParamKind.Float => Round(parameter.Number),
        JuiceFxParamKind.Int => (int)parameter.Number,
        JuiceFxParamKind.Bool => parameter.Number != 0,
        JuiceFxParamKind.Float2 => new object?[] { Round(parameter.Vector.X), Round(parameter.Vector.Y) },
        JuiceFxParamKind.Float3 => new object?[]
        {
            Round(parameter.Vector.X), Round(parameter.Vector.Y), Round(parameter.Vector.Z),
        },
        JuiceFxParamKind.Float4 or JuiceFxParamKind.Color => new object?[]
        {
            Round(parameter.Vector.X), Round(parameter.Vector.Y), Round(parameter.Vector.Z), Round(parameter.Vector.W),
        },
        JuiceFxParamKind.Texture2D => null,
        _ => Round(parameter.Number),
    };

    private static double Round(float value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    private static object? ToPlainValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.TryGetInt64(out var integer)
            ? integer
            : element.TryGetDouble(out var real) ? real : element.GetRawText(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Array => element.EnumerateArray().Select(ToPlainValue).ToList(),
        _ => element.GetRawText(),
    };
}

/// <summary>Parsed <c>@juicefx</c> annotation: schema version, source asset key, and parameter list.</summary>
public sealed record JuiceFxAnnotationDocument(
    int Version,
    string Source,
    IReadOnlyList<JuiceFxAnnotationParameter> Parameters)
{
    /// <summary>Convenience lookup for the Inspector (P3) and tool.</summary>
    public JuiceFxAnnotationParameter? Find(string name) =>
        Parameters.FirstOrDefault(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal));
}
