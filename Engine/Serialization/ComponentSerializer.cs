using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using GameComponent = Engine.Core.ECS.GameComponent; // Reference MonoGame's Vector2

namespace Engine.Core.Serialization
{
    public static class ComponentSerializer
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;

        private static bool ShouldIgnore(MemberInfo member)
        {
            foreach(var attr in member.GetCustomAttributes(true))
            {
                var attrName = attr.GetType().Name;
                if(attrName == "IgnoreAttribute")
                {
                    return true;
                }
            }
            return false;
        }

        // ====================================================
        // 1. EXPORT PASS
        // ====================================================

        public static Dictionary<string, object> ExportComponent(ECS.GameComponent component)
        {
            var data = new Dictionary<string, object>();
            var type = component.GetType();

            // 1. Fields
            foreach(var field in type.GetFields(Flags))
            {
                if(field.Name == "gameObject" || field.Name == "Parent" || ShouldIgnore(field))
                    continue;

                var value = field.GetValue(component);
                if(value != null)
                {
                    var exported = ExportValue(value);
                    if(exported != null)
                        data[field.Name] = exported;
                }
            }

            // 2. Properties
            foreach(var prop in type.GetProperties(Flags))
            {
                if(!prop.CanRead || !prop.CanWrite || prop.Name == "gameObject" || prop.Name == "Parent" || ShouldIgnore(prop))
                    continue;

                var value = prop.GetValue(component);
                if(value != null)
                {
                    var exported = ExportValue(value);
                    if(exported != null)
                        data[prop.Name] = exported;
                }
            }

            return data;
        }

        private static object ExportValue(object value)
        {
            if(value == null)
                return null;

            Type valType = value.GetType();

            // Primitives & Value Types
            if(valType.IsEnum)
                return value.ToString();
            if(valType == typeof(Vector2))
            {
                var vec = (Vector2) value;
                return new Dictionary<string, float> { { "X", vec.X }, { "Y", vec.Y } };
            }
            if(valType == typeof(Vector3))
            {
                var vec = (Vector3) value;
                return new Dictionary<string, float> { { "X", vec.X }, { "Y", vec.Y }, { "Z", vec.Z } };
            }
            if(valType == typeof(Vector4))
            {
                var vec = (Vector4) value;
                return new Dictionary<string, float> { { "X", vec.X }, { "Y", vec.Y }, { "Z", vec.Z }, { "W", vec.W } };
            }
            if(valType.IsPrimitive || valType == typeof(string))
                return value;

            // Single GameObject Reference -> Store Guid metadata
            if(value is GameObject go)
            {
                return new Dictionary<string, string>
                {
                    { "$ref", "GameObject" },
                    { "Id", go.Id.ToString() }
                };
            }

            // Single GameComponent Reference -> Store Owning GameObject Guid + Component Type Name
            if(value is GameComponent comp)
            {
                string goId = comp.gameObject != null ? comp.gameObject.Id.ToString() : Guid.Empty.ToString();
                return new Dictionary<string, string>
                {
                    { "$ref", "Component" },
                    { "GameObjectId", goId },
                    { "ComponentType", comp.GetType().Name }
                };
            }

            // Single GameEvent Reference / Payload
            if(value is GameEvent gameEvent)
            {
                string targetGoId = gameEvent.TargetGameObject != null ? gameEvent.TargetGameObject.Id.ToString() : Guid.Empty.ToString();
                return new Dictionary<string, object>
                {
                    { "$ref", "GameEvent" },
                    { "TargetGameObjectId", targetGoId },
                    { "TargetComponentTypeName", gameEvent.TargetComponentTypeName ?? string.Empty },
                    { "MethodName", gameEvent.MethodName ?? string.Empty }
                };
            }

            // Targeted: explicit JuiceFX shader parameters (dictionary form per
            // parameter — generic list/export paths drop custom class items).
            if(value is List<ShaderParameterValue> shaderParameters)
            {
                var exportedParameters = new List<object>();
                foreach(var parameter in shaderParameters)
                {
                    if(parameter == null)
                        continue;

                    var exportedParameter = new Dictionary<string, object?>
                    {
                        { "Name", parameter.Name ?? string.Empty },
                        { "Kind", parameter.Kind.ToString() },
                        { "Number", parameter.Number },
                        { "Vector", ExportValue(parameter.Vector) },
                        { "TexturePath", parameter.TexturePath }
                    };
                    if(exportedParameter["TexturePath"] == null)
                        exportedParameter.Remove("TexturePath");

                    exportedParameters.Add(exportedParameter);
                }

                return exportedParameters;
            }

            // Lists & Arrays of References or Values
            if(value is IList list)
            {
                var exportList = new List<object>();
                foreach(var item in list)
                {
                    var exportedItem = ExportValue(item);
                    if(exportedItem != null)
                        exportList.Add(exportedItem);
                }
                return exportList;
            }

            return null;
        }

        // ====================================================
        // 2. IMPORT PASS 1 (Primitives, Enums & Vector2s)
        // UNTOUCHED - Preserves exact existing behavior!
        // ====================================================

        public static void ImportComponent(ECS.GameComponent component, Dictionary<string, object> state)
        {
            if(state == null)
                return;
            var type = component.GetType();

            foreach(var kvp in state)
            {
                try
                {
                    // Try Field
                    var field = type.GetField(kvp.Key, Flags);
                    if(field != null && !ShouldIgnore(field))
                    {
                        if(ImportValue(field.FieldType, kvp.Value, out var importedField))
                        {
                            field.SetValue(component, importedField);
                        }
                        continue;
                    }

                    // Try Property
                    var prop = type.GetProperty(kvp.Key, Flags);
                    if(prop != null && prop.CanWrite && !ShouldIgnore(prop))
                    {
                        if(ImportValue(prop.PropertyType, kvp.Value, out var importedProperty))
                        {
                            prop.SetValue(component, importedProperty, null);
                        }
                    }
                }
                catch
                {
                    // Reference dictionaries are ignored gracefully during primitive pass
                }
            }
        }

        /// <summary>
        /// Primitive/enum/Vector/List<int> import for one member. Returns false when
        /// the value is not a plain-state payload (references resolve in pass 2).
        /// </summary>
        private static bool ImportValue(Type memberType, object raw, out object? value)
        {
            value = null;

            if(memberType.IsEnum)
            {
                value = Enum.Parse(memberType, raw.ToString());
                return true;
            }

            if(memberType == typeof(Vector2))
            {
                value = ParseVector2(raw);
                return true;
            }

            if(memberType == typeof(Vector3))
            {
                value = ParseVector3(raw);
                return true;
            }

            if(memberType == typeof(Vector4))
            {
                value = ParseVector4(raw);
                return true;
            }

            if(memberType == typeof(List<int>))
            {
                value = ParseIntList(raw);
                return true;
            }

            if(memberType == typeof(List<string>))
            {
                value = ParseStringList(raw);
                return true;
            }

            // Targeted: explicit JuiceFX shader parameters (dictionary form per
            // parameter — mirrors the export branch above).
            if(memberType == typeof(List<ShaderParameterValue>))
            {
                value = ParseShaderParameterList(raw);
                return true;
            }

            var converted = Convert.ChangeType(raw, memberType);
            value = converted;
            return true;
        }

        /// <summary>Converts a boxed numeric (or string) value to float without culture-dependent ToString round-trips.</summary>
        private static float ToSingle(object? raw)
        {
            if(raw is float directFloat)
                return directFloat;

            return raw != null && float.TryParse(raw.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0f;
        }

        /// <summary>
        /// Imports a typed parameter list for ShaderComponent.Parameters from
        /// the dictionary form the export branch produces. Entries without a
        /// usable Name are skipped; TexturePath is optional (texture params
        /// without a path fall back to white at bind time).
        /// </summary>
        private static List<ShaderParameterValue> ParseShaderParameterList(object raw)
        {
            var result = new List<ShaderParameterValue>();

            if(raw is not IList list)
                return result;

            foreach(var item in list)
            {
                if(item is not IDictionary entry)
                    continue;

                var name = entry.Contains("Name") ? entry["Name"]?.ToString() : null;
                if(string.IsNullOrWhiteSpace(name))
                    continue;

                var parameter = new ShaderParameterValue
                {
                    Name = name,
                    Number = entry.Contains("Number") ? ToSingle(entry["Number"]) : 0f,
                    TexturePath = entry.Contains("TexturePath") && !string.IsNullOrWhiteSpace(entry["TexturePath"]?.ToString())
                        ? entry["TexturePath"]!.ToString()
                        : null
                };

                if(entry.Contains("Kind") && Enum.TryParse<ShaderParameterKind>(entry["Kind"]?.ToString(), out var kind))
                    parameter.Kind = kind;

                if(entry.Contains("Vector"))
                    parameter.Vector = ParseVector4(entry["Vector"]);

                result.Add(parameter);
            }

            return result;
        }

        /// <summary>
        /// Imports a string list from a YAML list or a comma/space separated
        /// string (tag fields, legacy-safe).
        /// </summary>
        private static List<string> ParseStringList(object raw)
        {
            var result = new List<string>();

            if(raw is IList list)
            {
                foreach(var item in list)
                {
                    var text = item?.ToString();
                    if(!string.IsNullOrWhiteSpace(text))
                        result.Add(text);
                }

                return result;
            }

            if(raw is string textLine)
            {
                foreach(var part in textLine.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = part.Trim();
                    if(trimmed.Length > 0)
                        result.Add(trimmed);
                }
            }

            return result;
        }

        private static List<int> ParseIntList(object raw)
        {
            var result = new List<int>();

            if(raw is IList list)
            {
                foreach(var item in list)
                {
                    if(int.TryParse(item?.ToString(), out var parsed))
                        result.Add(parsed);
                }

                return result;
            }

            if(raw is string text)
            {
                foreach(var part in text.Split(new[] { ',', ' ', ':' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if(int.TryParse(part, out var parsed))
                        result.Add(parsed);
                }
            }

            return result;
        }

        private static Vector3 ParseVector3(object value)
        {
            if(value is Vector3 directVec)
                return directVec;

            if(value is IDictionary dict)
            {
                float x = 0f, y = 0f, z = 0f;
                if(dict.Contains("X")) x = Convert.ToSingle(dict["X"]);
                if(dict.Contains("Y")) y = Convert.ToSingle(dict["Y"]);
                if(dict.Contains("Z")) z = Convert.ToSingle(dict["Z"]);
                return new Vector3(x, y, z);
            }

            if(value is string str)
            {
                var parts = SplitVectorParts(str);
                float x = 0, y = 0, z = 0;
                if(parts.Length > 0) float.TryParse(parts[0], out x);
                if(parts.Length > 1) float.TryParse(parts[1], out y);
                if(parts.Length > 2) float.TryParse(parts[2], out z);
                return new Vector3(x, y, z);
            }

            return Vector3.Zero;
        }

        private static Vector4 ParseVector4(object value)
        {
            if(value is Vector4 directVec)
                return directVec;

            if(value is IDictionary dict)
            {
                float x = 0f, y = 0f, z = 0f, w = 0f;
                if(dict.Contains("X")) x = Convert.ToSingle(dict["X"]);
                if(dict.Contains("Y")) y = Convert.ToSingle(dict["Y"]);
                if(dict.Contains("Z")) z = Convert.ToSingle(dict["Z"]);
                if(dict.Contains("W")) w = Convert.ToSingle(dict["W"]);
                return new Vector4(x, y, z, w);
            }

            if(value is string str)
            {
                var parts = SplitVectorParts(str);
                float x = 0, y = 0, z = 0, w = 0;
                if(parts.Length > 0) float.TryParse(parts[0], out x);
                if(parts.Length > 1) float.TryParse(parts[1], out y);
                if(parts.Length > 2) float.TryParse(parts[2], out z);
                if(parts.Length > 3) float.TryParse(parts[3], out w);
                return new Vector4(x, y, z, w);
            }

            return Vector4.Zero;
        }

        private static string[] SplitVectorParts(string text)
        {
            text = text.Trim('{', '}', ' ');
            return text.Split(new[] { ',', ' ', ':' }, StringSplitOptions.RemoveEmptyEntries);
        }

        // ====================================================
        // 3. IMPORT PASS 2 (Late-Binding Reference Resolver)
        // ====================================================

        public static void ResolveComponentReferences(ECS.GameComponent component, Dictionary<string, object> state, Dictionary<Guid, GameObject> idToEntityMap)
        {
            if(state == null || component == null || idToEntityMap == null)
                return;

            var type = component.GetType();

            foreach(var kvp in state)
            {
                if(kvp.Value == null)
                    continue;

                var field = type.GetField(kvp.Key, Flags);
                var prop = type.GetProperty(kvp.Key, Flags);

                if(field == null && prop == null)
                    continue;
                if(field != null && ShouldIgnore(field))
                    continue;
                if(prop != null && ShouldIgnore(prop))
                    continue;

                Type memberType = field != null ? field.FieldType : prop.PropertyType;

                object resolvedValue = ResolveValue(kvp.Value, memberType, idToEntityMap);
                if(resolvedValue != null)
                {
                    if(field != null)
                        field.SetValue(component, resolvedValue);
                    else if(prop != null && prop.CanWrite)
                        prop.SetValue(component, resolvedValue, null);
                }
            }
        }

        private static object ResolveValue(object rawValue, Type targetType, Dictionary<Guid, GameObject> idToEntityMap)
        {
            // 0. Primitives, enums, and plain vectors (e.g. List<int> animation
            //    frames resolved item-by-item inside the IList branch below).
            if(targetType.IsEnum && rawValue is string enumName)
                return Enum.Parse(targetType, enumName);

            if(rawValue is IConvertible &&
               (targetType.IsPrimitive || targetType == typeof(string)))
            {
                return Convert.ChangeType(rawValue, targetType);
            }

            if(rawValue is IDictionary plainDict && targetType == typeof(Vector2))
                return ParseVector2(plainDict);

            if(rawValue is IDictionary vec3Dict && targetType == typeof(Vector3))
                return ParseVector3(vec3Dict);

            if(rawValue is IDictionary vec4Dict && targetType == typeof(Vector4))
                return ParseVector4(vec4Dict);

            // Targeted: explicit JuiceFX shader parameters re-parse from their
            // dictionary form; the generic IList branch below would treat each
            // parameter dictionary as an unresolvable $ref payload, drop every
            // item and overwrite the imported list with an empty one.
            if(rawValue is IList parameterList && targetType == typeof(List<ShaderParameterValue>))
                return ParseShaderParameterList(parameterList);

            // 1. Single Reference Payload
            if(rawValue is IDictionary dict)
            {
                string refType = GetDictString(dict, "$ref");
                if(refType == "GameObject")
                {
                    string idStr = GetDictString(dict, "Id");
                    if(Guid.TryParse(idStr, out Guid goId) && idToEntityMap.TryGetValue(goId, out var targetGo))
                    {
                        return targetGo;
                    }
                }
                else if(refType == "Component")
                {
                    string goIdStr = GetDictString(dict, "GameObjectId");
                    string compTypeName = GetDictString(dict, "ComponentType");

                    if(Guid.TryParse(goIdStr, out Guid goId) && idToEntityMap.TryGetValue(goId, out var targetGo))
                    {
                        if(targetGo.Components != null)
                        {
                            foreach(var compKvp in targetGo.Components)
                            {
                                if(compKvp.Key.Name.Equals(compTypeName, StringComparison.OrdinalIgnoreCase))
                                {
                                    return compKvp.Value;
                                }
                            }
                        }
                    }
                }
                else if(refType == "GameEvent")
                {
                    var gameEvent = new GameEvent();
                    string targetGoIdStr = GetDictString(dict, "TargetGameObjectId");
                    if(Guid.TryParse(targetGoIdStr, out Guid targetGoId) && idToEntityMap.TryGetValue(targetGoId, out var targetGo))
                    {
                        gameEvent.TargetGameObject = targetGo;
                    }
                    gameEvent.TargetComponentTypeName = GetDictString(dict, "TargetComponentTypeName") ?? string.Empty;
                    gameEvent.MethodName = GetDictString(dict, "MethodName") ?? string.Empty;
                    return gameEvent;
                }
                return null;
            }

            // 2. Collection / List of References
            if(rawValue is IList rawList && typeof(IList).IsAssignableFrom(targetType))
            {
                Type elementType = targetType.IsArray
                    ? targetType.GetElementType()
                    : targetType.GetGenericArguments().FirstOrDefault();

                if(elementType == null)
                    return null;

                var targetList = (IList) Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType));

                foreach(var item in rawList)
                {
                    object resolvedItem = ResolveValue(item, elementType, idToEntityMap);
                    if(resolvedItem != null)
                    {
                        targetList.Add(resolvedItem);
                    }
                }

                if(targetType.IsArray)
                {
                    Array array = Array.CreateInstance(elementType, targetList.Count);
                    targetList.CopyTo(array, 0);
                    return array;
                }

                return targetList;
            }

            return null;
        }

        private static string GetDictString(IDictionary dict, string key)
        {
            if(dict.Contains(key))
                return dict[key]?.ToString();
            return null;
        }

        private static Vector2 ParseVector2(object value)
        {
            if(value is Vector2 directVec)
            {
                return directVec;
            }

            if(value is IDictionary dict)
            {
                float x = 0f;
                float y = 0f;

                if(dict.Contains("X"))
                    x = Convert.ToSingle(dict["X"]);
                if(dict.Contains("Y"))
                    y = Convert.ToSingle(dict["Y"]);

                return new Vector2(x, y);
            }

            if(value is string str)
            {
                str = str.Trim('{', '}', ' ');
                var parts = str.Split(new[] { ',', ' ', ':' }, StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length >= 2)
                {
                    float x = 0, y = 0;
                    if(parts.Length == 2)
                    {
                        float.TryParse(parts[0], out x);
                        float.TryParse(parts[1], out y);
                    }
                    else
                    {
                        for(int i = 0; i < parts.Length - 1; i++)
                        {
                            if(parts[i].Equals("X", StringComparison.OrdinalIgnoreCase))
                                float.TryParse(parts[i + 1], out x);
                            if(parts[i].Equals("Y", StringComparison.OrdinalIgnoreCase))
                                float.TryParse(parts[i + 1], out y);
                        }
                    }
                    return new Vector2(x, y);
                }
            }

            return Vector2.Zero;
        }
    }
}