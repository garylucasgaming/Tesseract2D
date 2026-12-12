using System;
using Engine.Core.Utilities;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Shared schema version handling for the YAML DTOs. Serializer DTO defaults pin
    /// their own format version (per-file FormatVersion constants), so a Version
    /// member missing from a file deserializes as that format's oldest supported
    /// version and stays loadable without a migration.
    /// </summary>
    public static class SerializationVersion
    {
        public const int Current = 1;

        public static void Validate(int version, string format, string filePath)
        {
            if(version > Current)
            {
                throw new SerializationVersionException(
                    $"[Serialization] {format} '{filePath}' uses Version {version}; this build supports up to Version {Current}.");
            }

            if(version < Current)
            {
                Log.Warning($"[Serialization] {format} '{filePath}' uses Version {version} (current is {Current}); loading with current rules.");
            }
        }
    }
}
