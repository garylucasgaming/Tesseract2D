using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// One user rebinding: the action's authored bindings are replaced wholesale by
    /// this set when the profile is applied. Entries for actions the map does not
    /// know are ignored.
    /// </summary>
    public sealed class InputActionOverrideEntry
    {
        public string Name { get; set; } = string.Empty;
        public List<InputBinding> Bindings { get; set; } = new();
    }

    /// <summary>
    /// User rebind persistence profile: action name → replacement bindings. Written
    /// by runtime rebinding (arriving with the static <c>Input</c> façade) and applied
    /// over the loaded map on start so user rebinding survives restarts.
    /// </summary>
    public sealed class InputActionOverridesProfile
    {
        public int Version { get; set; } = InputActionOverrides.FormatVersion;
        public List<InputActionOverrideEntry> Actions { get; set; } = new();
    }

    /// <summary>
    /// Loads, saves and applies the per-project user rebind profile stored at
    /// <c>Config/InputActionOverrides.yaml</c>. Format mirrors the action map's
    /// device-typed binding model; a missing file means "no overrides".
    /// </summary>
    public static class InputActionOverrides
    {
        public const int FormatVersion = 1;
        public const string DefaultFileName = "InputActionOverrides.yaml";

        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static string GetProfilePath(string projectRoot)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
                return DefaultFileName;

            return Path.Combine(projectRoot, "Config", DefaultFileName);
        }

        /// <summary>Loads the profile; a missing file returns an empty profile.</summary>
        public static InputActionOverridesProfile Load(string absoluteFilePath)
        {
            if(string.IsNullOrWhiteSpace(absoluteFilePath) || !File.Exists(absoluteFilePath))
                return new InputActionOverridesProfile();

            InputActionOverridesProfile? profile;
            using(var reader = File.OpenText(absoluteFilePath))
            {
                profile = Deserializer.Deserialize<InputActionOverridesProfile>(reader);
            }

            if(profile is null)
                return new InputActionOverridesProfile();

            if(profile.Version > FormatVersion)
            {
                throw new InvalidOperationException(
                    $"[InputActionOverrides] '{absoluteFilePath}' uses Version {profile.Version}; this build supports up to Version {FormatVersion}.");
            }

            return profile;
        }

        public static void Save(InputActionOverridesProfile profile, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(profile);
            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("An overrides profile path is required.", nameof(absoluteFilePath));

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if(!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, profile);
            }
        }

        /// <summary>
        /// Returns a map where every overridden action carries its replacement
        /// bindings (type, deadzone, invert and sensitivity are kept from the map);
        /// actions without an override pass through untouched.
        /// </summary>
        public static InputActionMap Apply(InputActionMap? map, InputActionOverridesProfile? profile)
        {
            if(map is null || profile is null || profile.Actions.Count == 0)
                return map!;

            var overridden = new Dictionary<string, InputActionOverrideEntry>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in profile.Actions)
            {
                if(entry is not null && !string.IsNullOrWhiteSpace(entry.Name))
                    overridden[entry.Name] = entry;
            }

            var actions = new List<InputActionBinding>();
            foreach(var action in map.Actions)
            {
                if(overridden.TryGetValue(action.Name, out var entry))
                {
                    actions.Add(action.WithBindings(entry.Bindings ?? new List<InputBinding>()));
                    continue;
                }

                actions.Add(action);
            }

            return new InputActionMap(actions);
        }
    }
}
