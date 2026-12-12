using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Root DTO of a saved .gamestate file: the global state store (BF34),
    /// versioned separately from scene/manifest DTOs so game-state saves do not
    /// ride the scene schema version. Missing Version (legacy file) reads as
    /// the oldest supported format via the DTO default.
    /// </summary>
    public sealed class GlobalStateFileDto
    {
        public int Version { get; set; } = GlobalStateSerializer.FormatVersion;

        public List<GlobalStateEntryDto> Entries { get; set; } = new();
    }

    /// <summary>
    /// One key→value entry. <see cref="Type"/> is the TypedValue kind tag and
    /// <see cref="Value"/> is an invariant scalar, so "250" stays an int and a
    /// Long never collapses back to Int through untagged YAML parsing.
    /// </summary>
    public sealed class GlobalStateEntryDto
    {
        public string Key { get; set; } = string.Empty;

        public string Type { get; set; } = string.Empty;

        public string Value { get; set; } = string.Empty;
    }

    /// <summary>
    /// Saves/loads a <see cref="GlobalStateStore"/> as a versioned .gamestate
    /// YAML file (BF34): the global-manager save-state slice, not a scene or
    /// manifest DTO. A missing file means "fresh store", matching how the host
    /// creates the store before the first scene activates.
    /// </summary>
    public static class GlobalStateSerializer
    {
        /// <summary>Pinned .gamestate schema version; the DTO default references this, not SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;

        public const string DefaultFileName = "GameState.gamestate";

        /// <summary>Default save location: next to the project root.</summary>
        public static string GetDefaultPath(string projectRoot)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
                return DefaultFileName;

            return Path.Combine(projectRoot, DefaultFileName);
        }

        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        /// <summary>
        /// Writes the store's current keys (sorted for deterministic diffs).
        /// </summary>
        public static void Save(GlobalStateStore store, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(store);
            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A .gamestate file path is required.", nameof(absoluteFilePath));

            var dto = new GlobalStateFileDto();

            foreach(var key in SortedKeys(store))
            {
                var typed = store.Values[key];
                dto.Entries.Add(new GlobalStateEntryDto
                {
                    Key = key,
                    Type = typed.KindName,
                    Value = typed.SerializeScalar(),
                });
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if(!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[GlobalState] Saved {dto.Entries.Count} keys to {absoluteFilePath}");
        }

        /// <summary>
        /// Loads a .gamestate file into a new store. A missing file returns an
        /// empty store (fresh session); a Version above this build's pinned
        /// format throws; entries with unknown type tags throw instead of being
        /// silently dropped.
        /// </summary>
        public static GlobalStateStore Load(string absoluteFilePath)
        {
            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A .gamestate file path is required.", nameof(absoluteFilePath));

            if(!File.Exists(absoluteFilePath))
                return new GlobalStateStore();

            GlobalStateFileDto? dto;
            using(var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<GlobalStateFileDto>(reader);
            }

            if(dto is null)
                return new GlobalStateStore();

            // Missing Version deserializes as the DTO default = oldest supported format.
            SerializationVersion.Validate(dto.Version, "GameState", absoluteFilePath);

            var store = new GlobalStateStore();
            foreach(var entry in dto.Entries ?? new List<GlobalStateEntryDto>())
            {
                if(entry is null || string.IsNullOrWhiteSpace(entry.Key))
                    continue;

                store.SetRaw(
                    entry.Key,
                    TypedValue.ParseScalar(entry.Type, entry.Value, absoluteFilePath));
            }

            return store;
        }

        private static List<string> SortedKeys(GlobalStateStore store)
        {
            var keys = new List<string>(store.Keys);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }
    }
}
