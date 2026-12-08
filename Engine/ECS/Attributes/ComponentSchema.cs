using System.Collections.Generic;
using System.Text.Json;

namespace Engine.Core.ECS.Attributes;

/// <summary>
/// Serializable, frontend-safe description of one ECS component type.
/// Produced by <see cref="ComponentInspectorSchemaBuilder"/> and compatible
/// with <c>System.Text.Json</c>. Contains no live engine objects.
/// </summary>
public sealed record ComponentSchema(
    string TypeName,
    string DisplayName,
    string Namespace,
    IReadOnlyList<string> RequiredComponents,
    IReadOnlyList<FieldSchema> Fields);

/// <summary>
/// One exposed field or property in a <see cref="ComponentSchema"/>.
/// </summary>
public sealed record FieldSchema(
    string Name,
    string DisplayName,
    string TypeName,
    string Widget,
    FieldConstraints? Constraints = null,
    FieldLayout? Layout = null,
    IReadOnlyList<VisibilityCondition>? ShowIf = null,
    IReadOnlyList<VisibilityCondition>? HideIf = null,
    IReadOnlyDictionary<string, JsonElement>? WidgetOptions = null,
    string? OnValueChanged = null,
    ReferenceFilter? References = null);

/// <summary>
/// Numeric bounds and formatting rules for a member.
/// </summary>
public sealed record FieldConstraints(
    double? Min = null,
    double? Max = null,
    double? Step = null,
    int? Precision = null,
    string? Unit = null);

/// <summary>
/// Inline callout rendered inside the inspector.
/// </summary>
public sealed record HelpBoxSchema(string Message, string Severity);

/// <summary>
/// Grouping and display metadata for a member.
/// </summary>
public sealed record FieldLayout(
    string? Header = null,
    string? Group = null,
    bool? GroupExpanded = null,
    string? Tab = null,
    float? Space = null,
    IReadOnlyList<HelpBoxSchema>? HelpBoxes = null,
    bool? ReadOnly = null,
    bool? ReadOnlyInPlayMode = null,
    bool? DisableMultiEdit = null);

/// <summary>
/// Conditional visibility rule resolved against a sibling member or
/// parameterless boolean method on the same component. A null
/// <see cref="ExpectedValue"/> means "member evaluates truthy".
/// </summary>
public sealed record VisibilityCondition(string MemberName, string? ExpectedValue = null);

/// <summary>
/// Reference filters for entity/asset pickers.
/// </summary>
public sealed record ReferenceFilter(
    string? EntityComponentType = null,
    string? AssetType = null);

/// <summary>
/// Canonical widget identifiers used in <see cref="FieldSchema.Widget"/>.
/// Unattributed members fall back to a widget chosen from their C# type.
/// </summary>
public static class InspectorWidgets
{
    public const string Slider = "slider";
    public const string MinMaxSlider = "minMaxSlider";
    public const string Radial = "radial";
    public const string Angle = "angle";
    public const string ColorPicker = "colorPicker";
    public const string Curve = "curve";
    public const string Timeline = "timeline";
    public const string Graph = "graph";
    public const string Gradient = "gradient";
    public const string ToggleButton = "toggleButton";
    public const string EnumButtons = "enumButtons";
    public const string FlagsMask = "flagsMask";
    public const string TextArea = "textArea";
    public const string FilePath = "filePath";
    public const string VectorLabels = "vectorLabels";
    public const string InlineStruct = "inlineStruct";
    public const string EntityRef = "entityRef";
    public const string AssetRef = "assetRef";
    public const string TagPicker = "tagPicker";
    public const string LayerPicker = "layerPicker";

    // Type-derived fallbacks.
    public const string Number = "number";
    public const string Text = "text";
    public const string Checkbox = "checkbox";
    public const string Dropdown = "dropdown";
    public const string Vector2 = "vector2";
    public const string GameEvent = "gameEvent";
    public const string Component = "component";
    public const string Collection = "collection";
    public const string Unsupported = "unsupported";
}
