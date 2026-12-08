using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;

namespace Engine.Core.ECS.Attributes;

/// <summary>
/// Reflects an ECS component type into a serializable <see cref="ComponentSchema"/>
/// for the frontend inspector. Widget/constraint/layout/visibility attributes in
/// this namespace drive the output; members without attributes fall back to a
/// widget chosen from their C# type. Schemas are cached per type so reflection
/// runs at most once per component type.
/// </summary>
public static class ComponentInspectorSchemaBuilder
{
    private static readonly ConcurrentDictionary<Type, ComponentSchema> Cache = new();

    private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance;

    /// <summary>
    /// Returns the cached schema for <paramref name="componentType"/>, building
    /// it on first access. The same instance is returned for repeat calls.
    /// </summary>
    public static ComponentSchema GetSchema(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        return Cache.GetOrAdd(componentType, Build);
    }

    /// <summary>
    /// Builds a fresh schema, bypassing the cache.
    /// </summary>
    public static ComponentSchema Build(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        // GameObject is a legal schema target (entity card) even though it is not
        // a GameComponent; everything else must be a concrete component type.
        var isGameObject = componentType == typeof(GameObject);
        if (!isGameObject &&
            (!typeof(GameComponent).IsAssignableFrom(componentType) || componentType.IsAbstract))
        {
            throw new ArgumentException(
                $"'{componentType.FullName}' is not a concrete ECS component type.",
                nameof(componentType));
        }

        var fields = new List<FieldSchema>();
        fields.AddRange(EnumerateFields(componentType.GetFields(MemberFlags).Select(member => (MemberInfo)member)));
        fields.AddRange(EnumerateFields(componentType.GetProperties(MemberFlags).Select(member => (MemberInfo)member)));

        var requiredComponents = componentType
            .GetCustomAttributes<RequireComponentAttribute>(inherit: true)
            .SelectMany(attribute => attribute.ComponentTypes)
            .Where(type => type is not null)
            .Select(type => type.FullName ?? type.Name)
            .Distinct()
            .ToArray();

        return new ComponentSchema(
            componentType.FullName ?? componentType.Name,
            componentType.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? componentType.Name,
            componentType.Namespace ?? string.Empty,
            requiredComponents,
            fields);
    }

    /// <summary>
    /// Clears the schema cache (used by tests and hot-reload scenarios).
    /// </summary>
    public static void ClearCache() => Cache.Clear();

    private static IEnumerable<FieldSchema> EnumerateFields(IEnumerable<MemberInfo> members)
    {
        foreach (var member in members)
        {
            if (!IsExposed(member))
            {
                continue;
            }

            var attributes = member.GetCustomAttributes(inherit: true).OfType<InspectorAttribute>().ToArray();

            if (attributes.OfType<HideInInspectorAttribute>().Any())
            {
                continue;
            }

            yield return CreateField(member, attributes);
        }
    }

    private static bool IsExposed(MemberInfo member)
    {
        if (member.Name is "gameObject" or "Parent")
        {
            return false;
        }

        var property = member as PropertyInfo;
        if (property is not null &&
            (property.GetIndexParameters().Length > 0 || property.GetMethod?.IsPublic != true))
        {
            return false;
        }

        foreach (var attribute in member.GetCustomAttributes(inherit: true))
        {
            if (attribute is BrowsableAttribute { Browsable: false })
            {
                return false;
            }

            if (attribute is DatabaseIgnoreAttribute || attribute is IgnoreAttribute)
            {
                return false;
            }
        }

        return true;
    }

    private static FieldSchema CreateField(MemberInfo member, InspectorAttribute[] attributes)
    {
        var memberType = member switch
        {
            FieldInfo field => field.FieldType,
            PropertyInfo property => property.PropertyType,
            _ => throw new InvalidOperationException($"Unsupported member kind on '{member.Name}'."),
        };

        var writable = member switch
        {
            FieldInfo field => !field.IsInitOnly && !field.IsLiteral,
            PropertyInfo property => property.SetMethod is { IsPublic: true },
            _ => false,
        };

        var widgets = attributes.OfType<InspectorWidgetAttribute>().ToArray();
        var vectorLabels = widgets.OfType<VectorLabelsAttribute>().FirstOrDefault();
        var widget = widgets.FirstOrDefault(candidate => !ReferenceEquals(candidate, vectorLabels))
            ?? vectorLabels;
        var widgetId = widget is not null ? ResolveWidgetId(widget) : DefaultWidget(memberType);

        var constraints = BuildConstraints(attributes);
        var layout = BuildLayout(member, attributes, writable);
        var showIf = BuildConditions(attributes.OfType<ShowIfAttribute>());
        var hideIf = BuildHideConditions(attributes.OfType<HideIfAttribute>());
        var options = BuildWidgetOptions(widget, vectorLabels);
        var onValueChanged = attributes.OfType<OnValueChangedAttribute>().FirstOrDefault()?.CallbackMethodName;
        var references = BuildReferences(widget);

        return new FieldSchema(
            member.Name,
            member.GetCustomAttribute<DisplayNameAttribute>(inherit: true)?.DisplayName ?? member.Name,
            memberType.FullName ?? memberType.Name,
            widgetId,
            constraints,
            layout,
            showIf,
            hideIf,
            options,
            onValueChanged,
            references);
    }

    private static string ResolveWidgetId(InspectorWidgetAttribute widget) => widget switch
    {
        RangeAttribute => InspectorWidgets.Slider,
        MinMaxSliderAttribute => InspectorWidgets.MinMaxSlider,
        RadialAttribute => InspectorWidgets.Radial,
        AngleAttribute => InspectorWidgets.Angle,
        ColorPickerAttribute => InspectorWidgets.ColorPicker,
        CurveAttribute => InspectorWidgets.Curve,
        NoiseGraphAttribute => InspectorWidgets.Graph,
        TimelineAttribute => InspectorWidgets.Timeline,
        GraphAttribute => InspectorWidgets.Graph,
        GradientAttribute => InspectorWidgets.Gradient,
        ToggleButtonAttribute => InspectorWidgets.ToggleButton,
        EnumButtonsAttribute => InspectorWidgets.EnumButtons,
        FlagsMaskAttribute => InspectorWidgets.FlagsMask,
        TextAreaAttribute => InspectorWidgets.TextArea,
        FilePathAttribute => InspectorWidgets.FilePath,
        VectorLabelsAttribute => InspectorWidgets.VectorLabels,
        InlineStructAttribute => InspectorWidgets.InlineStruct,
        EntityRefAttribute => InspectorWidgets.EntityRef,
        AssetRefAttribute => InspectorWidgets.AssetRef,
        TagPickerAttribute => InspectorWidgets.TagPicker,
        LayerPickerAttribute => InspectorWidgets.LayerPicker,
        _ => InspectorWidgets.Unsupported,
    };

    private static string DefaultWidget(Type memberType)
    {
        if (memberType == typeof(bool))
        {
            return InspectorWidgets.Checkbox;
        }

        if (memberType == typeof(string) || memberType == typeof(char))
        {
            return InspectorWidgets.Text;
        }

        if (memberType.IsEnum)
        {
            return memberType.IsDefined(typeof(FlagsAttribute), inherit: false)
                ? InspectorWidgets.FlagsMask
                : InspectorWidgets.Dropdown;
        }

        if (IsNumeric(memberType))
        {
            return InspectorWidgets.Number;
        }

        if (memberType == typeof(Microsoft.Xna.Framework.Vector2))
        {
            return InspectorWidgets.Vector2;
        }

        if (typeof(GameObject).IsAssignableFrom(memberType))
        {
            return InspectorWidgets.EntityRef;
        }

        if (typeof(GameEvent).IsAssignableFrom(memberType))
        {
            return InspectorWidgets.GameEvent;
        }

        if (typeof(DataComponent).IsAssignableFrom(memberType))
        {
            return InspectorWidgets.Component;
        }

        if (typeof(IList).IsAssignableFrom(memberType))
        {
            return InspectorWidgets.Collection;
        }

        return InspectorWidgets.Unsupported;
    }

    private static readonly HashSet<Type> NumericTypes = new()
    {
        typeof(int), typeof(long), typeof(short), typeof(byte), typeof(sbyte),
        typeof(uint), typeof(ulong), typeof(ushort), typeof(float),
        typeof(double), typeof(decimal),
    };

    private static bool IsNumeric(Type type) => NumericTypes.Contains(type);

    private static FieldConstraints? BuildConstraints(InspectorAttribute[] attributes)
    {
        double? min = null;
        double? max = null;
        double? step = null;
        int? precision = null;
        string? unit = null;

        foreach (var attribute in attributes)
        {
            switch (attribute)
            {
                case RangeAttribute range:
                    min = FloatToExactDouble(range.Min);
                    max = FloatToExactDouble(range.Max);
                    if (range.Step > 0f)
                    {
                        step = FloatToExactDouble(range.Step);
                    }

                    break;
                case RadialAttribute radial:
                    min = FloatToExactDouble(radial.Min);
                    max = FloatToExactDouble(radial.Max);
                    step = FloatToExactDouble(radial.Step);
                    break;
                case MinAttribute minValue when min is null:
                    min = minValue.Value;
                    break;
                case MaxAttribute maxValue when max is null:
                    max = maxValue.Value;
                    break;
                case ClampAttribute clamp:
                    min = clamp.Min;
                    max = clamp.Max;
                    break;
                case StepAttribute stepValue when step is null:
                    step = stepValue.Increment;
                    break;
                case PrecisionAttribute precisionValue:
                    precision = precisionValue.DecimalPlaces;
                    break;
                case UnitAttribute unitValue:
                    unit = unitValue.Label;
                    break;
            }
        }

        if (min is null && max is null && step is null && precision is null && unit is null)
        {
            return null;
        }

        return new FieldConstraints(min, max, step, precision, unit);
    }

    /// <summary>
    /// A float widened to double keeps its binary expansion (0.01f becomes
    /// 0.009999999776482582), which then leaks into the frontend's step
    /// arithmetic and shows up as long decimal tails in the inspector.
    /// Round-tripping through the float's shortest representation yields the
    /// double the attribute author meant (0.01).
    /// </summary>
    private static double FloatToExactDouble(float value) =>
        double.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static FieldLayout? BuildLayout(MemberInfo member, InspectorAttribute[] attributes, bool writable)
    {
        var headers = attributes.OfType<HeaderAttribute>().ToArray();
        var spaces = attributes.OfType<SpaceAttribute>().ToArray();
        var helpBoxes = attributes.OfType<HelpBoxAttribute>().ToArray();
        var foldout = attributes.OfType<FoldoutGroupAttribute>().FirstOrDefault();
        var tab = attributes.OfType<TabGroupAttribute>().FirstOrDefault();
        var readOnly = attributes.OfType<ReadOnlyAttribute>().FirstOrDefault();
        var multiEdit = attributes.OfType<DisableMultiEditAttribute>().Any();

        bool? readOnlyFlag = null;
        bool? readOnlyInPlayMode = null;
        if (readOnly is not null)
        {
            if (readOnly.RuntimeOnly)
            {
                readOnlyInPlayMode = true;
            }
            else
            {
                readOnlyFlag = true;
            }
        }
        else if (!writable)
        {
            readOnlyFlag = true;
        }

        if (headers.Length == 0 && spaces.Length == 0 && helpBoxes.Length == 0 &&
            foldout is null && tab is null && readOnlyFlag is null &&
            readOnlyInPlayMode is null && !multiEdit)
        {
            return null;
        }

        var severityNames = new Dictionary<HelpSeverity, string>
        {
            [HelpSeverity.Info] = "info",
            [HelpSeverity.Warning] = "warning",
            [HelpSeverity.Error] = "error",
        };

        return new FieldLayout(
            Header: headers.Length > 0
                ? headers.OrderBy(header => header.Order).First().Title
                : null,
            Group: foldout?.GroupName,
            GroupExpanded: foldout?.DefaultExpanded,
            Tab: tab?.TabName,
            Space: spaces.Length > 0 ? spaces.Sum(space => space.Pixels) : null,
            HelpBoxes: helpBoxes.Length > 0
                ? helpBoxes
                    .OrderBy(helpBox => helpBox.Order)
                    .Select(helpBox => new HelpBoxSchema(helpBox.Message, severityNames[helpBox.Severity]))
                    .ToArray()
                : null,
            ReadOnly: readOnlyFlag,
            ReadOnlyInPlayMode: readOnlyInPlayMode,
            DisableMultiEdit: multiEdit ? true : null);
    }

    private static IReadOnlyList<VisibilityCondition>? BuildConditions(IEnumerable<ShowIfAttribute> attributes)
    {
        var conditions = attributes
            .Select(condition => new VisibilityCondition(
                condition.MemberName,
                FormatExpectedValue(condition.ExpectedValue)))
            .ToArray();

        return conditions.Length > 0 ? conditions : null;
    }

    private static IReadOnlyList<VisibilityCondition>? BuildHideConditions(IEnumerable<HideIfAttribute> attributes)
    {
        var conditions = attributes
            .Select(condition => new VisibilityCondition(
                condition.MemberName,
                FormatExpectedValue(condition.ExpectedValue)))
            .ToArray();

        return conditions.Length > 0 ? conditions : null;
    }

    private static string? FormatExpectedValue(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is bool flag)
        {
            return flag ? "true" : "false";
        }

        if (value is Enum enumValue)
        {
            return enumValue.ToString();
        }

        if (value is IFormattable formattable)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        return value.ToString();
    }

    private static IReadOnlyDictionary<string, JsonElement>? BuildWidgetOptions(
        InspectorWidgetAttribute? widget,
        VectorLabelsAttribute? vectorLabels)
    {
        Dictionary<string, object?>? raw = widget switch
        {
            RangeAttribute range => new Dictionary<string, object?>
            {
                ["min"] = range.Min,
                ["max"] = range.Max,
                ["step"] = range.Step,
            },
            MinMaxSliderAttribute minMax => new Dictionary<string, object?>
            {
                ["min"] = minMax.Min,
                ["max"] = minMax.Max,
            },
            RadialAttribute radial => new Dictionary<string, object?>
            {
                ["min"] = radial.Min,
                ["max"] = radial.Max,
                ["step"] = radial.Step,
            },
            AngleAttribute angle => new Dictionary<string, object?>
            {
                ["radians"] = angle.Radians,
            },
            ColorPickerAttribute color => new Dictionary<string, object?>
            {
                ["hdr"] = color.Hdr,
                ["alpha"] = color.Alpha,
            },
            TextAreaAttribute textArea => new Dictionary<string, object?>
            {
                ["minLines"] = textArea.MinLines,
                ["maxLines"] = textArea.MaxLines,
            },
            FilePathAttribute filePath => new Dictionary<string, object?>
            {
                ["filter"] = filePath.Filter,
                ["relativeToProject"] = filePath.RelativeToProject,
            },
            VectorLabelsAttribute vectorLabelsOnly => new Dictionary<string, object?>
            {
                ["labels"] = vectorLabelsOnly.Labels,
            },
            EntityRefAttribute entityRef when entityRef.RequiredComponent is not null => new Dictionary<string, object?>
            {
                ["requiredComponent"] = entityRef.RequiredComponent.FullName ?? entityRef.RequiredComponent.Name,
            },
            AssetRefAttribute assetRef => new Dictionary<string, object?>
            {
                ["assetType"] = assetRef.AssetType.FullName ?? assetRef.AssetType.Name,
            },
            _ => null,
        };

        // Vector labels annotate whichever widget wins instead of competing with it.
        if (widget is not VectorLabelsAttribute && vectorLabels is not null)
        {
            raw ??= new Dictionary<string, object?>();
            raw["labels"] = vectorLabels.Labels;
        }

        if (raw is null)
        {
            return null;
        }

        return raw.ToDictionary(
            pair => pair.Key,
            pair => JsonSerializer.SerializeToElement(pair.Value));
    }

    private static ReferenceFilter? BuildReferences(InspectorWidgetAttribute? widget) => widget switch
    {
        EntityRefAttribute entityRef when entityRef.RequiredComponent is not null => new ReferenceFilter(
            EntityComponentType: entityRef.RequiredComponent.FullName ?? entityRef.RequiredComponent.Name),
        AssetRefAttribute assetRef => new ReferenceFilter(
            AssetType: assetRef.AssetType.FullName ?? assetRef.AssetType.Name),
        CurveAttribute => new ReferenceFilter(
            AssetType: typeof(Curve).FullName ?? nameof(Curve)),
        NoiseGraphAttribute => new ReferenceFilter(
            AssetType: typeof(NoiseGraph).FullName ?? nameof(NoiseGraph)),
        TimelineAttribute => new ReferenceFilter(
            AssetType: typeof(Timeline).FullName ?? nameof(Timeline)),
        GraphAttribute => new ReferenceFilter(
            AssetType: typeof(NodeGraph).FullName ?? nameof(NodeGraph)),
        _ => null,
    };
}
