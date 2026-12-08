using System;
using System.Collections.Generic;
using System.Globalization;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Coercion helpers for data port values flowing between graph evaluators.
    /// Port values are <c>object?</c>; producers commonly emit <c>float</c>
    /// (e.g. <c>sample.number</c>) but any numeric or invariant-culture string
    /// is accepted. Reads are pure and culture-invariant so evaluation stays
    /// deterministic by construction.
    /// </summary>
    internal static class NodePortValues
    {
        /// <summary>Reads a data input as float, or <paramref name="fallback"/> when unconnected or unconvertible.</summary>
        public static float AsFloat(IReadOnlyDictionary<string, object?> inputs, string portId, float fallback)
            => TryGetFloat(inputs, portId, out var value) ? value : fallback;

        /// <summary>Reads an optional data input as float, or null when unconnected or unconvertible.</summary>
        public static float? AsFloatOrNull(IReadOnlyDictionary<string, object?> inputs, string portId)
            => TryGetFloat(inputs, portId, out var value) ? value : null;

        private static bool TryGetFloat(IReadOnlyDictionary<string, object?> inputs, string portId, out float value)
        {
            value = 0f;
            if (!inputs.TryGetValue(portId, out var raw) || raw is null)
                return false;

            switch (raw)
            {
                case float f:
                    value = f;
                    return true;
                case double d:
                    value = (float)d;
                    return true;
                case decimal m:
                    value = (float)m;
                    return true;
                case int i:
                    value = i;
                    return true;
                case long l:
                    value = l;
                    return true;
                case short s:
                    value = s;
                    return true;
                case byte b:
                    value = b;
                    return true;
                case string text when float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                    value = parsed;
                    return true;
                case IConvertible convertible:
                    try
                    {
                        value = convertible.ToSingle(CultureInfo.InvariantCulture);
                        return true;
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                default:
                    return false;
            }
        }
    }
}
