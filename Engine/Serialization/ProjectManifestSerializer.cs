using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Shared reader/writer for <c>Content/ProjectManifest.db</c>. Missing members
    /// keep their DTO defaults; stale versions warn and future versions throw.
    /// There is no migration hook in Alpha.
    /// </summary>
    public static class ProjectManifestSerializer
    {
        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly JsonSerializerOptions StrictReadOptions = new(ReadOptions)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        private static readonly JsonSerializerOptions WriteOptions = new()
        {
            WriteIndented = true
        };

        public static ProjectManifest Load(string path, bool strict = false)
        {
            if(string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A manifest path is required.", nameof(path));

            if(!File.Exists(path))
                throw new FileNotFoundException($"Project manifest not found: {path}", path);

            string json = File.ReadAllText(path);
            var manifest = JsonSerializer.Deserialize<ProjectManifest>(
                json,
                strict ? StrictReadOptions : ReadOptions);

            if(manifest == null)
                throw new InvalidOperationException($"[ProjectManifest] '{path}' did not contain a manifest object.");

            manifest.Normalize();
            SerializationVersion.Validate(manifest.Version, "ProjectManifest", path);
            return manifest;
        }

        public static void Save(string path, ProjectManifest manifest)
        {
            ArgumentNullException.ThrowIfNull(manifest);

            if(string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A manifest path is required.", nameof(path));

            var directory = Path.GetDirectoryName(path);
            if(!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            // BF41: pin the save-path stamp to the manifest's own format
            // constant (the same value the DTO default uses) so a future
            // SerializationVersion.Current bump cannot silently re-version
            // newly created manifests before the format actually changes.
            manifest.Version = ProjectManifest.FormatVersion;
            manifest.Normalize();

            string json = JsonSerializer.Serialize(manifest, WriteOptions);
            File.WriteAllText(path, json);
        }
    }
}
