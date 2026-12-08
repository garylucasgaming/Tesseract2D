using System;

namespace Engine.Core.ECS.Attributes;

/// <summary>
/// Horizontal slider plus numeric input for a scalar value.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class RangeAttribute : InspectorWidgetAttribute
{
    public RangeAttribute(float min, float max, float step = 0f)
    {
        Min = min;
        Max = max;
        Step = step;
    }

    public float Min { get; }
    public float Max { get; }
    public float Step { get; }
}

/// <summary>
/// Dual-thumb range slider for two-component vectors or range structs
/// (for example a <c>Vector2</c> min/max band).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class MinMaxSliderAttribute : InspectorWidgetAttribute
{
    public MinMaxSliderAttribute(float min, float max)
    {
        Min = min;
        Max = max;
    }

    public float Min { get; }
    public float Max { get; }
}

/// <summary>
/// Rotary dial widget for a scalar angle-like value.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class RadialAttribute : InspectorWidgetAttribute
{
    public RadialAttribute(float min = 0f, float max = 360f, float step = 1f)
    {
        Min = min;
        Max = max;
        Step = step;
    }

    public float Min { get; }
    public float Max { get; }
    public float Step { get; }
}

/// <summary>
/// Directional/angle wheel widget; values are degrees unless
/// <paramref name="radians"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class AngleAttribute : InspectorWidgetAttribute
{
    public AngleAttribute(bool radians = false)
    {
        Radians = radians;
    }

    public bool Radians { get; }
}

/// <summary>
/// Color swatch plus picker. <paramref name="hdr"/> enables over-bright values.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ColorPickerAttribute : InspectorWidgetAttribute
{
    public ColorPickerAttribute(bool hdr = false, bool alpha = true)
    {
        Hdr = hdr;
        Alpha = alpha;
    }

    public bool Hdr { get; }
    public bool Alpha { get; }
}

/// <summary>
/// Evaluable animation curve editor backed by a single-curve asset.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class CurveAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Noise sampler picker backed by a <c>.noise</c> graph asset
/// (asset key relative to the project's Noises folder).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class NoiseGraphAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Event-chain timeline editor backed by a <c>.timeline</c> asset.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TimelineAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Node graph editor backed by a <c>.graph</c> asset.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class GraphAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Color ramp editor backed by a gradient asset.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class GradientAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Renders a <c>bool</c> as a toggle pill/button instead of a checkbox.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ToggleButtonAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Renders an <c>enum</c> as a segmented button group instead of a dropdown.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class EnumButtonsAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Multi-select bitmask dropdown/checklist for <c>[Flags]</c> enums.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class FlagsMaskAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Multi-line text input sized between the given line bounds.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TextAreaAttribute : InspectorWidgetAttribute
{
    public TextAreaAttribute(int minLines = 3, int maxLines = 10)
    {
        MinLines = minLines;
        MaxLines = maxLines;
    }

    public int MinLines { get; }
    public int MaxLines { get; }
}

/// <summary>
/// File browser picker with extension filtering
/// (for example <c>".png,.jpg"</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class FilePathAttribute : InspectorWidgetAttribute
{
    public FilePathAttribute(string filter = "", bool relativeToProject = true)
    {
        Filter = filter ?? string.Empty;
        RelativeToProject = relativeToProject;
    }

    public string Filter { get; }
    public bool RelativeToProject { get; }
}

/// <summary>
/// Custom axis labels for vector members, for example
/// <c>[VectorLabels("Min", "Max")]</c> or <c>[VectorLabels("Yaw", "Pitch", "Roll")]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class VectorLabelsAttribute : InspectorWidgetAttribute
{
    public VectorLabelsAttribute(params string[] labels)
    {
        Labels = labels ?? Array.Empty<string>();
    }

    public string[] Labels { get; }
}

/// <summary>
/// Expands a nested struct inline instead of wrapping it in a collapsed sub-object.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class InlineStructAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Entity picker/drop target, optionally filtered to entities that carry
/// <paramref name="requiredComponent"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class EntityRefAttribute : InspectorWidgetAttribute
{
    public EntityRefAttribute(Type? requiredComponent = null)
    {
        RequiredComponent = requiredComponent;
    }

    public Type? RequiredComponent { get; }
}

/// <summary>
/// Asset browser/picker constrained to a specific asset type.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class AssetRefAttribute : InspectorWidgetAttribute
{
    public AssetRefAttribute(Type assetType)
    {
        AssetType = assetType ?? throw new ArgumentNullException(nameof(assetType));
    }

    public Type AssetType { get; }
}

/// <summary>
/// Dropdown selector for engine tags.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TagPickerAttribute : InspectorWidgetAttribute
{
}

/// <summary>
/// Dropdown selector for collision/render layers.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class LayerPickerAttribute : InspectorWidgetAttribute
{
}
