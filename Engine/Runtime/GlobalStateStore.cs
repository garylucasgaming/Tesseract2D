using System;
using System.Collections.Generic;
using System.Globalization;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Which primitive a <see cref="TypedValue"/> carries. The Beta tier is the
    /// typed-primitives tier: tagged scalars only, no arbitrary-object tier.
    /// </summary>
    public enum TypedValueKind
    {
        String,
        Int,
        Long,
        Float,
        Bool,
        Guid
    }

    /// <summary>
    /// One tagged scalar of the global state store (BF34): a string, int, long,
    /// float, bool or Guid. Serializes as a tagged YAML scalar (see
    /// <c>GlobalStateSerializer</c>), reads back type-safe, and compares by
    /// kind and value so <c>Set</c> can suppress change events for unchanged
    /// writes.
    /// </summary>
    public readonly struct TypedValue : IEquatable<TypedValue>
    {
        public TypedValueKind Kind { get; }

        private readonly object? _boxed;

        private TypedValue(TypedValueKind kind, object? boxed)
        {
            Kind = kind;
            _boxed = boxed;
        }

        public static TypedValue From(string value) => new(TypedValueKind.String, value);
        public static TypedValue From(int value) => new(TypedValueKind.Int, value);
        public static TypedValue From(long value) => new(TypedValueKind.Long, value);
        public static TypedValue From(float value) => new(TypedValueKind.Float, value);
        public static TypedValue From(bool value) => new(TypedValueKind.Bool, value);
        public static TypedValue From(Guid value) => new(TypedValueKind.Guid, value);

        /// <summary>
        /// Boxes a supported runtime value. Null is rejected — clearing a key is
        /// <see cref="GlobalStateStore.Remove"/>, not a null write.
        /// </summary>
        internal static TypedValue FromValue<T>(T value, string paramName)
        {
            switch(value)
            {
                case null:
                    throw new ArgumentNullException(
                        paramName, "Global state values cannot be null; use Remove to clear a key.");

                case string s:
                    return From(s);

                case int i:
                    return From(i);

                case long l:
                    return From(l);

                case float f:
                    return From(f);

                case bool b:
                    return From(b);

                case Guid g:
                    return From(g);

                default:
                    throw new ArgumentException(
                        $"Global state values support string, int, long, float, bool and Guid; got {typeof(T).Name}.",
                        paramName);
            }
        }

        /// <summary>The untyped scalar; the kind tag says how to interpret it.</summary>
        internal object Boxed => _boxed!;

        public string AsString() => RequireKind(TypedValueKind.String) ? (string)_boxed! : default!;
        public int AsInt() => RequireKind(TypedValueKind.Int) ? (int)_boxed! : default;
        public long AsLong() => RequireKind(TypedValueKind.Long) ? (long)_boxed! : default;
        public float AsFloat() => RequireKind(TypedValueKind.Float) ? (float)_boxed! : default;
        public bool AsBool() => RequireKind(TypedValueKind.Bool) ? (bool)_boxed! : default;
        public Guid AsGuid() => RequireKind(TypedValueKind.Guid) ? (Guid)_boxed! : default;

        private bool RequireKind(TypedValueKind kind)
        {
            if(Kind != kind)
            {
                throw new InvalidOperationException(
                    $"TypedValue holds a {Kind}, not a {kind}.");
            }

            return true;
        }

        /// <summary>
        /// Tag name used by the .gamestate serializer (and accepted on load).
        /// </summary>
        public string KindName => Kind switch
        {
            TypedValueKind.String => "String",
            TypedValueKind.Int => "Int",
            TypedValueKind.Long => "Long",
            TypedValueKind.Float => "Float",
            TypedValueKind.Bool => "Bool",
            TypedValueKind.Guid => "Guid",
            _ => Kind.ToString()
        };

        /// <summary>Scalar rendering used by the .gamestate serializer.</summary>
        internal string SerializeScalar()
        {
            return Kind switch
            {
                TypedValueKind.Float => ((float)_boxed!).ToString("R", CultureInfo.InvariantCulture),
                TypedValueKind.Guid => ((Guid)_boxed!).ToString("D"),
                _ => _boxed?.ToString() ?? string.Empty
            };
        }

        /// <summary>
        /// Parses one tagged scalar back into a TypedValue. Unknown tags throw:
        /// a corrupt or future-format file must fail loudly, not silently drop
        /// entries.
        /// </summary>
        internal static TypedValue ParseScalar(string typeName, string scalar, string filePath)
        {
            switch(typeName)
            {
                case "String":
                    return From(scalar);

                case "Int":
                    return From(int.Parse(scalar, CultureInfo.InvariantCulture));

                case "Long":
                    return From(long.Parse(scalar, CultureInfo.InvariantCulture));

                case "Float":
                    return From(float.Parse(scalar, CultureInfo.InvariantCulture));

                case "Bool":
                    return From(bool.Parse(scalar));

                case "Guid":
                    return From(Guid.Parse(scalar));

                default:
                    throw new InvalidOperationException(
                        $"[GlobalState] '{filePath}' entry uses unknown type tag '{typeName}'.");
            }
        }

        public bool Equals(TypedValue other)
        {
            return Kind == other.Kind && Equals(_boxed, other._boxed);
        }

        public override bool Equals(object? obj)
        {
            return obj is TypedValue other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Kind, _boxed);
        }

        public override string ToString()
        {
            return $"{KindName}: {_boxed}";
        }
    }

    /// <summary>
    /// Game-owned key→value store above the scene layer (BF34). Scenes come and
    /// go; the store lives on the host-owned <see cref="GameRuntime"/>, so it
    /// survives every scene transition by construction. Scripts reach it
    /// through their injected <c>SessionGlobals.GlobalState</c> — no statics.
    /// <para>
    /// Unset-key semantics (deliberate): <see cref="Get{T}"/> on an unset key
    /// THROWS <see cref="KeyNotFoundException"/> — silent defaults are how
    /// state bugs hide. <see cref="TryGet{T}"/> returns false instead for the
    /// soft paths, and also returns false for a present key held under a
    /// different type (narrowing is not implicit; see the widening table on
    /// <see cref="TryGet{T}"/>).
    /// </para>
    /// <para>
    /// Change notifications: every mutation (<see cref="Set{T}"/> with a
    /// different value, <see cref="Remove"/>, <see cref="Clear"/>) raises
    /// <see cref="ValueChanged"/> and the per-key handlers from
    /// <see cref="Subscribe"/>. Writing an unchanged value fires nothing.
    /// </para>
    /// <para>
    /// Persistence: <c>GlobalStateSerializer</c> writes/reads this store as a
    /// versioned .gamestate YAML file. Not thread-safe, like the rest of the
    /// runtime.
    /// </para>
    /// </summary>
    public sealed class GlobalStateStore
    {
        private readonly Dictionary<string, TypedValue> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Action<string>>> _subscribers = new(StringComparer.Ordinal);

        /// <summary>Fires for every key whose value changed (or that was removed).</summary>
        public event Action<string>? ValueChanged;

        public int Count => _values.Count;

        public IEnumerable<string> Keys => _values.Keys;

        /// <summary>Snapshot view for serializers and inspectors.</summary>
        public IReadOnlyDictionary<string, TypedValue> Values => _values;

        /// <summary>
        /// Writes a typed value. Unchanged writes (same kind and value) are
        /// no-ops: no event, no dirty flag. Supported types are the
        /// TypedValue primitives: string, int, long, float, bool, Guid.
        /// </summary>
        public void Set<T>(string key, T value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);

            var typed = TypedValue.FromValue(value, nameof(value));

            if(_values.TryGetValue(key, out var existing) && existing.Equals(typed))
                return;

            _values[key] = typed;
            RaiseChanged(key);
        }

        /// <summary>
        /// Writes an already-typed value (serializer load path). Unchanged
        /// writes are no-ops like <see cref="Set{T}"/>.
        /// </summary>
        internal void SetRaw(string key, TypedValue typed)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);

            if(_values.TryGetValue(key, out var existing) && existing.Equals(typed))
                return;

            _values[key] = typed;
            RaiseChanged(key);
        }

        /// <summary>
        /// Reads a typed value. THROWS on an unset key (see the type summary —
        /// loud by design); throws <see cref="InvalidCastException"/> when the
        /// key exists but holds a type the caller did not ask for and cannot
        /// accept via widening. Use <see cref="TryGet{T}"/> for soft reads.
        /// </summary>
        public T Get<T>(string key)
        {
            if(!_values.ContainsKey(key))
            {
                throw new KeyNotFoundException(
                    $"[GlobalState] Key '{key}' is not set. Global state does not default missing keys; " +
                    "use TryGet for an optional read.");
            }

            if(!TryGet(key, out T value))
            {
                throw new InvalidCastException(
                    $"[GlobalState] Key '{key}' holds a {Values[key].Kind} value, which cannot be read as {typeof(T).Name}.");
            }

            return value;
        }

        /// <summary>
        /// Soft read: returns false when the key is unset OR when the stored
        /// type cannot be read as <typeparamref name="T"/>. Accepted target
        /// types beyond an exact kind match are the lossless widenings
        /// int→long and int/long→float.
        /// </summary>
        public bool TryGet<T>(string key, out T value)
        {
            value = default!;

            if(!_values.TryGetValue(key, out var typed))
                return false;

            if(!TryConvert(typed, typeof(T), out var converted))
                return false;

            value = (T)converted!;
            return true;
        }

        /// <summary>
        /// Removes a key. Returns false when it was not set; removal of an
        /// existing key raises the change events (subscribers see it as a
        /// change to "gone", via TryGet returning false).
        /// </summary>
        public bool Remove(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);

            if(!_values.Remove(key))
                return false;

            RaiseChanged(key);
            return true;
        }

        /// <summary>
        /// Clears every key, raising a change event per removed key.
        /// </summary>
        public void Clear()
        {
            if(_values.Count == 0)
                return;

            var removed = new List<string>(_values.Keys);
            _values.Clear();
            foreach(var key in removed)
                RaiseChanged(key);
        }

        /// <summary>
        /// Subscribes to changes of one key; the handler receives the key name.
        /// Returns an IDisposable that unsubscribes. Handlers may run reentrantly
        /// (a handler may Set the same or other keys) — the caller list is
        /// snapshotted before raising.
        /// </summary>
        public IDisposable Subscribe(string key, Action<string> handler)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(handler);

            if(!_subscribers.TryGetValue(key, out var list))
            {
                list = new List<Action<string>>();
                _subscribers[key] = list;
            }

            list.Add(handler);
            return new KeySubscription(this, key, handler);
        }

        private void Unsubscribe(string key, Action<string> handler)
        {
            if(!_subscribers.TryGetValue(key, out var list))
                return;

            list.Remove(handler);
            if(list.Count == 0)
                _subscribers.Remove(key);
        }

        private void RaiseChanged(string key)
        {
            // Snapshot: a handler may unsubscribe (or Set, re-raising) safely.
            if(_subscribers.TryGetValue(key, out var list) && list.Count > 0)
            {
                foreach(var handler in list.ToArray())
                    handler(key);
            }

            ValueChanged?.Invoke(key);
        }

        private static bool TryConvert(TypedValue typed, Type targetType, out object? converted)
        {
            converted = null;

            if(targetType == typeof(string) && typed.Kind == TypedValueKind.String)
            {
                converted = typed.Boxed;
                return true;
            }

            if(targetType == typeof(int) && typed.Kind == TypedValueKind.Int)
            {
                converted = typed.Boxed;
                return true;
            }

            if(targetType == typeof(long) && typed.Kind is TypedValueKind.Int or TypedValueKind.Long)
            {
                converted = typed.Kind == TypedValueKind.Int ? (long)(int)typed.Boxed : typed.Boxed;
                return true;
            }

            if(targetType == typeof(float) &&
               typed.Kind is TypedValueKind.Int or TypedValueKind.Long or TypedValueKind.Float)
            {
                converted = typed.Kind switch
                {
                    TypedValueKind.Int => (float)(int)typed.Boxed,
                    TypedValueKind.Long => (float)(long)typed.Boxed,
                    _ => typed.Boxed
                };
                return true;
            }

            if(targetType == typeof(bool) && typed.Kind == TypedValueKind.Bool)
            {
                converted = typed.Boxed;
                return true;
            }

            if(targetType == typeof(Guid) && typed.Kind == TypedValueKind.Guid)
            {
                converted = typed.Boxed;
                return true;
            }

            return false;
        }

        private sealed class KeySubscription : IDisposable
        {
            private GlobalStateStore? _store;
            private readonly string _key;
            private readonly Action<string> _handler;

            public KeySubscription(GlobalStateStore store, string key, Action<string> handler)
            {
                _store = store;
                _key = key;
                _handler = handler;
            }

            public void Dispose()
            {
                _store?.Unsubscribe(_key, _handler);
                _store = null;
            }
        }
    }
}
