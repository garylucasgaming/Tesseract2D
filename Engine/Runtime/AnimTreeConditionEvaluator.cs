using Engine.Core.ECS;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Evaluates <see cref="AnimTreeCondition"/> data conditions against an
    /// entity's live components — the read-side mirror of
    /// <see cref="GameEvent"/>'s cached invoke. Property getters are cached per
    /// (component type, property) as compiled delegates, so a transition
    /// polling the same property every tick pays reflection once. A component
    /// type or property the cache cannot resolve makes the condition evaluate
    /// false; <c>animtree.validate</c> surfaces the same gap as a warning.
    /// </summary>
    public static class AnimTreeConditionEvaluator
    {
        private static readonly ConcurrentDictionary<(Type ComponentType, string PropertyName), Func<object, object?>?> Getters = new();

        /// <summary>Diagnostic/test surface: how many getters are cached.</summary>
        public static int CachedGetterCount => Getters.Count;

        /// <summary>Drops every cached getter (tests, hot reload).</summary>
        public static void ClearGetterCache() => Getters.Clear();

        /// <summary>All conditions must hold; an empty list always holds.</summary>
        public static bool AreSatisfied(GameObject? entity, IReadOnlyList<AnimTreeCondition>? conditions)
        {
            if (conditions is null || conditions.Count == 0)
                return true;
            if (entity is null)
                return false;

            foreach (var condition in conditions)
            {
                if (!IsSatisfied(entity, condition))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// One condition against one entity: resolves the component by short or
        /// full name (the same match rule <see cref="GameEvent"/> uses), pulls
        /// the cached getter, and applies the authored operator. Anything the
        /// runtime cannot resolve or coerce evaluates false — never throws.
        /// </summary>
        public static bool IsSatisfied(GameObject entity, AnimTreeCondition condition)
        {
            ArgumentNullException.ThrowIfNull(entity);
            ArgumentNullException.ThrowIfNull(condition);

            var component = FindComponent(entity, condition.ComponentType);
            if (component is null)
                return false;

            var getter = Getters.GetOrAdd(
                (component.GetType(), condition.PropertyName ?? string.Empty),
                static key => CreateGetter(key.ComponentType, key.PropertyName));
            if (getter is null)
                return false;

            object? actual;
            try
            {
                actual = getter(component);
            }
            catch (Exception exception)
            {
                // A getter that started throwing (removed member, hot reload) is
                // evicted so the next evaluation rebuilds it — same recovery
                // shape as GameEvent.ClearCache.
                Utilities.Log.Error($"[AnimTree] Condition getter for '{component.GetType().Name}.{condition.PropertyName}' failed: {exception.Message}");
                Getters.TryRemove((component.GetType(), condition.PropertyName ?? string.Empty), out _);
                return false;
            }

            return Compare(actual, condition.Operator, condition.Value);
        }

        /// <summary>Same component match rule as GameEvent: full name first, then short name.</summary>
        private static GameComponent? FindComponent(GameObject entity, string componentTypeName)
        {
            if (string.IsNullOrWhiteSpace(componentTypeName))
                return null;

            GameComponent? match = null;
            foreach (var component in entity.Components.Values)
            {
                var type = component.GetType();
                if (string.Equals(type.FullName, componentTypeName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(type.Name, componentTypeName, StringComparison.OrdinalIgnoreCase))
                {
                    match = component;
                    break;
                }
            }

            return match;
        }

        /// <summary>
        /// Builds the cached getter for one (component type, property) pair: a
        /// compiled <c>(object instance) => (object?)value</c> delegate over the
        /// public property or field. Null when the member does not exist.
        /// </summary>
        private static Func<object, object?>? CreateGetter(Type componentType, string propertyName)
        {
            if (componentType is null || string.IsNullOrEmpty(propertyName))
                return null;

            PropertyInfo? property = null;
            FieldInfo? field = null;
            try
            {
                property = componentType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                field = property is null
                    ? componentType.GetField(propertyName, BindingFlags.Public | BindingFlags.Instance)
                    : null;
            }
            catch (AmbiguousMatchException)
            {
                return null; // Hiding members across the hierarchy: refuse rather than guess.
            }

            MemberExpression member;
            if (property is not null && property.CanRead && property.GetIndexParameters().Length == 0)
            {
                var parameter = Expression.Parameter(typeof(object), "instance");
                member = Expression.Property(Expression.Convert(parameter, componentType), property);
                var body = Expression.Convert(member, typeof(object));
                return Expression.Lambda<Func<object, object?>>(body, parameter).Compile();
            }

            if (field is null)
                return null;

            var fieldParameter = Expression.Parameter(typeof(object), "instance");
            member = Expression.Field(Expression.Convert(fieldParameter, componentType), field);
            var fieldBody = Expression.Convert(member, typeof(object));
            return Expression.Lambda<Func<object, object?>>(fieldBody, fieldParameter).Compile();
        }

        private static bool Compare(object? actual, string? rawOperator, string? rawValue)
        {
            var op = (rawOperator ?? string.Empty).Trim();
            var text = rawValue ?? string.Empty;

            if (op.Equals("IsTrue", StringComparison.OrdinalIgnoreCase))
                return Truthy(actual);
            if (op.Equals("IsFalse", StringComparison.OrdinalIgnoreCase))
                return !Truthy(actual);

            if (op == "==")
                return LooseEquals(actual, text);
            if (op == "!=")
                return !LooseEquals(actual, text);
            if (op == ">" || op == "<")
                return CompareOrdered(actual, text, op == ">");

            return false; // Unknown operator: never satisfied.
        }

        /// <summary>
        /// Equality with sensible coercion per the actual value's kind: bools
        /// parse their text as a bool, numbers parse as a double, enums match by
        /// name or numeric value, anything else (including null and strings)
        /// compares as text. A value that cannot be coerced to the actual kind
        /// makes equality false.
        /// </summary>
        private static bool LooseEquals(object? actual, string text)
        {
            if (actual is null)
                return string.IsNullOrWhiteSpace(text);
            if (actual is bool actualBool)
                return bool.TryParse(text, out var authoredBool) && actualBool == authoredBool;
            if (actual is Enum actualEnum)
                return EnumEquals(actualEnum, text);
            if (IsNumber(actual))
                return TryNumber(text, out var authoredNumber) && ToDouble(actual) == authoredNumber;
            if (actual is char actualChar)
                return string.Equals(actualChar.ToString(), text, StringComparison.Ordinal);
            return string.Equals(actual.ToString(), text, StringComparison.Ordinal);
        }

        private static bool EnumEquals(Enum actual, string text)
        {
            var type = actual.GetType();
            if (Enum.TryParse(type, text, ignoreCase: true, out var parsed) && Enum.Equals(parsed, actual))
                return true;
            return TryNumber(text, out var number) && Convert.ToInt64(actual) == (long)number;
        }

        private static bool CompareOrdered(object? actual, string text, bool greater)
        {
            if (!TryNumber(text, out var authored))
                return false;
            var actualNumber = NumberOrNull(actual);
            if (actualNumber is null)
                return false;
            return greater ? actualNumber.Value > authored : actualNumber.Value < authored;
        }

        /// <summary>Truthy for IsTrue/IsFalse: false for null/false/zero/blank, true otherwise.</summary>
        private static bool Truthy(object? actual)
        {
            if (actual is null)
                return false;
            if (actual is bool b)
                return b;
            if (actual is char c)
                return c != '\0';
            if (actual is string s)
                return s.Length > 0 && !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) && s != "0";
            if (actual is Enum)
                return Convert.ToInt64(actual) != 0;
            var number = NumberOrNull(actual);
            return number is > 0 || number is < 0;
        }

        /// <summary>
        /// Coerces the actual value into a double for ordering and truthiness:
        /// numbers directly, bools as 1/0, numeric strings via invariant parse.
        /// Null for anything else.
        /// </summary>
        private static double? NumberOrNull(object? value)
        {
            if (value is null)
                return null;
            if (IsNumber(value))
                return ToDouble(value);
            if (value is bool b)
                return b ? 1d : 0d;
            if (value is string s && TryNumber(s, out var parsed))
                return parsed;
            return null;
        }

        private static bool IsNumber(object value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

        private static double ToDouble(object value) => Convert.ToDouble(value, CultureInfo.InvariantCulture);

        private static bool TryNumber(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
