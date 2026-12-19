using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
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

        // Canonical $ref keys are full type names (namespace + type); legacy
        // files use the short names, which the read path still accepts
        // case-insensitively.
        private static readonly string GameObjectRefId = typeof(GameObject).FullName!;
        private static readonly string ComponentRefId = typeof(GameComponent).FullName!;
        private static readonly string GameEventRefId = typeof(GameEvent).FullName!;

        private static bool ShouldIgnore(MemberInfo member)
        {
            // Real attribute type first: robust typeof identity for the
            // engine's own [Ignore]. The name-string check stays as a
            // fallback for attribute types loaded in collectible ALCs,
            // where typeof identity can break.
            if(member.IsDefined(typeof(IgnoreAttribute), true))
                return true;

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
        // 0. PER-TYPE REFLECTION METADATA CACHE (BF30)
        // Mirrors GameEvent.GetSweepMembers: member lists and their
        // precomputed ignore decisions are built once per component type
        // instead of on every export/import/resolve call.
        // ====================================================

        /// One serializable member; exactly one of Field/Prop is set. The
        /// ignore decision is resolved at cache time.
        private sealed class MemberSlot
        {
            public FieldInfo? Field;
            public PropertyInfo? Prop;
            public bool Ignored;
        }

        /// Per member NAME: the field slot (if any) and property slot (if any).
        /// Import checks the field first, exactly like the uncached GetField/
        /// GetProperty lookups did.
        private sealed class MemberNameGroup
        {
            public MemberSlot? FieldSlot;
            public MemberSlot? PropSlot;
        }

        private static readonly Dictionary<Type, List<MemberSlot>> _memberSlotsByType = new();
        private static readonly Dictionary<Type, Dictionary<string, MemberNameGroup>> _memberSlotsByName = new();
        private static readonly object _memberCacheLock = new();

        /// Serializable members in export order: public instance fields first,
        /// then public readable+writable properties, exactly as the uncached
        /// GetFields/GetProperties passes produced them.
        private static List<MemberSlot> GetMemberSlots(Type type)
        {
            lock(_memberCacheLock)
            {
                if(_memberSlotsByType.TryGetValue(type, out var cached))
                    return cached;

                var slotsByName = new Dictionary<string, MemberNameGroup>();
                var slots = new List<MemberSlot>();

                foreach(var field in type.GetFields(Flags))
                {
                    if(field.Name == "gameObject" || field.Name == "Parent")
                        continue;

                    var slot = new MemberSlot { Field = field, Ignored = ShouldIgnore(field) };
                    slots.Add(slot);
                    GroupFor(slotsByName, field.Name).FieldSlot = slot;
                }

                foreach(var prop in type.GetProperties(Flags))
                {
                    if(!prop.CanRead || !prop.CanWrite || prop.Name == "gameObject" || prop.Name == "Parent")
                        continue;

                    var slot = new MemberSlot { Prop = prop, Ignored = ShouldIgnore(prop) };
                    slots.Add(slot);
                    GroupFor(slotsByName, prop.Name).PropSlot = slot;
                }

                _memberSlotsByType[type] = slots;
                _memberSlotsByName[type] = slotsByName;
                return slots;
            }
        }

        private static Dictionary<string, MemberNameGroup> GetMemberSlotsByName(Type type)
        {
            GetMemberSlots(type);
            lock(_memberCacheLock)
            {
                return _memberSlotsByName[type];
            }
        }

        private static MemberNameGroup GroupFor(Dictionary<string, MemberNameGroup> slotsByName, string name)
        {
            if(slotsByName.TryGetValue(name, out var existing))
                return existing;

            var group = new MemberNameGroup();
            slotsByName[name] = group;
            return group;
        }

        // ====================================================
        // 1. EXPORT PASS
        // ====================================================

        public static Dictionary<string, object> ExportComponent(ECS.GameComponent component)
        {
            var data = new Dictionary<string, object>();
            var type = component.GetType();

            // BF30: iterate the per-type cached member list (fields first, then
            // properties — the same order the uncached passes produced).
            foreach(var slot in GetMemberSlots(type))
            {
                if(slot.Field != null)
                {
                    var field = slot.Field;
                    if(slot.Ignored)
                        continue;

                    var fieldValue = field.GetValue(component);
                    if(fieldValue != null)
                    {
                        var exportedField = ExportValue(fieldValue);
                        if(exportedField != null)
                            data[field.Name] = exportedField;
                        else
                            Log.Warning($"[ComponentSerializer] Skipped field '{field.Name}' on component '{type.Name}': value type '{fieldValue.GetType().Name}' has no serialization path.");
                    }
                }
                else if(slot.Prop != null)
                {
                    var prop = slot.Prop;
                    if(slot.Ignored)
                        continue;

                    var propValue = prop.GetValue(component);
                    if(propValue != null)
                    {
                        var exportedProp = ExportValue(propValue);
                        if(exportedProp != null)
                            data[prop.Name] = exportedProp;
                        else
                            Log.Warning($"[ComponentSerializer] Skipped property '{prop.Name}' on component '{type.Name}': value type '{propValue.GetType().Name}' has no serialization path.");
                    }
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

            // Guids (e.g. DataComponent.AssetID) export as their string form;
            // ImportValue parses them back with Guid.TryParse.
            if(valType == typeof(Guid))
                return value.ToString();

            // Database (palette) reference -> Store Database Guid so a later
            // load can re-wire DataComponent.DatabaseReference.
            if(value is Database dbRef)
            {
                return new Dictionary<string, string>
                {
                    { "$ref", typeof(Database).FullName! },
                    { "Id", dbRef.ID.ToString() }
                };
            }

            // Single GameObject Reference -> Store Guid metadata
            if(value is GameObject go)
            {
                return new Dictionary<string, string>
                {
                    { "$ref", GameObjectRefId },
                    { "Id", go.Id.ToString() }
                };
            }

            // Single GameComponent Reference -> Store Owning GameObject Guid + Component Type Name
            if(value is GameComponent comp)
            {
                string goId = comp.gameObject != null ? comp.gameObject.Id.ToString() : Guid.Empty.ToString();
                var reference = new Dictionary<string, string>
                {
                    { "$ref", ComponentRefId },
                    { "GameObjectId", goId },
                    { "ComponentType", comp.GetType().Name }
                };

                // Database rows carry no GameObject; their stable identity is
                // the referenced database row's AssetID (see ResolveValue).
                if(comp is DataComponent dataRow)
                    reference["AssetId"] = dataRow.AssetID.ToString();

                return reference;
            }

            // Single GameEvent Reference / Payload
            if(value is GameEvent gameEvent)
            {
                // BF15 safety net: a target that already left the scene must not
                // round-trip as a live GUID — persist it exactly like a null
                // target (the active sweep in EntityManager.RemoveEntity and
                // GameObject.DetachComponent normally nulls these first).
                string targetGoId = gameEvent.TargetGameObject != null && !gameEvent.TargetGameObject._isDestroyed
                    ? gameEvent.TargetGameObject.Id.ToString()
                    : Guid.Empty.ToString();
                return new Dictionary<string, object>
                {
                    { "$ref", GameEventRefId },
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

            // Targeted: AudioComponent effect slots (Phase 3b) — flat dict per
            // slot (generic list path drops custom class items, same reason as
            // ShaderParameterValue above).
            if(value is List<AudioEffectSlot> audioEffectSlots)
            {
                var exportedSlots = new List<object>();
                foreach(var slot in audioEffectSlots)
                {
                    if(slot == null)
                        continue;

                    exportedSlots.Add(slot.ExportFlat());
                }

                return exportedSlots;
            }

            // Targeted: ParticleEmitterComponent burst schedule — flat dict
            // per burst (the generic list path drops custom struct items,
            // same reason as ShaderParameterValue above).
            if(value is List<ParticleBurst> particleBursts)
            {
                var exportedBursts = new List<object>();
                foreach(var burst in particleBursts)
                {
                    exportedBursts.Add(new Dictionary<string, object>
                    {
                        { "Time", burst.Time },
                        { "Count", burst.Count }
                    });
                }

                return exportedBursts;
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

            // BF30: per-type cached name -> member-group map (field checked
            // before property, case-sensitive — the GetField/GetProperty
            // semantics are unchanged).
            var slotsByName = GetMemberSlotsByName(type);

            foreach(var kvp in state)
            {
                try
                {
                    if(!slotsByName.TryGetValue(kvp.Key, out var group))
                        continue;

                    // Try Field (a name with a field never falls through to the
                    // property, matching the original unconditional continue).
                    if(group.FieldSlot != null)
                    {
                        var field = group.FieldSlot.Field!;
                        if(!group.FieldSlot.Ignored)
                        {
                            if(ImportValue(field.FieldType, kvp.Value, out var importedField))
                            {
                                field.SetValue(component, importedField);
                            }
                        }
                        continue;
                    }

                    // Try Property
                    var prop = group.PropSlot!.Prop!;
                    if(!group.PropSlot.Ignored)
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
        /// Primitive/enum/Vector/List&lt;int&gt;/Guid import for one member. Returns false when
        /// the value is not a plain-state payload (references resolve in pass 2) or cannot
        /// be converted (the per-member catch dropped it the same way before).
        /// Internal for tests: proves the happy path throws no first-chance exceptions.
        /// </summary>
        internal static bool ImportValue(Type memberType, object raw, out object? value)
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

            // Targeted: AudioComponent effect slots (Phase 3b — dictionary form
            // per slot, mirrors the export branch above).
            if(memberType == typeof(List<AudioEffectSlot>))
            {
                value = ParseAudioEffectSlotList(raw);
                return true;
            }

            // Targeted: ParticleEmitterComponent burst schedule (dictionary
            // form per burst — mirrors the export branch above).
            if(memberType == typeof(List<ParticleBurst>))
            {
                value = ParseParticleBurstList(raw);
                return true;
            }

            // Convert.ChangeType(null, T) returned null and the caller's
            // SetValue(null) ran (succeeding for reference/string members,
            // throwing for value types — swallowed either way). Keep that.
            if(raw == null)
            {
                value = null;
                return true;
            }

            // Guid targets have no IConvertible support, so the old
            // Convert.ChangeType probe threw for every Guid member on every
            // component (the first-chance InvalidCastException storm during
            // Database/TileMap/Scene loads). Parse instead; a Guid member that
            // fails to parse is skipped exactly as before — the per-member
            // catch dropped it, and DatabaseSerializer/DataComponent.Clone
            // re-assign AssetID explicitly after the import pass.
            if(memberType == typeof(Guid))
            {
                if(raw is Guid directGuid)
                {
                    value = directGuid;
                    return true;
                }

                if(raw is string guidText && Guid.TryParse(guidText, out var parsedGuid))
                {
                    value = parsedGuid;
                    return true;
                }

                value = null;
                return false;
            }

            // Convert.ChangeType can only ever produce these target types; for
            // anything else (reference payloads, unconvertible structs) it
            // threw InvalidCastException unconditionally and the per-member
            // catch dropped the value. A non-IConvertible payload now skips
            // the member without the exception — same outcome, no storm.
            if(memberType.IsPrimitive || memberType == typeof(string) ||
               memberType == typeof(object) || memberType == typeof(decimal) ||
               memberType == typeof(DateTime))
            {
                if(raw is IConvertible convertibleRaw)
                {
                    value = Convert.ChangeType(convertibleRaw, memberType);
                    return true;
                }

                value = null;
                return false;
            }

            value = null;
            return false;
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
        /// Imports AudioComponent effect slots (Phase 3b) from the flat
        /// per-slot dictionaries produced by <see cref="AudioEffectSlot.ExportFlat"/>.
        /// Unknown type names are warned about and skipped, never fatal; every
        /// known slot is schema-clamped through <see cref="AudioEffectSlot.Normalize"/>.
        /// </summary>
        private static List<AudioEffectSlot> ParseAudioEffectSlotList(object raw)
        {
            var result = new List<AudioEffectSlot>();

            if(raw is not IList list)
                return result;

            foreach(var item in list)
            {
                if(item is not IDictionary entry)
                    continue;

                var typeName = entry.Contains("Type") ? entry["Type"]?.ToString() : null;
                if(string.IsNullOrWhiteSpace(typeName))
                    continue;

                var slot = new AudioEffectSlot { Type = typeName! };
                if(!slot.IsKnownType)
                {
                    Log.Warning($"[ComponentSerializer] Dropped audio effect slot with unknown type '{typeName}'.");
                    continue;
                }

                if(entry.Contains("Mix"))
                    slot.Mix = ToSingle(entry["Mix"]);
                if(entry.Contains("TimeMs"))
                    slot.TimeMs = ToSingle(entry["TimeMs"]);
                if(entry.Contains("Feedback"))
                    slot.Feedback = ToSingle(entry["Feedback"]);
                if(entry.Contains("RateHz"))
                    slot.RateHz = ToSingle(entry["RateHz"]);
                if(entry.Contains("DepthMs"))
                    slot.DepthMs = ToSingle(entry["DepthMs"]);
                if(entry.Contains("CutoffHz"))
                    slot.CutoffHz = ToSingle(entry["CutoffHz"]);
                if(entry.Contains("Q"))
                    slot.Q = ToSingle(entry["Q"]);
                if(entry.Contains("Drive"))
                    slot.Drive = ToSingle(entry["Drive"]);
                if(entry.Contains("RoomSize"))
                    slot.RoomSize = ToSingle(entry["RoomSize"]);
                if(entry.Contains("Damp"))
                    slot.Damp = ToSingle(entry["Damp"]);
                if(entry.Contains("ThresholdDb"))
                    slot.ThresholdDb = ToSingle(entry["ThresholdDb"]);
                if(entry.Contains("Ratio"))
                    slot.Ratio = ToSingle(entry["Ratio"]);
                if(entry.Contains("AttackMs"))
                    slot.AttackMs = ToSingle(entry["AttackMs"]);
                if(entry.Contains("ReleaseMs"))
                    slot.ReleaseMs = ToSingle(entry["ReleaseMs"]);
                if(entry.Contains("MakeupDb"))
                    slot.MakeupDb = ToSingle(entry["MakeupDb"]);

                slot.Normalize();
                result.Add(slot);
            }

            return result;
        }

        /// <summary>
        /// Imports the ParticleEmitterComponent burst schedule from the flat
        /// {Time, Count} dict form the export branch produces. Entries that
        /// are not dicts are skipped; Count clamps at zero.
        /// </summary>
        private static List<ParticleBurst> ParseParticleBurstList(object raw)
        {
            var result = new List<ParticleBurst>();

            if(raw is not IList list)
                return result;

            foreach(var item in list)
            {
                if(item is not IDictionary entry)
                    continue;

                var burst = new ParticleBurst
                {
                    Time = entry.Contains("Time") ? ToSingle(entry["Time"]) : 0f,
                    Count = entry.Contains("Count") ? Math.Max(0, Convert.ToInt32(entry["Count"])) : 0
                };

                result.Add(burst);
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

        // BF30: $ref type dispatch through a case-insensitive dictionary. The
        // seeded keys keep the BF13 match rules exactly: the canonical full
        // type name (namespace + type) and the legacy short name, both matched
        // case-insensitively.
        private enum RefKind
        {
            None,
            Database,
            GameObject,
            Component,
            GameEvent
        }

        private static readonly Dictionary<string, RefKind> RefKindByKey = new(StringComparer.OrdinalIgnoreCase)
        {
            { typeof(Database).FullName!, RefKind.Database },
            { "Database", RefKind.Database },
            { GameObjectRefId, RefKind.GameObject },
            { "GameObject", RefKind.GameObject },
            { ComponentRefId, RefKind.Component },
            { "Component", RefKind.Component },
            { GameEventRefId, RefKind.GameEvent },
            { "GameEvent", RefKind.GameEvent }
        };

        private static RefKind ResolveRefKind(string refType)
        {
            return RefKindByKey.TryGetValue(refType, out var kind) ? kind : RefKind.None;
        }

        public static void ResolveComponentReferences(ECS.GameComponent component, Dictionary<string, object> state, Dictionary<Guid, GameObject>? idToEntityMap, Dictionary<Guid, DataComponent>? databaseRowMap = null, Database? owningDatabase = null, IDatabaseRegistry? databaseRegistry = null)
        {
            if(state == null || component == null)
                return;
            if(idToEntityMap == null && databaseRowMap == null && databaseRegistry == null)
                return;

            var type = component.GetType();

            // BF30: per-type cached name -> member-group map, same lookup
            // precedence and ignore rules as the uncached version.
            var slotsByName = GetMemberSlotsByName(type);

            foreach(var kvp in state)
            {
                if(kvp.Value == null)
                    continue;

                if(!slotsByName.TryGetValue(kvp.Key, out var group))
                    continue;

                FieldInfo? field = null;
                PropertyInfo? prop = null;
                Type memberType;

                if(group.FieldSlot != null)
                {
                    // A field-ignored name never falls through to the property
                    // (the original ShouldIgnore(field) continue skipped both).
                    if(group.FieldSlot.Ignored)
                        continue;

                    field = group.FieldSlot.Field!;
                    memberType = field.FieldType;
                }
                else
                {
                    if(group.PropSlot!.Ignored)
                        continue;

                    prop = group.PropSlot.Prop!;
                    memberType = prop.PropertyType;
                }

                object resolvedValue = ResolveValue(kvp.Value, memberType, idToEntityMap, databaseRowMap, owningDatabase, databaseRegistry);
                if(resolvedValue != null)
                {
                    if(field != null)
                        field.SetValue(component, resolvedValue);
                    else if(prop != null && prop.CanWrite)
                        prop.SetValue(component, resolvedValue, null);
                }
            }
        }

        private static object ResolveValue(object rawValue, Type targetType, Dictionary<Guid, GameObject>? idToEntityMap, Dictionary<Guid, DataComponent>? databaseRowMap, Database? owningDatabase, IDatabaseRegistry? databaseRegistry = null)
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

            // Targeted: AudioComponent effect slots re-parse from their
            // dictionary form (same reason as the shader branch above).
            if(rawValue is IList effectSlotList && targetType == typeof(List<AudioEffectSlot>))
                return ParseAudioEffectSlotList(effectSlotList);

            // 1. Single Reference Payload
            if(rawValue is IDictionary dict)
            {
                string refType = GetDictString(dict, "$ref") ?? string.Empty;

                // Database (palette) reference: re-wires to the database being
                // loaded when the saved GUID matches it (self-reference), and
                // since BF40 to any other loaded database via the injected
                // registry (cross-file references no longer stay dangling).
                if(ResolveRefKind(refType) == RefKind.Database)
                {
                    string dbIdStr = GetDictString(dict, "Id");
                    if(Guid.TryParse(dbIdStr, out Guid dbId))
                    {
                        if(owningDatabase != null && dbId == owningDatabase.ID)
                            return owningDatabase;

                        // Diagnostic bisect switch: with
                        // TESSERACT2D_REF_REGISTRY=0 the cross-file registry
                        // consult is skipped (same-file-only rewiring).
                        if(!DiagnosticSwitches.RefRegistry)
                        {
                            LogRefRegistryDisabledOnce();
                            return null;
                        }

                        return databaseRegistry?.GetDatabaseById(dbId);
                    }

                    return null;
                }

                if(ResolveRefKind(refType) == RefKind.GameObject)
                {
                    string idStr = GetDictString(dict, "Id");
                    if(idToEntityMap != null && Guid.TryParse(idStr, out Guid goId) && idToEntityMap.TryGetValue(goId, out var targetGo))
                    {
                        return targetGo;
                    }
                }
                else if(ResolveRefKind(refType) == RefKind.Component)
                {
                    // Database rows are identified by their AssetID (they carry
                    // no GameObject); resolve against the loaded row map first.
                    string rowIdStr = GetDictString(dict, "AssetId");
                    if(databaseRowMap != null && Guid.TryParse(rowIdStr, out Guid rowId) && databaseRowMap.TryGetValue(rowId, out var row))
                    {
                        return row;
                    }

                    // BF40: the row may live in another loaded database (a
                    // cross-file row reference) — consult the registry.
                    if(Guid.TryParse(rowIdStr, out Guid crossRowId))
                    {
                        // Diagnostic bisect switch: with
                        // TESSERACT2D_REF_REGISTRY=0 the cross-file registry
                        // consult is skipped (same-file-only rewiring).
                        if(!DiagnosticSwitches.RefRegistry)
                        {
                            LogRefRegistryDisabledOnce();
                        }
                        else
                        {
                            var crossRow = databaseRegistry?.FindRowByAssetId(crossRowId);
                            if(crossRow != null)
                            {
                                return crossRow;
                            }
                        }
                    }

                    string goIdStr = GetDictString(dict, "GameObjectId");
                    string compTypeName = GetDictString(dict, "ComponentType");

                    if(idToEntityMap != null && Guid.TryParse(goIdStr, out Guid goId) && idToEntityMap.TryGetValue(goId, out var targetGo))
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
                else if(ResolveRefKind(refType) == RefKind.GameEvent)
                {
                    var gameEvent = new GameEvent();
                    string targetGoIdStr = GetDictString(dict, "TargetGameObjectId");
                    if(idToEntityMap != null && Guid.TryParse(targetGoIdStr, out Guid targetGoId) && idToEntityMap.TryGetValue(targetGoId, out var targetGo))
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
                    object resolvedItem = ResolveValue(item, elementType, idToEntityMap, databaseRowMap, owningDatabase, databaseRegistry);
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

        /// <summary>
        /// Diagnostic: logged once per session when TESSERACT2D_REF_REGISTRY=0
        /// so a bisect run is self-documenting without spamming per resolve.
        /// </summary>
        private static bool _refRegistryDisabledLogged;

        private static void LogRefRegistryDisabledOnce()
        {
            if(_refRegistryDisabledLogged)
                return;

            _refRegistryDisabledLogged = true;
            Log.Info(
                "[Refs] cross-database registry disabled (TESSERACT2D_REF_REGISTRY=0); only same-file references re-wire.",
                source: "ComponentSerializer",
                category: "serialization");
        }

        /// <summary>
        /// BF40: walks a serialized property map and reports whether it still
        /// holds a database-dependent reference this load pass could not
        /// resolve — a Database $ref pointing at another file's database, or a
        /// pure row $ref (AssetID, no GameObject) that is not in the row map.
        /// DatabaseSerializer flags such rows on
        /// <see cref="Database.PendingReferenceRewires"/> so the owning
        /// DatabaseManager re-runs the resolve pass once the target database
        /// registers (cross-file load order). Scene-dependent references
        /// (GameObject/GameEvent) and malformed refs are never flagged.
        /// </summary>
        public static bool HasUnresolvedCrossDatabaseReference(IDictionary<string, object> propertyMap, Database? owningDatabase, Dictionary<Guid, DataComponent>? databaseRowMap, IDatabaseRegistry? databaseRegistry)
        {
            ArgumentNullException.ThrowIfNull(propertyMap);

            // Diagnostic bisect switch: with TESSERACT2D_REF_REGISTRY=0 the
            // unresolved-ref detector (and its deep list walk) is skipped, so
            // no row is ever queued on PendingReferenceRewires.
            if(!DiagnosticSwitches.RefRegistry)
            {
                LogRefRegistryDisabledOnce();
                return false;
            }

            foreach(var value in propertyMap.Values)
            {
                if(HasUnresolvedCrossDatabaseReferenceValue(value, owningDatabase, databaseRowMap, databaseRegistry))
                    return true;
            }

            return false;
        }

        private static bool HasUnresolvedCrossDatabaseReferenceValue(object? rawValue, Database? owningDatabase, Dictionary<Guid, DataComponent>? databaseRowMap, IDatabaseRegistry? databaseRegistry)
        {
            if(rawValue is IDictionary dict)
            {
                string refType = GetDictString(dict, "$ref") ?? string.Empty;

                switch(ResolveRefKind(refType))
                {
                    case RefKind.Database:
                        string dbIdStr = GetDictString(dict, "Id");
                        if(Guid.TryParse(dbIdStr, out Guid dbId))
                        {
                            if(owningDatabase != null && dbId == owningDatabase.ID)
                                return false; // self-reference: resolved via owningDatabase

                            return databaseRegistry?.GetDatabaseById(dbId) == null;
                        }

                        return false; // malformed: can never resolve

                    case RefKind.Component:
                        string rowIdStr = GetDictString(dict, "AssetId");
                        string goIdStr = GetDictString(dict, "GameObjectId");

                        // Scene component references (a real GameObject id) are
                        // not database-load dependent; skip them.
                        if(!string.IsNullOrEmpty(goIdStr) &&
                           Guid.TryParse(goIdStr, out Guid goId) &&
                           goId != Guid.Empty)
                            return false;

                        if(Guid.TryParse(rowIdStr, out Guid rowId))
                        {
                            if(databaseRowMap != null && databaseRowMap.ContainsKey(rowId))
                                return false; // same-file row: resolved via rowMap

                            return databaseRegistry?.FindRowByAssetId(rowId) == null;
                        }

                        return false;

                    default:
                        return false;
                }
            }

            if(rawValue is IList list)
            {
                foreach(var item in list)
                {
                    if(HasUnresolvedCrossDatabaseReferenceValue(item, owningDatabase, databaseRowMap, databaseRegistry))
                        return true;
                }
            }

            return false;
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