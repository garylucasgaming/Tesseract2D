using System;

namespace Engine.Core.ECS.Attributes;

/// <summary>
/// Enforces a numeric lower bound without forcing a slider.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class MinAttribute : InspectorAttribute
{
    public MinAttribute(double value)
    {
        Value = value;
    }

    public double Value { get; }
}

/// <summary>
/// Enforces a numeric upper bound without forcing a slider.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class MaxAttribute : InspectorAttribute
{
    public MaxAttribute(double value)
    {
        Value = value;
    }

    public double Value { get; }
}

/// <summary>
/// Enforces an inclusive numeric range (clamped, not a slider).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ClampAttribute : InspectorAttribute
{
    public ClampAttribute(double min, double max)
    {
        Min = min;
        Max = max;
    }

    public double Min { get; }
    public double Max { get; }
}

/// <summary>
/// Snap increment for numeric drag/nudge inputs.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class StepAttribute : InspectorAttribute
{
    public StepAttribute(double increment)
    {
        Increment = increment;
    }

    public double Increment { get; }
}

/// <summary>
/// Displays a trailing unit badge, for example <c>"m/s"</c>, <c>"deg"</c>, <c>"kg"</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class UnitAttribute : InspectorAttribute
{
    public UnitAttribute(string label)
    {
        Label = label ?? string.Empty;
    }

    public string Label { get; }
}

/// <summary>
/// Controls display decimal formatting in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class PrecisionAttribute : InspectorAttribute
{
    public PrecisionAttribute(int decimalPlaces)
    {
        DecimalPlaces = decimalPlaces;
    }

    public int DecimalPlaces { get; }
}
