using System;

namespace Engine.Core.ECS.Attributes;

/// <summary>
/// Severity levels for <see cref="HelpBoxAttribute"/> callouts rendered by the inspector.
/// </summary>
public enum HelpSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// Base class for all inspector metadata attributes. Attributes are lightweight,
/// immutable, data-only markers read via reflection by
/// <see cref="ComponentInspectorSchemaBuilder"/>; they never carry behaviour.
/// </summary>
/// <remarks>
/// Targets fields and properties on ECS components (and component types where
/// noted, such as <see cref="RequireComponentAttribute"/>). Widget and constraint
/// attributes are <c>AllowMultiple = false</c>; decorator attributes such as
/// <see cref="HeaderAttribute"/>, <see cref="SpaceAttribute"/>,
/// <see cref="HelpBoxAttribute"/>, <see cref="ShowIfAttribute"/> and
/// <see cref="HideIfAttribute"/> may stack via <c>AllowMultiple = true</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public abstract class InspectorAttribute : Attribute
{
}

/// <summary>
/// Marker base for attributes that choose or configure an editor widget.
/// Exactly one widget attribute wins per member (first in declaration order);
/// everything else becomes layout, constraint, or visibility metadata.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public abstract class InspectorWidgetAttribute : InspectorAttribute
{
}

/// <summary>
/// Component-level (class/struct) attribute declaring required dependency
/// components. Surfaced by the inspector and enforced by the entity inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true, Inherited = true)]
public sealed class RequireComponentAttribute : Attribute
{
    public RequireComponentAttribute(params Type[] componentTypes)
    {
        ComponentTypes = componentTypes ?? Array.Empty<Type>();
    }

    public Type[] ComponentTypes { get; }
}
