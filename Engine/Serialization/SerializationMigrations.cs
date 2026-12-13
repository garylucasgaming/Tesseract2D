using System;
using System.Collections.Concurrent;
using Engine.Core.Utilities;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Load-side version-migration hook. Per-file DTOs pin their own format
    /// version (BF36), so a file missing its Version member deserializes as
    /// that format's oldest supported version. Serializers call
    /// <see cref="Apply"/> on their load path right where
    /// <see cref="SerializationVersion.Validate"/> runs, transforming an older
    /// file's DTO up to the current shape before it is converted to runtime
    /// objects. A file already at its format's current version runs zero
    /// migrations; versions ahead of this build still fail loudly through
    /// <see cref="SerializationVersion.Validate"/>. A stale version with no
    /// registered migration is returned unchanged, preserving the existing
    /// warn-and-load behavior.
    /// Migrations are registered per format, keyed by source version, and may
    /// be chained (v1 → v2 → v3 runs both steps). A migration may return a
    /// different DTO type than it receives, as long as the next step in the
    /// chain (or the serializer's conversion) accepts it. Save paths are
    /// untouched: they keep stamping the pinned per-format constant, so
    /// current-version files round-trip exactly as before.
    /// </summary>
    public static class SerializationMigrations
    {
        private sealed record Migration(int FromVersion, int ToVersion, Func<object, object> Step);

        private static readonly ConcurrentDictionary<(string Format, int FromVersion), Migration> Migrations = new();

        /// <summary>
        /// Registers one migration step for <paramref name="format"/>, moving a
        /// DTO from <paramref name="fromVersion"/> to
        /// <paramref name="toVersion"/>. The target version must be the
        /// format's own pinned constant — never
        /// <c>SerializationVersion.Current</c>, which is a loadability ceiling,
        /// not a format version (guarded by SerializationSourceScanTests).
        /// </summary>
        public static void Register<TFrom, TTo>(string format, int fromVersion, int toVersion, Func<TFrom, TTo> step)
            where TFrom : class
            where TTo : class
        {
            ArgumentNullException.ThrowIfNull(format);
            ArgumentNullException.ThrowIfNull(step);

            if(fromVersion < 1)
            {
                throw new ArgumentException(
                    $"[{nameof(SerializationMigrations)}] '{format}' migration source version must be positive.",
                    nameof(fromVersion));
            }

            if(toVersion <= fromVersion)
            {
                throw new ArgumentException(
                    $"[{nameof(SerializationMigrations)}] '{format}' migration must advance the version ({fromVersion} -> {toVersion}).",
                    nameof(toVersion));
            }

            if(!Migrations.TryAdd((format, fromVersion), new Migration(fromVersion, toVersion, dto => step((TFrom)dto)!)))
            {
                throw new InvalidOperationException(
                    $"[{nameof(SerializationMigrations)}] '{format}' already has a migration from Version {fromVersion}.");
            }
        }

        /// <summary>
        /// Runs the registered migration chain for <paramref name="format"/> on
        /// a DTO whose file declared <paramref name="version"/>, stopping at
        /// <paramref name="targetVersion"/> (the format's pinned current
        /// version). Returns the (possibly different-typed) DTO and the
        /// version it now represents. Versions at or above the target are
        /// returned untouched; a gap in the chain leaves the DTO unchanged so
        /// the caller's existing stale-version handling applies.
        /// </summary>
        public static (object Dto, int Version) Apply(string format, object dto, int version, int targetVersion, string filePath)
        {
            ArgumentNullException.ThrowIfNull(format);
            ArgumentNullException.ThrowIfNull(dto);

            if(version >= targetVersion)
            {
                return (dto, version);
            }

            while(version < targetVersion)
            {
                if(!Migrations.TryGetValue((format, version), out var migration))
                {
                    // Unregistered gap: the file is older than the current
                    // format but no migration covers the step. Return the DTO
                    // unchanged so the serializer's existing stale-version
                    // behavior (SerializationVersion.Validate warn-and-load)
                    // keeps deciding what happens.
                    return (dto, version);
                }

                dto = migration.Step(dto);
                version = migration.ToVersion;
                Log.Info($"[Serialization] {format} '{filePath}' migrated from Version {migration.FromVersion} to Version {migration.ToVersion}.");
            }

            return (dto, version);
        }
    }
}
