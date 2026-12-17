using Editor.Backend.Scenes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Editor.Backend.Shaders;

/// <summary>Kind of one shader parameter in DTO form; matches the <c>@juicefx</c> annotation strings.</summary>
public static class ShaderParamKindNames
{
    public const string Float = "float";
    public const string Int = "int";
    public const string Bool = "bool";
    public const string Float2 = "float2";
    public const string Float3 = "float3";
    public const string Float4 = "float4";
    public const string Color = "color";
    public const string Texture2D = "texture2d";

    /// <summary>Maps the engine's <see cref="ShaderParameterKind"/> to its annotation string.</summary>
    public static string FromEngine(ShaderParameterKind kind) => kind switch
    {
        ShaderParameterKind.Float => Float,
        ShaderParameterKind.Int => Int,
        ShaderParameterKind.Bool => Bool,
        ShaderParameterKind.Vector2 => Float2,
        ShaderParameterKind.Vector3 => Float3,
        ShaderParameterKind.Vector4 => Float4,
        ShaderParameterKind.Color => Color,
        ShaderParameterKind.Texture => Texture2D,
        _ => Float,
    };

    /// <summary>
    /// Maps an annotation kind string back to the engine kind. Unknown strings
    /// (a hand-written annotation with a new kind) fall back to Float so the
    /// value stays editable and bindable instead of dropping the parameter.
    /// </summary>
    public static ShaderParameterKind ToEngine(string kind) => kind switch
    {
        Int => ShaderParameterKind.Int,
        Bool => ShaderParameterKind.Bool,
        Float2 => ShaderParameterKind.Vector2,
        Float3 => ShaderParameterKind.Vector3,
        Float4 => ShaderParameterKind.Vector4,
        Color => ShaderParameterKind.Color,
        Texture2D => ShaderParameterKind.Texture,
        _ => ShaderParameterKind.Float,
    };
}

/// <summary>One parameter of a described effect: name, kind, JSON-shaped default, optional slider bounds.</summary>
public sealed record ShaderParamMetaDto(string Name, string Kind, object? Default, double? Min, double? Max);

/// <summary>One typed parameter value currently stored on a <c>ShaderComponent</c>.</summary>
public sealed record ShaderParamValueDto(string Name, string Kind, object? Value);

/// <summary>Result of <c>shader.params.describe</c>: the annotation parsed from the .fx source on disk.</summary>
public sealed record ShaderParamsDescribeDto(
    string EffectKey,
    bool FileExists,
    bool Annotated,
    string? Source,
    IReadOnlyList<ShaderParamMetaDto> Parameters);

/// <summary>Result of <c>shader.params.get</c>/<c>shader.params.set</c>.</summary>
public sealed record ShaderParamsGetDto(
    string EntityId,
    string ComponentType,
    string EffectKey,
    IReadOnlyList<ShaderParamValueDto> Parameters);

/// <summary>Command input for <c>shader.params.set</c>.</summary>
public sealed class ShaderParamsSetRequest
{
    public string? EntityId { get; set; }
    public string? ComponentType { get; set; }
    public List<ShaderParamValueDto>? Parameters { get; set; }
}

/// <summary>
/// Backs the Inspector's dedicated Shader Parameters section (P3): reads the
/// <c>@juicefx</c> annotation from the .fx <em>source on disk</em> (never the
/// compiled effect), reads the typed values stored on the live component, and
/// writes them back through <see cref="ShaderComponent.SetParameters"/> so the
/// lazy batch-group signature invalidates. Writing seeds missing parameters
/// from the annotation's defaults and prunes stored values whose parameter no
/// longer exists in the annotation (hand-written .fx without an annotation is
/// written through unchanged). Legacy <c>Color</c>/<c>Strength</c> fields stay
/// serialized; the Inspector hides them when a same-named parameter exists.
/// </summary>
public sealed class ShaderParameterService
{
    private readonly EditorSceneSession _session;

    public ShaderParameterService(EditorSceneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>
    /// Parses the <c>@juicefx</c> annotation from <c>Assets/Effects/&lt;effectKey&gt;.fx</c>
    /// source on disk. A missing file or an absent annotation yields a
    /// normalized empty result (not an error) so unannotated hand-written
    /// effects render an empty section.
    /// </summary>
    public ShaderParamsDescribeDto Describe(string effectKey)
    {
        var key = NormalizeEffectKey(effectKey);
        var path = EffectSourcePath(key);

        if (!File.Exists(path))
        {
            return new ShaderParamsDescribeDto(key, FileExists: false, Annotated: false, Source: null, Parameters: Array.Empty<ShaderParamMetaDto>());
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (IOException)
        {
            return new ShaderParamsDescribeDto(key, FileExists: true, Annotated: false, Source: null, Parameters: Array.Empty<ShaderParamMetaDto>());
        }

        var document = Editor.Backend.Shaders.Codegen.JuiceFxAnnotation.Parse(text);
        if (document is null)
        {
            return new ShaderParamsDescribeDto(key, FileExists: true, Annotated: false, Source: null, Parameters: Array.Empty<ShaderParamMetaDto>());
        }

        var parameters = document.Parameters.Select(parameter => new ShaderParamMetaDto(
            parameter.Name,
            parameter.Kind,
            parameter.Default,
            parameter.Min,
            parameter.Max)).ToList();

        return new ShaderParamsDescribeDto(key, FileExists: true, Annotated: true, document.Source, parameters);
    }

    /// <summary>Reads the typed parameters stored on the selected entity's ShaderComponent.</summary>
    public ShaderParamsGetDto Get(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        return ToGetDto(entityId, componentType, component);
    }

    /// <summary>
    /// Writes a typed parameter list onto the component. Against an annotated
    /// effect: parameters missing from the input are seeded from their
    /// annotation default and stored values whose parameter was removed from
    /// the annotation are pruned; the result is a value for every annotation
    /// parameter. Against an unannotated effect the input is written as given
    /// (coerced to the stored kind). Mutates through
    /// <see cref="ShaderComponent.SetParameters"/> so the signature cache
    /// invalidates and the sprite re-buckets.
    /// </summary>
    public ShaderParamsGetDto Set(string entityId, string componentType, IEnumerable<ShaderParamValueDto>? parameters)
    {
        var component = RequireComponent(entityId, componentType);
        var input = (parameters ?? Enumerable.Empty<ShaderParamValueDto>()).ToList();

        // Latest value wins on duplicate names; blank names are dropped.
        var byName = new Dictionary<string, ShaderParamValueDto>(StringComparer.Ordinal);
        foreach (var entry in input)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
            {
                continue;
            }

            byName[entry.Name.Trim()] = entry;
        }

        var describe = Describe(component.EffectPath);
        var merged = new List<ShaderParameterValue>();

        if (describe.Annotated)
        {
            foreach (var meta in describe.Parameters)
            {
                byName.TryGetValue(meta.Name, out var entry);
                merged.Add(ToEngineValue(meta, entry));
            }
        }
        else
        {
            foreach (var entry in byName.Values)
            {
                merged.Add(ToEngineValue(entry.Kind, entry.Value, entry.Name));
            }
        }

        component.SetParameters(merged);
        return ToGetDto(entityId, componentType, component);
    }

    // ---------- internals ----------

    private static ShaderParamsGetDto ToGetDto(string entityId, string componentType, ShaderComponent component)
        => new(
            entityId,
            componentType,
            NormalizeEffectKey(component.EffectPath),
            component.Parameters.Select(ToValueDto).ToList());

    private static ShaderParamValueDto ToValueDto(ShaderParameterValue parameter)
        => new(parameter.Name, ShaderParamKindNames.FromEngine(parameter.Kind), ToJsonValue(parameter));

    private static object? ToJsonValue(ShaderParameterValue parameter) => parameter.Kind switch
    {
        ShaderParameterKind.Float => Round(parameter.Number),
        ShaderParameterKind.Int => (int)parameter.Number,
        ShaderParameterKind.Bool => parameter.Number != 0f,
        ShaderParameterKind.Vector2 => new[] { Round(parameter.Vector.X), Round(parameter.Vector.Y) },
        ShaderParameterKind.Vector3 => new[] { Round(parameter.Vector.X), Round(parameter.Vector.Y), Round(parameter.Vector.Z) },
        ShaderParameterKind.Vector4 or ShaderParameterKind.Color => new[]
        {
            Round(parameter.Vector.X), Round(parameter.Vector.Y), Round(parameter.Vector.Z), Round(parameter.Vector.W),
        },
        ShaderParameterKind.Texture => parameter.TexturePath,
        _ => Round(parameter.Number),
    };

    private static double Round(float value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Builds one engine value for an annotation parameter, taking the stored
    /// value when present (coerced to the annotated kind) and falling back to
    /// the annotation default.
    /// </summary>
    private static ShaderParameterValue ToEngineValue(ShaderParamMetaDto meta, ShaderParamValueDto? entry)
    {
        var value = entry is null ? meta.Default : entry.Value;
        return ToEngineValue(meta.Kind, value, meta.Name);
    }

    private static ShaderParameterValue ToEngineValue(string kindName, object? value, string name)
    {
        var kind = ShaderParamKindNames.ToEngine(kindName);
        var parameter = new ShaderParameterValue { Name = name, Kind = kind };
        value = UnwrapJson(value);

        switch (kind)
        {
            case ShaderParameterKind.Bool:
                parameter.Number = value is bool flag
                    ? flag ? 1f : 0f
                    : ToNumber(value, 0f) != 0f ? 1f : 0f;
                break;
            case ShaderParameterKind.Int:
                parameter.Number = (float)Math.Round(ToNumber(value, 0f), MidpointRounding.AwayFromZero);
                break;
            case ShaderParameterKind.Float:
                parameter.Number = ToNumber(value, 0f);
                break;
            case ShaderParameterKind.Vector2:
            case ShaderParameterKind.Vector3:
            case ShaderParameterKind.Vector4:
            case ShaderParameterKind.Color:
                parameter.Vector = ToVector(value);
                break;
            case ShaderParameterKind.Texture:
                parameter.TexturePath = value as string;
                break;
        }

        return parameter;
    }

    /// <summary>
    /// Converts a <see cref="JsonElement"/> (as produced when the transport
    /// deserializes <see cref="ShaderParamValueDto.Value"/>) into the plain CLR
    /// value the coercion helpers already understand. Number/string/true/false
    /// elements map to double/string/bool exactly like the string-payload path;
    /// arrays unwrap each entry so vector coercion keeps working.
    /// </summary>
    private static object? UnwrapJson(object? value)
    {
        if (value is not JsonElement element)
        {
            return value;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Array => element.EnumerateArray()
                .Select(entry => (object?)UnwrapJson(entry))
                .ToList(),
            _ => null,
        };
    }

    private static float ToNumber(object? value, float fallback)
    {
        value = UnwrapJson(value);
        return value switch
        {
            null => fallback,
            bool flag => flag ? 1f : 0f,
            sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToSingle(value, CultureInfo.InvariantCulture),
            float or double or decimal => Convert.ToSingle(value, CultureInfo.InvariantCulture),
            string text when float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => fallback,
        };
    }

    /// <summary>
    /// Vector/color coercion: number arrays (or hex strings like
    /// <c>#ff8800</c> / <c>#rrggbbaa</c>) map to xyzw; missing components stay
    /// 0 and extra ones are dropped. Anything unreadable is zero.
    /// </summary>
    private static Microsoft.Xna.Framework.Vector4 ToVector(object? value)
    {
        value = UnwrapJson(value);
        if (value is string text)
        {
            return ParseHex(text);
        }

        if (value is not System.Collections.IEnumerable enumerable || value is string)
        {
            return Microsoft.Xna.Framework.Vector4.Zero;
        }

        var components = new List<float>(4);
        foreach (var entry in enumerable)
        {
            if (components.Count >= 4)
            {
                break;
            }

            components.Add(ToNumber(entry, 0f));
        }

        return new Microsoft.Xna.Framework.Vector4(
            components.Count > 0 ? components[0] : 0f,
            components.Count > 1 ? components[1] : 0f,
            components.Count > 2 ? components[2] : 0f,
            components.Count > 3 ? components[3] : 0f);
    }

    private static Microsoft.Xna.Framework.Vector4 ParseHex(string text)
    {
        var hex = text.Trim().TrimStart('#');
        if (hex.Length is not (6 or 8))
        {
            return Microsoft.Xna.Framework.Vector4.Zero;
        }

        float Channel(int offset) =>
            int.TryParse(hex.Substring(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var channel)
                ? channel / 255f
                : 0f;

        return new Microsoft.Xna.Framework.Vector4(
            Channel(0),
            Channel(2),
            Channel(4),
            hex.Length == 8 ? Channel(6) : 1f);
    }

    private ShaderComponent RequireComponent(string entityId, string componentType)
    {
        if (string.IsNullOrWhiteSpace(entityId) || string.IsNullOrWhiteSpace(componentType))
        {
            throw new ArgumentException("An entity id and component type name are required.");
        }

        if (!_session.TryGetComponent(entityId, componentType, out var component) ||
            component is not ShaderComponent shaderComponent)
        {
            throw new InvalidOperationException(
                $"Entity '{entityId}' has no ShaderComponent to edit ('{componentType}').");
        }

        return shaderComponent;
    }

    private static string NormalizeEffectKey(string effectKey)
    {
        var key = (effectKey ?? string.Empty).Trim().Replace('\\', '/');
        return key;
    }

    private string EffectSourcePath(string effectKey)
    {
        if (string.IsNullOrWhiteSpace(effectKey))
        {
            return string.Empty;
        }

        var rootPath = _session.RequireProjectRootPath();
        var assetsRoot = ProjectLayout.GetAssetsPath(rootPath, _session.RequireProjectManifest());
        var relative = Path.Combine("Effects", effectKey.Replace('/', Path.DirectorySeparatorChar)) + ".fx";
        return Path.Combine(assetsRoot, relative);
    }
}
