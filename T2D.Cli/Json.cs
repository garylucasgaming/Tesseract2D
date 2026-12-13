using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// Shared JSON serializer options: camelCase envelope style like the editor
/// bridge, and an indented variant for human-facing stdout.
/// </summary>
internal static class Json
{
    /// <summary>Compact camelCase serialization (matches the editor bridge).</summary>
    public static readonly JsonSerializerOptions Camel = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Pretty-printed serialization for command output and manifests.</summary>
    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions LooseParse = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Serializes an anonymous input object to the bridge's camelCase wire shape.</summary>
    public static JsonElement SerializeToElement(object value)
        => JsonSerializer.SerializeToElement(value, Camel);

    /// <summary>Deserializes a JSON string tolerantly (used for the editor's schema strings).</summary>
    public static T? Deserialize<T>(string json)
        => JsonSerializer.Deserialize<T>(json, LooseParse);
}
