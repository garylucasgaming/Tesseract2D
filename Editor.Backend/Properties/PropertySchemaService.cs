using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Editor.Backend.Properties;

/// <summary>
/// Reflects component types into a React-safe property schema and converts raw
/// command text into the value kinds supported by <c>ComponentSerializer</c>.
/// Unsupported nested objects are never exposed.
/// </summary>
public sealed class PropertySchemaService
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;

    private readonly Func<string, GameObject?>? _entityResolver;

    public PropertySchemaService(Func<string, GameObject?>? entityResolver = null)
    {
        _entityResolver = entityResolver;
    }

    public PropertySchemaDto GetSchema(string typeName, bool includeReadOnly = false)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            throw new ArgumentException("A component type name is required.", nameof(typeName));
        }

        var type = TypeResolver.FindType(typeName, typeof(GameComponent))
            ?? TypeResolver.FindType(typeName, typeof(GameObject))
            ?? throw new InvalidOperationException($"Unknown component type '{typeName}'.");

        var annotated = TryBuildAnnotatedSchema(type);
        var defaultInstance = TryCreateDefaultInstance(type);
        var fields = GetMembers(type, includeReadOnly)
            .Select(member => MergeAnnotations(CreateField(member), annotated) with
            {
                DefaultValue = DefaultToken(defaultInstance, member),
            })
            .ToArray();

        return new PropertySchemaDto(type.FullName ?? type.Name, DisplayNameFor(type), fields);
    }

    /// <summary>
    /// Constructs one throwaway component instance so describe can report the
    /// out-of-the-box values. Types without a usable parameterless constructor
    /// (abstract bases, GameObjects, types with required constructor state)
    /// yield null and every field stays default-less.
    /// </summary>
    private static object? TryCreateDefaultInstance(Type type)
    {
        if (type.IsAbstract || type.IsInterface || !typeof(GameComponent).IsAssignableFrom(type))
        {
            return null;
        }

        try
        {
            return Activator.CreateInstance(type);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The token a fresh component reports for one member, or null.</summary>
    private static string? DefaultToken(object? instance, PropertyMember member)
    {
        if (instance is null)
        {
            return null;
        }

        try
        {
            return ToToken(member.Get(instance), CreateField(member));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds the attribute-driven schema once per describe call. A type the
    /// builder does not accept (for example an abstract base that reached the
    /// live path) simply keeps kind-based rendering.
    /// </summary>
    private static ComponentSchema? TryBuildAnnotatedSchema(Type type)
    {
        try
        {
            return ComponentInspectorSchemaBuilder.GetSchema(type);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static PropertyFieldDto MergeAnnotations(
        PropertyFieldDto field,
        ComponentSchema? annotated)
    {
        var schema = annotated?.Fields.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, field.Name, StringComparison.Ordinal));
        if (schema is null)
        {
            return field;
        }

        return field with
        {
            Widget = schema.Widget,
            Constraints = MapConstraints(schema.Constraints),
            Layout = MapLayout(schema.Layout),
            ShowIf = MapConditions(schema.ShowIf),
            References = MapReferences(schema.References),
            WidgetOptions = MapWidgetOptions(schema.WidgetOptions),
        };
    }

    private static PropertyConstraintsDto? MapConstraints(FieldConstraints? constraints)
        => constraints is null
            ? null
            : new PropertyConstraintsDto(
                constraints.Min,
                constraints.Max,
                constraints.Step,
                constraints.Precision,
                constraints.Unit);

    private static PropertyLayoutDto? MapLayout(FieldLayout? layout)
        => layout is null
            ? null
            : new PropertyLayoutDto(
                layout.Header,
                layout.Group,
                layout.GroupExpanded,
                layout.Space,
                layout.HelpBoxes is null
                    ? null
                    : layout.HelpBoxes
                        .Select(box => new PropertyHelpBoxDto(box.Message, box.Severity))
                        .ToArray(),
                layout.ReadOnly);

    private static IReadOnlyList<PropertyVisibilityConditionDto>? MapConditions(
        IReadOnlyList<VisibilityCondition>? conditions)
        => conditions is null
            ? null
            : conditions
                .Select(condition => new PropertyVisibilityConditionDto(
                    condition.MemberName,
                    condition.ExpectedValue))
                .ToArray();

    private static PropertyReferencesDto? MapReferences(ReferenceFilter? references)
        => references is null
            ? null
            : new PropertyReferencesDto(references.EntityComponentType, references.AssetType);

    private static PropertyWidgetOptionsDto? MapWidgetOptions(
        IReadOnlyDictionary<string, JsonElement>? options)
    {
        if (options is null)
        {
            return null;
        }

        IReadOnlyList<string>? labels = null;
        if (options.TryGetValue("labels", out var labelsElement) &&
            labelsElement.ValueKind == JsonValueKind.Array)
        {
            labels = labelsElement
                .EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty)
                .ToArray();
        }

        bool? radians = null;
        if (options.TryGetValue("radians", out var radiansElement) &&
            radiansElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            radians = radiansElement.GetBoolean();
        }

        return labels is null && radians is null
            ? null
            : new PropertyWidgetOptionsDto(labels, radians);
    }

    public PropertyValueDto? GetValue(object target, string propertyName, PropertyValueContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        var member = FindMember(target.GetType(), propertyName);
        if (member is null)
        {
            return null;
        }

        var field = CreateField(member);
        var value = member.Get(target);
        int? count = field.Kind == PropertySchemaKinds.Collection && value is IList list
            ? list.Count
            : null;
        var gameEventComponentType = context?.GameEventComponentTypeName;
        if (string.IsNullOrWhiteSpace(gameEventComponentType) && value is GameEvent boundEvent)
        {
            gameEventComponentType = boundEvent.TargetComponentTypeName;
        }

        var methodChoices = field.Kind == PropertySchemaKinds.GameEvent
            ? GetGameEventMethodChoices(gameEventComponentType)
            : null;

        var items = field.Kind == PropertySchemaKinds.Collection && value is IList valueList
            ? CollectionItems(valueList)
            : null;

        return new PropertyValueDto(
            field.Name,
            field.DisplayName,
            field.Category,
            field.TypeName,
            field.Kind,
            ToToken(value, field),
            field.ReadOnly,
            field.Browsable,
            field.ElementType,
            count,
            field.ReferenceKind,
            field.AllowedValues,
            methodChoices,
            items);
    }

    /// <summary>
    /// Element tokens for editable collections (numeric/string lists such as
    /// <c>AnimationComponent.Frames</c>). Collections of unsupported element
    /// kinds stay count-only via a null result.
    /// </summary>
    private static IReadOnlyList<string>? CollectionItems(IList sourceList)
    {
        var elementType = sourceList.GetType().GetElementType()
            ?? (sourceList.GetType().IsGenericType
                ? sourceList.GetType().GetGenericArguments()[0]
                : null);
        if (elementType is null || !IsEditableCollectionElementType(elementType))
        {
            return null;
        }

        var tokens = new List<string>(sourceList.Count);
        foreach (var element in sourceList)
        {
            tokens.Add(elementType == typeof(string)
                ? (string?)element ?? string.Empty
                : Convert.ToString(element, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return tokens;
    }

    private static bool IsEditableCollectionElementType(Type elementType)
        => elementType == typeof(string)
           || elementType == typeof(int) || elementType == typeof(long)
           || elementType == typeof(short) || elementType == typeof(byte)
           || elementType == typeof(float) || elementType == typeof(double);

    public bool TrySetValue(object target, string propertyName, string rawValue, out string error)
    {
        ArgumentNullException.ThrowIfNull(target);

        var member = FindMember(target.GetType(), propertyName);
        if (member is null)
        {
            error = $"Property '{propertyName}' is not exposed on '{target.GetType().Name}'.";
            return false;
        }

        if (!member.CanWrite)
        {
            error = $"Property '{propertyName}' is read-only.";
            return false;
        }

        var field = CreateField(member);
        if (!TryConvert(rawValue, member.MemberType, field, member.Get(target), out var converted, out error))
        {
            return false;
        }

        try
        {
            member.Set(target, converted);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = $"Could not set '{propertyName}': {ex.Message}";
            return false;
        }
    }

    private static IReadOnlyList<PropertyMember> GetMembers(Type type, bool includeReadOnly = false)
    {
        var fields = type.GetFields(Flags)
            .Where(field => IsExposed(field, includeReadOnly) && !field.IsInitOnly && !field.IsLiteral)
            .Select(field => new PropertyMember(
                field.Name,
                field.FieldType,
                field,
                target => field.GetValue(target),
                (target, value) => field.SetValue(target, value),
                CanRead: true,
                CanWrite: true));

        var properties = type.GetProperties(Flags)
            .Where(property =>
                property.GetIndexParameters().Length == 0 &&
                property.GetMethod is { IsPublic: true } &&
                (property.SetMethod is { IsPublic: true } || includeReadOnly) &&
                IsExposed(property, includeReadOnly))
            .Select(property => new PropertyMember(
                property.Name,
                property.PropertyType,
                property,
                target => property.GetValue(target),
                (target, value) => property.SetValue(target, value),
                CanRead: true,
                CanWrite: property.SetMethod is { IsPublic: true }));

        return fields
            .Concat(properties)
            .Where(member => IsSupported(GetKind(member.MemberType, member.Name, out _, out _)))
            // Metadata tokens order all fields before all properties, and within
            // each table follow source order, so the Inspector shows fields the
            // way the author wrote them instead of alphabetically. Field/property
            // interleaving is not preserved.
            .OrderBy(member => member.Info.MetadataToken)
            .ToArray();
    }

    private static PropertyMember? FindMember(Type type, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return null;
        }

        // Strict mode: property.set/get only reach writable members, so a
        // get-only property can be described as a condition source without
        // becoming assignable.
        return GetMembers(type).FirstOrDefault(member =>
            string.Equals(member.Name, propertyName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsExposed(MemberInfo member, bool includeReadOnly = false)
    {
        if (member.Name is "gameObject" or "Parent")
        {
            return false;
        }

        foreach (var attribute in member.GetCustomAttributes(true))
        {
            if (attribute is BrowsableAttribute { Browsable: false })
            {
                return false;
            }

            if (attribute is DatabaseIgnoreAttribute)
            {
                return false;
            }

            // Inspector-only exclusion; matches ComponentInspectorSchemaBuilder.
            // The condition-picker path (includeReadOnly) lifts it so read-only
            // runtime state like StateComponent.CurrentState is selectable —
            // the Inspector itself keeps hiding those members.
            if (attribute is HideInInspectorAttribute && !includeReadOnly)
            {
                return false;
            }

            // Engine.Core defines [Ignore] internally; ComponentSerializer detects it
            // by attribute name, so the backend uses the same rule.
            if (attribute.GetType().Name == "IgnoreAttribute")
            {
                return false;
            }
        }

        return true;
    }

    private static PropertyFieldDto CreateField(PropertyMember member)
    {
        var category = member.Info.GetCustomAttribute<CategoryAttribute>()?.Category ?? "Properties";
        var displayName = member.Info.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? member.Name;
        var typeName = member.MemberType.FullName ?? member.MemberType.Name;
        var kind = GetKind(member.MemberType, member.Name, out var referenceKind, out var elementType);
        var isFlags = kind == PropertySchemaKinds.Enum &&
            member.MemberType.IsDefined(typeof(FlagsAttribute), inherit: false);
        var allowedValues = kind == PropertySchemaKinds.Enum
            ? Enum.GetNames(member.MemberType)
            : null;
        var allowedValueFlags = isFlags
            ? Enum.GetValues(member.MemberType)
                .Cast<object>()
                .Select(value => Convert.ToInt64(value, CultureInfo.InvariantCulture))
                .ToArray()
            : null;

        return new PropertyFieldDto(
            member.Name,
            displayName,
            category,
            typeName,
            kind,
            member.CanRead && !member.CanWrite,
            true,
            elementType,
            Count: null,
            referenceKind,
            allowedValues,
            AllowedValueFlags: allowedValueFlags);
    }

    private static string GetKind(
        Type type,
        string memberName,
        out string? referenceKind,
        out string? elementType)
    {
        referenceKind = null;
        elementType = null;

        if (type.IsEnum)
        {
            return PropertySchemaKinds.Enum;
        }

        if (type == typeof(string) || type == typeof(char))
        {
            if (IsFontMember(memberName))
            {
                referenceKind = "spriteFont";
            }

            return PropertySchemaKinds.String;
        }

        if (type == typeof(bool))
        {
            return PropertySchemaKinds.Boolean;
        }

        if (IsNumber(type))
        {
            return PropertySchemaKinds.Number;
        }

        if (type == typeof(Vector2))
        {
            return PropertySchemaKinds.Vector2;
        }

        if (type == typeof(Vector3))
        {
            return PropertySchemaKinds.Vector3;
        }

        if (type == typeof(Vector4))
        {
            return PropertySchemaKinds.Vector4;
        }

        if (typeof(GameObject).IsAssignableFrom(type))
        {
            referenceKind = "entity";
            return PropertySchemaKinds.GameObject;
        }

        if (typeof(GameEvent).IsAssignableFrom(type))
        {
            referenceKind = "gameEventMethod";
            return PropertySchemaKinds.GameEvent;
        }

        if (typeof(DataComponent).IsAssignableFrom(type))
        {
            referenceKind = "dataComponent";
            return PropertySchemaKinds.Component;
        }

        if (typeof(GameComponent).IsAssignableFrom(type))
        {
            referenceKind = "component";
            return PropertySchemaKinds.Component;
        }

        if (typeof(IList).IsAssignableFrom(type))
        {
            elementType = GetElementType(type)?.FullName ?? GetElementType(type)?.Name;
            return PropertySchemaKinds.Collection;
        }

        // Database, arbitrary classes, and nested objects are not supported by
        // ComponentSerializer and are deliberately omitted from the schema.
        return string.Empty;
    }

    private static bool IsSupported(string kind) => kind.Length > 0;

    private static bool IsFontMember(string memberName)
        => memberName.Equals("FontAssetPath", StringComparison.OrdinalIgnoreCase)
           || memberName.Equals("FontPath", StringComparison.OrdinalIgnoreCase)
           || memberName.EndsWith("Font", StringComparison.OrdinalIgnoreCase);

    private static bool IsNumber(Type type)
        => type.IsPrimitive && type != typeof(bool) && type != typeof(char);

    private static Type? GetElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        return type.GetGenericArguments().FirstOrDefault();
    }

    private static string DisplayNameFor(Type type)
    {
        var name = type.Name;
        return name.EndsWith("Component", StringComparison.Ordinal)
            ? name[..^"Component".Length]
            : name;
    }

    private static IReadOnlyList<string> GetGameEventMethodChoices(string? componentTypeName)
    {
        if (string.IsNullOrWhiteSpace(componentTypeName))
        {
            return Array.Empty<string>();
        }

        var type = TypeResolver.FindType(componentTypeName, typeof(GameComponent));
        if (type is null)
        {
            return Array.Empty<string>();
        }

        return type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.ReturnType == typeof(void) && method.GetParameters().Length == 0)
            .Select(method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    private static string ToToken(object? value, PropertyFieldDto field)
    {
        if (value is null)
        {
            return string.Empty;
        }

        switch (field.Kind)
        {
            case PropertySchemaKinds.Vector2:
                var vector = (Vector2)value;
                return string.Concat(
                    vector.X.ToString(CultureInfo.InvariantCulture),
                    ",",
                    vector.Y.ToString(CultureInfo.InvariantCulture));
            case PropertySchemaKinds.Vector3:
                var vector3 = (Vector3)value;
                return string.Concat(
                    vector3.X.ToString(CultureInfo.InvariantCulture),
                    ",",
                    vector3.Y.ToString(CultureInfo.InvariantCulture),
                    ",",
                    vector3.Z.ToString(CultureInfo.InvariantCulture));
            case PropertySchemaKinds.Vector4:
                var vector4 = (Vector4)value;
                return string.Concat(
                    vector4.X.ToString(CultureInfo.InvariantCulture),
                    ",",
                    vector4.Y.ToString(CultureInfo.InvariantCulture),
                    ",",
                    vector4.Z.ToString(CultureInfo.InvariantCulture),
                    ",",
                    vector4.W.ToString(CultureInfo.InvariantCulture));
            case PropertySchemaKinds.GameObject:
                return ((GameObject)value).Id.ToString("D");
            case PropertySchemaKinds.Component:
                var component = (GameComponent)value;
                var ownerId = component.gameObject?.Id.ToString("D") ?? Guid.Empty.ToString("D");
                return string.Concat(ownerId, "|", component.GetType().Name);
            case PropertySchemaKinds.GameEvent:
                var gameEvent = (GameEvent)value;
                return string.Join(
                    '|',
                    gameEvent.TargetGameObject?.Id.ToString("D") ?? Guid.Empty.ToString("D"),
                    gameEvent.TargetComponentTypeName,
                    gameEvent.MethodName);
            case PropertySchemaKinds.Collection:
                return ((IList)value).Count.ToString(CultureInfo.InvariantCulture);
            case PropertySchemaKinds.Enum when value.GetType().IsDefined(typeof(FlagsAttribute), inherit: false):
                return EnumNumericToken(value);
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    /// <summary>
    /// Flags enums round-trip as a numeric bitmask so the frontend checkbox list
    /// can test bits without knowing every named combination.
    /// </summary>
    private static string EnumNumericToken(object value)
    {
        var underlying = Enum.GetUnderlyingType(value.GetType());
        var numeric = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
        return Convert.ToString(numeric, CultureInfo.InvariantCulture) ?? "0";
    }

    private bool TryConvert(
        string rawValue,
        Type memberType,
        PropertyFieldDto field,
        object? current,
        out object? converted,
        out string error)
    {
        converted = null;
        error = string.Empty;

        if (!IsSupported(field.Kind))
        {
            error = $"Property '{field.Name}' has an unsupported value kind.";
            return false;
        }

        try
        {
            switch (field.Kind)
            {
                case PropertySchemaKinds.String:
                    var text = NormalizeString(rawValue, field.ReferenceKind);
                    if (memberType == typeof(char))
                    {
                        if (text.Length != 1)
                        {
                            throw new FormatException("Expected exactly one character.");
                        }

                        converted = text[0];
                    }
                    else
                    {
                        converted = text;
                    }

                    return true;
                case PropertySchemaKinds.Boolean:
                    if (bool.TryParse(rawValue, out var boolean))
                    {
                        converted = boolean;
                        return true;
                    }

                    error = $"Cannot convert '{rawValue}' to boolean for '{field.Name}'.";
                    return false;
                case PropertySchemaKinds.Number:
                    converted = Convert.ChangeType(rawValue, memberType, CultureInfo.InvariantCulture);
                    return true;
                case PropertySchemaKinds.Enum:
                    var isFlags = memberType.IsDefined(typeof(FlagsAttribute), inherit: false);
                    if (Enum.TryParse(memberType, rawValue, ignoreCase: true, out var enumeration)
                        && (isFlags || Enum.IsDefined(memberType, enumeration)))
                    {
                        converted = enumeration;
                        return true;
                    }

                    error = $"Cannot convert '{rawValue}' to enum '{memberType.Name}' for '{field.Name}'.";
                    return false;
                case PropertySchemaKinds.Vector2:
                    var parts = rawValue.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2
                        && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                        && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                    {
                        converted = new Vector2(x, y);
                        return true;
                    }

                    error = $"Cannot convert '{rawValue}' to Vector2 for '{field.Name}'; expected 'x,y'.";
                    return false;
                case PropertySchemaKinds.Vector3:
                    var parts3 = rawValue.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts3.Length == 3
                        && float.TryParse(parts3[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x3)
                        && float.TryParse(parts3[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y3)
                        && float.TryParse(parts3[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z3))
                    {
                        converted = new Vector3(x3, y3, z3);
                        return true;
                    }

                    error = $"Cannot convert '{rawValue}' to Vector3 for '{field.Name}'; expected 'x,y,z'.";
                    return false;
                case PropertySchemaKinds.Vector4:
                    var parts4 = rawValue.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts4.Length == 4
                        && float.TryParse(parts4[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x4)
                        && float.TryParse(parts4[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y4)
                        && float.TryParse(parts4[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z4)
                        && float.TryParse(parts4[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var w4))
                    {
                        converted = new Vector4(x4, y4, z4, w4);
                        return true;
                    }

                    error = $"Cannot convert '{rawValue}' to Vector4 for '{field.Name}'; expected 'x,y,z,w'.";
                    return false;
                case PropertySchemaKinds.GameObject:
                    return TryConvertGameObject(rawValue, out converted, out error);
                case PropertySchemaKinds.GameEvent:
                    return TryConvertGameEvent(rawValue, current, out converted, out error);
                case PropertySchemaKinds.Collection:
                    return TryConvertCollection(rawValue, memberType, field, out converted, out error);
                default:
                    error = $"Setting '{field.Kind}' property '{field.Name}' from text is not supported.";
                    return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            error = $"Cannot convert '{rawValue}' to '{memberType.Name}' for '{field.Name}'.";
            return false;
        }
    }

    /// <summary>
    /// Converts comma-separated text into a numeric or string list (e.g.
    /// <c>AnimationComponent.Frames</c> "0,1,2"). Blank text yields an empty
    /// list; unsupported element types are rejected.
    /// </summary>
    private bool TryConvertCollection(
        string rawValue,
        Type memberType,
        PropertyFieldDto field,
        out object? converted,
        out string error)
    {
        converted = null;
        error = string.Empty;

        var elementType = memberType.IsGenericType
            ? memberType.GetGenericArguments()[0]
            : null;
        if (elementType is null || !IsEditableCollectionElementType(elementType))
        {
            error = $"Collection editing supports numeric or string lists only ('{field.Name}' is '{memberType.Name}').";
            return false;
        }

        var tokens = rawValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = (IList)Activator.CreateInstance(memberType)!;
        foreach (var token in tokens)
        {
            try
            {
                list.Add(elementType == typeof(string)
                    ? token
                    : Convert.ChangeType(token, elementType, CultureInfo.InvariantCulture));
            }
            catch (Exception exception) when (
                exception is FormatException or InvalidCastException or OverflowException)
            {
                error = $"Cannot convert '{token}' to {elementType.Name} for '{field.Name}'.";
                return false;
            }
        }

        converted = list;
        return true;
    }

    private bool TryConvertGameEvent(string rawValue, object? current, out object? converted, out string error)
    {
        converted = null;
        error = string.Empty;

        string[] parts;
        if (string.IsNullOrEmpty(rawValue))
        {
            parts = new[] { string.Empty, string.Empty, string.Empty };
        }
        else
        {
            parts = rawValue.Split('|');
            if (parts.Length != 3)
            {
                error = "A GameEvent value must be 'targetId|componentTypeName|methodName'.";
                return false;
            }
        }

        var targetId = parts[0].Trim();
        var componentTypeName = parts[1].Trim();
        var methodName = parts[2].Trim();
        var gameEvent = current as GameEvent ?? new GameEvent();
        var previousTargetId = gameEvent.TargetGameObject?.Id.ToString("D") ?? string.Empty;

        if (!string.Equals(previousTargetId, targetId, StringComparison.OrdinalIgnoreCase))
        {
            GameObject? resolvedTarget = null;
            if (targetId.Length > 0)
            {
                if (_entityResolver is null)
                {
                    error = "No entity resolver is available for GameEvent targets.";
                    return false;
                }

                resolvedTarget = _entityResolver(targetId);
                if (resolvedTarget is null)
                {
                    error = $"Unknown GameEvent target entity '{targetId}'.";
                    return false;
                }
            }

            // WinForms clears both downstream fields when the target changes.
            gameEvent.TargetGameObject = resolvedTarget;
            gameEvent.TargetComponentTypeName = string.Empty;
            gameEvent.MethodName = string.Empty;
        }
        else if (!string.Equals(gameEvent.TargetComponentTypeName ?? string.Empty, componentTypeName, StringComparison.Ordinal))
        {
            // A component change keeps the target but discards the old method.
            gameEvent.TargetComponentTypeName = componentTypeName;
            gameEvent.MethodName = string.Empty;
        }
        else
        {
            gameEvent.MethodName = methodName;
        }

        gameEvent.ClearCache();
        converted = gameEvent;
        return true;
    }

    /// <summary>
    /// Converts an entity GUID string (as produced by the getter) into the
    /// referenced <see cref="GameObject"/>. Empty text clears the reference.
    /// </summary>
    private bool TryConvertGameObject(string rawValue, out object? converted, out string error)
    {
        converted = null;
        error = string.Empty;

        var targetId = rawValue.Trim();
        if (targetId.Length == 0)
        {
            return true;
        }

        if (_entityResolver is null)
        {
            error = "No entity resolver is available for entity references.";
            return false;
        }

        var resolvedTarget = _entityResolver(targetId);
        if (resolvedTarget is null)
        {
            error = $"Unknown entity '{targetId}'.";
            return false;
        }

        converted = resolvedTarget;
        return true;
    }

    private static string NormalizeString(string rawValue, string? referenceKind)
    {
        var value = rawValue;
        if (referenceKind == "spriteFont")
        {
            if (value.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            if (value.EndsWith(".spritefont", StringComparison.OrdinalIgnoreCase))
            {
                return value[..^".spritefont".Length];
            }
        }

        return value;
    }

    private sealed record PropertyMember(
        string Name,
        Type MemberType,
        MemberInfo Info,
        Func<object, object?> Get,
        Action<object, object?> Set,
        bool CanRead,
        bool CanWrite);
}
