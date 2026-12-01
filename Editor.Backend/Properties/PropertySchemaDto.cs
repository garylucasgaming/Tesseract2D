namespace Editor.Backend.Properties;

/// <summary>
/// Metadata-driven description of one component type. Values are DTO-safe tokens;
/// no live engine object is returned to the frontend.
/// </summary>
public sealed record PropertySchemaDto(
    string TypeName,
    string DisplayName,
    IReadOnlyList<PropertyFieldDto> Fields);

/// <summary>
/// One exposed field or read/write property in a component schema.
/// </summary>
public sealed record PropertyFieldDto(
    string Name,
    string DisplayName,
    string Category,
    string TypeName,
    string Kind,
    bool ReadOnly,
    bool Browsable,
    string? ElementType = null,
    int? Count = null,
    string? ReferenceKind = null,
    IReadOnlyList<string>? AllowedValues = null);

/// <summary>
/// Current value of one exposed member, serialized as a stable string token.
/// </summary>
public sealed record PropertyValueDto(
    string Name,
    string DisplayName,
    string Category,
    string TypeName,
    string Kind,
    string Value,
    bool ReadOnly,
    bool Browsable,
    string? ElementType = null,
    int? Count = null,
    string? ReferenceKind = null,
    IReadOnlyList<string>? AllowedValues = null,
    IReadOnlyList<string>? MethodChoices = null,
    IReadOnlyList<string>? Items = null);

/// <summary>
/// Context for value reads that need live selection information. GameEvent method
/// choices depend on the component selected in the nested target field.
/// </summary>
public sealed record PropertyValueContext(
    string? EntityId = null,
    string? GameEventComponentTypeName = null);

/// <summary>
/// Kind names shared by schemas, values, and command metadata.
/// </summary>
public static class PropertySchemaKinds
{
    public const string String = "string";
    public const string Number = "number";
    public const string Boolean = "boolean";
    public const string Enum = "enum";
    public const string Vector2 = "vector2";
    public const string Collection = "collection";
    public const string GameObject = "gameObject";
    public const string Component = "component";
    public const string GameEvent = "gameEvent";
}
