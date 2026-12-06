using System;

namespace Engine.Core.ECS.Attributes;

/// <summary>
/// Section header rendered above the member.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class HeaderAttribute : InspectorAttribute
{
    public HeaderAttribute(string title)
    {
        Title = title ?? string.Empty;
    }

    public string Title { get; }

    /// <summary>Sort key among stacked decorators on the same member.</summary>
    public int Order { get; init; }
}

/// <summary>
/// Vertical spacing gap below the member. May be stacked; gaps are summed.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class SpaceAttribute : InspectorAttribute
{
    public SpaceAttribute(float pixels = 8f)
    {
        Pixels = pixels;
    }

    public float Pixels { get; }

    /// <summary>Sort key among stacked decorators on the same member.</summary>
    public int Order { get; init; }
}

/// <summary>
/// Inline info/warning/error callout box. May be stacked; boxes render in
/// <see cref="Order"/> then declaration order.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class HelpBoxAttribute : InspectorAttribute
{
    public HelpBoxAttribute(string message, HelpSeverity severity = HelpSeverity.Info)
    {
        Message = message ?? string.Empty;
        Severity = severity;
    }

    public string Message { get; }
    public HelpSeverity Severity { get; }

    /// <summary>Sort key among stacked decorators on the same member.</summary>
    public int Order { get; init; }
}

/// <summary>
/// Collapsible section group; members sharing a group name render inside one
/// foldout, expanded by default unless configured otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class FoldoutGroupAttribute : InspectorAttribute
{
    public FoldoutGroupAttribute(string groupName, bool defaultExpanded = true)
    {
        GroupName = groupName ?? string.Empty;
        DefaultExpanded = defaultExpanded;
    }

    public string GroupName { get; }
    public bool DefaultExpanded { get; }
}

/// <summary>
/// Tabbed container; members sharing a tab name render inside one tab.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TabGroupAttribute : InspectorAttribute
{
    public TabGroupAttribute(string tabName)
    {
        TabName = tabName ?? string.Empty;
    }

    public string TabName { get; }
}

/// <summary>
/// Disables editing. With <paramref name="runtimeOnly"/> the member locks only
/// while play mode is active; otherwise it is always read-only.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ReadOnlyAttribute : InspectorAttribute
{
    public ReadOnlyAttribute(bool runtimeOnly = false)
    {
        RuntimeOnly = runtimeOnly;
    }

    public bool RuntimeOnly { get; }
}

/// <summary>
/// Excludes a public/serialized member from the inspector UI entirely.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class HideInInspectorAttribute : InspectorAttribute
{
}

/// <summary>
/// Shows the member only when a sibling member or parameterless boolean
/// method on the same component evaluates to <paramref name="expectedValue"/>.
/// May be stacked; all conditions must pass (AND).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class ShowIfAttribute : InspectorAttribute
{
    public ShowIfAttribute(string memberName, object? expectedValue = null)
    {
        MemberName = memberName ?? string.Empty;
        ExpectedValue = expectedValue;
    }

    public string MemberName { get; }
    public object? ExpectedValue { get; }
}

/// <summary>
/// Hides the member when a sibling member or parameterless boolean method on
/// the same component evaluates to <paramref name="expectedValue"/>.
/// May be stacked; any matching condition hides (OR).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class HideIfAttribute : InspectorAttribute
{
    public HideIfAttribute(string memberName, object? expectedValue = null)
    {
        MemberName = memberName ?? string.Empty;
        ExpectedValue = expectedValue;
    }

    public string MemberName { get; }
    public object? ExpectedValue { get; }
}

/// <summary>
/// Invokes a parameterless editor/validation callback method on the component
/// whenever the member value changes in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class OnValueChangedAttribute : InspectorAttribute
{
    public OnValueChangedAttribute(string callbackMethodName)
    {
        CallbackMethodName = callbackMethodName ?? string.Empty;
    }

    public string CallbackMethodName { get; }
}

/// <summary>
/// Locks the member when multiple entities are selected simultaneously.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class DisableMultiEditAttribute : InspectorAttribute
{
}
