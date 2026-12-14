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
/// Inspector-attribute fields are additive and null when the member carries no
/// matching annotation, so the frontend can fall back to kind-based rendering.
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
    IReadOnlyList<string>? AllowedValues = null,
    string? Widget = null,
    PropertyConstraintsDto? Constraints = null,
    PropertyLayoutDto? Layout = null,
    IReadOnlyList<PropertyVisibilityConditionDto>? ShowIf = null,
    PropertyReferencesDto? References = null,
    PropertyWidgetOptionsDto? WidgetOptions = null,
    IReadOnlyList<long>? AllowedValueFlags = null,
    /// <summary>Value the member holds on a freshly constructed component,
    /// expressed with the same token encoding as <c>property.get</c> (for
    /// example "4,4" for a default scale). Null when no default instance could
    /// be built or the member read failed, so agents never invent values.</summary>
    string? DefaultValue = null);

/// <summary>
/// Numeric bounds and formatting rules mirrored from the ECS attribute set.
/// </summary>
public sealed record PropertyConstraintsDto(
    double? Min = null,
    double? Max = null,
    double? Step = null,
    int? Precision = null,
    string? Unit = null);

/// <summary>
/// One inline help callout rendered above a field.
/// </summary>
public sealed record PropertyHelpBoxDto(string Message, string Severity);

/// <summary>
/// Grouping and display metadata mirrored from the ECS attribute set.
/// </summary>
public sealed record PropertyLayoutDto(
    string? Header = null,
    string? Group = null,
    bool? GroupExpanded = null,
    float? Space = null,
    IReadOnlyList<PropertyHelpBoxDto>? HelpBoxes = null,
    bool? ReadOnly = null);

/// <summary>
/// Conditional visibility rule resolved against a sibling member.
/// </summary>
public sealed record PropertyVisibilityConditionDto(
    string MemberName,
    string? ExpectedValue = null);

/// <summary>
/// Reference filters for entity and asset pickers.
/// </summary>
public sealed record PropertyReferencesDto(
    string? EntityComponentType = null,
    string? AssetType = null);

/// <summary>
/// Widget-specific options the frontend needs beyond kind and constraints.
/// </summary>
public sealed record PropertyWidgetOptionsDto(
    IReadOnlyList<string>? VectorLabels = null,
    bool? Radians = null);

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
    public const string Vector3 = "vector3";
    public const string Vector4 = "vector4";
    public const string Collection = "collection";
    public const string GameObject = "gameObject";
    public const string Component = "component";
    public const string GameEvent = "gameEvent";
}
