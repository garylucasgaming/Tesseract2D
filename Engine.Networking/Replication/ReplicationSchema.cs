using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Networking.Replication;

/// <summary>
/// How a <c>[Sync]</c> property is encoded on the wire. See
/// <see cref="ReplicationProtocol"/> for the byte-level encoding of each kind.
/// </summary>
public enum SyncPropertyWireType : byte
{
    Bool = 0,
    Byte = 1,
    Int32 = 2,
    Float32 = 3,
    Float64 = 4,
    String = 5,
    Vector2 = 6,
    Vector3 = 7,
    Vector4 = 8,
    ColorRgba = 9,
}

/// <summary>
/// One replicated member of a component schema: a public instance property
/// tagged <see cref="SyncAttribute"/> with a precompiled getter/setter. The
/// accessors are compiled once when the schema is built (never per frame).
/// </summary>
public sealed class SyncProperty
{
    public required PropertyInfo Property { get; init; }
    public required SyncPropertyWireType WireType { get; init; }
    public required Func<object, object?> Getter { get; init; }
    public required Action<object, object?> Setter { get; init; }
    public required bool OwnerWritable { get; init; }
    public required bool Interpolate { get; init; }

    public string Name => Property.Name;
    public Type PropertyType => Property.PropertyType;
}

/// <summary>
/// The replication schema of one component type: its stable wire id plus every
/// replicable <c>[Sync]</c> property in declaration order. Property indices in
/// this order are the indices used in snapshot presence bitmasks, and they are
/// stable across peers because both sides compile the same component types.
/// </summary>
public sealed class ComponentSchema
{
    public Type ComponentType { get; }

    /// <summary>FNV-1a 32-bit id of the full type name (see ReplicationProtocol).</summary>
    public uint WireTypeId { get; }

    public IReadOnlyList<SyncProperty> Properties { get; }

    public string DisplayName => ComponentType.Name;

    public ComponentSchema(Type componentType, IReadOnlyList<SyncProperty> properties)
    {
        ComponentType = componentType;
        Properties = properties;
        WireTypeId = ReplicationProtocol.ComputeComponentWireTypeId(componentType.FullName!);
    }
}

/// <summary>
/// Builds and caches replication schemas — the reflection pass of the
/// replication layer, run once per component type (at startup, or on the first
/// encounter of a late-loaded type), never per frame. Types are indexed once
/// via <see cref="BuildTypeIndex"/> so both schema lookup by plain type name
/// (NetworkComponent.SyncedComponentTypeNames) and by wire id (the receiving
/// side) work without a prior live instance on this peer.
/// </summary>
/// <remarks>
/// The member scan mirrors the discipline of
/// <c>ComponentSerializer.ShouldIgnore</c> / <c>ExportValue</c>
/// (Engine/Serialization/ComponentSerializer.cs): only public instance members
/// that pass the ignore check and the supported-type whitelist are replicated;
/// anything else is skipped with a one-time warning rather than throwing.
/// </remarks>
public sealed class ReplicationSchemaRegistry
{
    private readonly Dictionary<Type, ComponentSchema?> _schemasByType = new();
    private readonly Dictionary<string, Type> _typesByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, Type> _typesByWireId = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private bool _typeIndexBuilt;

    /// <summary>One-time diagnostics for skipped <c>[Sync]</c> properties and unknown type names.</summary>
    public event Action<string>? WarningRaised;

    /// <summary>
    /// Scans every loaded assembly once for concrete <see cref="GameComponent"/>
    /// subclasses and indexes them by plain and full type name and by wire id,
    /// so the receiving side can resolve a wire id it has never seen live.
    /// Idempotent; call once at startup.
    /// </summary>
    public void BuildTypeIndex()
    {
        if(_typeIndexBuilt)
            return;
        _typeIndexBuilt = true;

        foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if(assembly.IsDynamic)
                continue;

            Type[] types;
            try
            {
                types = assembly.GetExportedTypes();
            }
            catch
            {
                // Assemblies with unloadable dependencies are simply not
                // indexed; any component from them fails to resolve with a
                // warning later instead of crashing the index build.
                continue;
            }

            foreach(var type in types)
            {
                if(!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition)
                    continue;
                if(!typeof(GameComponent).IsAssignableFrom(type))
                    continue;

                RegisterType(type);
            }
        }
    }

    /// <summary>Indexes one known component type by name and wire id (used by <see cref="BuildTypeIndex"/> and by late registrations).</summary>
    public void RegisterType(Type componentType)
    {
        if(componentType.FullName == null)
            return;

        if(!_typesByName.ContainsKey(componentType.Name))
            _typesByName[componentType.Name] = componentType;
        _typesByName.TryAdd(componentType.FullName, componentType);

        uint wireId = ReplicationProtocol.ComputeComponentWireTypeId(componentType.FullName);
        _typesByWireId.TryAdd(wireId, componentType);
    }

    /// <summary>
    /// Returns the cached schema for <paramref name="componentType"/>, building
    /// it on first request. Returns null if the type carries no replicable
    /// <c>[Sync]</c> property at all.
    /// </summary>
    public ComponentSchema? GetOrBuild(Type componentType)
    {
        if(_schemasByType.TryGetValue(componentType, out var cached))
            return cached;

        var schema = BuildSchema(componentType);
        _schemasByType[componentType] = schema;
        return schema;
    }

    /// <summary>
    /// Resolves a component type by plain or full type name (case-insensitive,
    /// matching how NetworkComponent.SyncedComponentTypeNames stores names as
    /// plain strings for the editor) and returns its schema.
    /// </summary>
    public ComponentSchema? ResolveByName(string typeName)
    {
        if(!_typeIndexBuilt)
            BuildTypeIndex();

        if(!_typesByName.TryGetValue(typeName, out var type))
        {
            WarnOnce($"[Sync] component type '{typeName}' was not found in any loaded assembly; it will not replicate.");
            return null;
        }

        var schema = GetOrBuild(type);
        if(schema == null)
            WarnOnce($"Component type '{typeName}' has no [Sync] properties; it will not replicate.");
        return schema;
    }

    /// <summary>Resolves a component type from its wire id (receiving side).</summary>
    public bool TryGetSchemaByWireId(uint wireTypeId, out ComponentSchema? schema)
    {
        if(!_typeIndexBuilt)
            BuildTypeIndex();

        schema = null;
        if(!_typesByWireId.TryGetValue(wireTypeId, out var type))
            return false;

        schema = GetOrBuild(type);
        return schema != null;
    }

    private ComponentSchema? BuildSchema(Type componentType)
    {
        var properties = new List<SyncProperty>();

        foreach(var prop in componentType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if(!prop.CanRead || !prop.CanWrite)
                continue;
            if(prop.GetIndexParameters().Length > 0)
                continue;

            var sync = prop.GetCustomAttribute<SyncAttribute>(inherit: true);
            if(sync == null)
                continue;

            // Same ignore discipline as ComponentSerializer.ShouldIgnore
            // (Engine/Serialization/ComponentSerializer.cs:28-46): the
            // attribute type is internal to Engine.Core, so only the
            // name-string fallback is used here.
            if(IsIgnored(prop))
                continue;

            if(!TryMapWireType(prop.PropertyType, out var wireType))
            {
                WarnOnce($"[Sync] property '{componentType.Name}.{prop.Name}' has unsupported type " +
                         $"'{prop.PropertyType.Name}' and will not replicate.");
                continue;
            }

            properties.Add(new SyncProperty
            {
                Property = prop,
                WireType = wireType,
                Getter = CompileGetter(componentType, prop),
                Setter = CompileSetter(componentType, prop),
                OwnerWritable = sync.OwnerWritable,
                Interpolate = sync.Interpolate,
            });
        }

        if(properties.Count == 0)
            return null;

        return new ComponentSchema(componentType, properties);
    }

    private static bool IsIgnored(PropertyInfo prop)
    {
        foreach(var attr in prop.GetCustomAttributes(inherit: true))
        {
            if(attr.GetType().Name == "IgnoreAttribute")
                return true;
        }
        return false;
    }

    /// <summary>
    /// Maps a supported wire value type (the same whitelist for <c>[Sync]</c>
    /// properties and RPC arguments) onto its encoding. Shared by the RPC layer.
    /// </summary>
    public static bool TryMapWireType(Type propertyType, out SyncPropertyWireType wireType)
    {
        if(propertyType == typeof(bool)) { wireType = SyncPropertyWireType.Bool; return true; }
        if(propertyType == typeof(byte)) { wireType = SyncPropertyWireType.Byte; return true; }
        if(propertyType == typeof(int)) { wireType = SyncPropertyWireType.Int32; return true; }
        if(propertyType == typeof(float)) { wireType = SyncPropertyWireType.Float32; return true; }
        if(propertyType == typeof(double)) { wireType = SyncPropertyWireType.Float64; return true; }
        if(propertyType == typeof(string)) { wireType = SyncPropertyWireType.String; return true; }
        if(propertyType == typeof(Vector2)) { wireType = SyncPropertyWireType.Vector2; return true; }
        if(propertyType == typeof(Vector3)) { wireType = SyncPropertyWireType.Vector3; return true; }
        if(propertyType == typeof(Vector4)) { wireType = SyncPropertyWireType.Vector4; return true; }
        if(propertyType == typeof(Color)) { wireType = SyncPropertyWireType.ColorRgba; return true; }

        wireType = default;
        return false;
    }

    private static Func<object, object?> CompileGetter(Type ownerType, PropertyInfo prop)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var value = Expression.Property(Expression.Convert(instance, ownerType), prop);
        var boxed = Expression.Convert(value, typeof(object));
        return Expression.Lambda<Func<object, object?>>(boxed, instance).Compile();
    }

    private static Action<object, object?> CompileSetter(Type ownerType, PropertyInfo prop)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var value = Expression.Parameter(typeof(object), "value");
        var setMethod = prop.GetSetMethod(nonPublic: false);
        if(setMethod == null)
            throw new InvalidOperationException($"Property '{ownerType.Name}.{prop.Name}' is not writable.");
        var call = Expression.Call(
            Expression.Convert(instance, ownerType),
            setMethod,
            Expression.Convert(value, prop.PropertyType));
        return Expression.Lambda<Action<object, object?>>(call, instance, value).Compile();
    }

    private void WarnOnce(string message)
    {
        if(!_warned.Add(message))
            return;
        WarningRaised?.Invoke(message);
    }
}
