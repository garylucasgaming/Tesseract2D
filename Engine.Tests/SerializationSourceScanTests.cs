using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Source-text guards over <c>Engine/Serialization/*.cs</c> (not compiled types):
/// every versioned serializer must call <see cref="Engine.Core.Serialization.SerializationVersion.Validate"/>
/// on its load path, and no root DTO may initialize <c>Version</c> from
/// <c>SerializationVersion.Current</c> — defaults must reference a pinned
/// per-format constant (e.g. <c>GameplayInputActionMapSerializer.FormatVersion</c>),
/// so a future <c>Current</c> bump cannot silently re-version legacy files whose
/// Version member is missing.
/// </summary>
public class SerializationSourceScanTests
{
    /// <summary>
    /// Serializers expected to call SerializationVersion.Validate on their load
    /// path today. GameObjectSerializer validates per-entity DTOs (no root DTO
    /// default of its own); ProjectManifestSerializer's load path validates the
    /// manifest DTO defined in ProjectManifest.cs.
    /// </summary>
    private static readonly string[] SerializerFilesWithValidate =
    {
        "SceneSerializer.cs",
        "TileMapSerializer.cs",
        "DatabaseSerializer.cs",
        "PrefabSerializer.cs",
        "GraphSerializer.cs",
        "CurveSerializer.cs",
        "TimelineSerializer.cs",
        "AnimTreeSerializer.cs",
        "SpritesheetSerializer.cs",
        "TileRulesetSerializer.cs",
        "ProjectManifestSerializer.cs",
        "GameplayInputActionMapSerializer.cs",
        "GameObjectSerializer.cs",
        // BF42: the .noise load path re-asserts the graph format guard.
        "NoiseGraphSerializer.cs",
        // Phase 2 mixing: the project-level .mixer asset.
        "AudioMixerSerializer.cs",
        // Phase 4a chiptune: the .song asset.
        "SongSerializer.cs",
    };

    /// <summary>Matches a C# property initializer `public int Version { get; set; } = SerializationVersion.Current;`.</summary>
    private static readonly Regex CurrentVersionInitializer = new(
        @"public\s+int\s+Version\s*\{[^}]*\}\s*=\s*SerializationVersion\.Current\b",
        RegexOptions.Compiled);

    [Fact]
    public void EveryVersionedSerializerCallsSerializationVersionValidateOnLoadPath()
    {
        string serializationDir = FindSerializationDirectory();

        var missing = new List<string>();
        foreach(string fileName in SerializerFilesWithValidate)
        {
            string path = Path.Combine(serializationDir, fileName);
            Assert.True(File.Exists(path), $"Expected serializer source not found: {fileName}");
            if(!File.ReadAllText(path).Contains("SerializationVersion.Validate"))
            {
                missing.Add(fileName);
            }
        }

        Assert.True(missing.Count == 0,
            $"Serializer load paths missing a SerializationVersion.Validate call: {string.Join(", ", missing)}");
    }

    [Fact]
    public void NoRootDtoInitializesVersionFromSerializationVersionCurrent()
    {
        string serializationDir = FindSerializationDirectory();

        var offenders = new List<string>();
        foreach(string sourcePath in Directory.EnumerateFiles(serializationDir, "*.cs"))
        {
            string text = File.ReadAllText(sourcePath);
            if(text.Contains("public int Version") && CurrentVersionInitializer.IsMatch(text))
            {
                offenders.Add(Path.GetFileName(sourcePath));
            }
        }

        Assert.True(offenders.Count == 0,
            $"DTOs initializing Version from SerializationVersion.Current instead of a pinned per-format constant: {string.Join(", ", offenders)}");
    }

    /// <summary>Matches a save-path assignment `something.Version = SerializationVersion.Current;`.</summary>
    private static readonly Regex CurrentVersionAssignment = new(
        @"\.Version\s*=\s*SerializationVersion\.Current\b",
        RegexOptions.Compiled);

    [Fact]
    public void NoSerializerStampsVersionFromSerializationVersionCurrent()
    {
        // BF41: save paths must stamp the same pinned per-format constant the
        // DTO default uses, so newly created files cannot silently inherit a
        // SerializationVersion.Current bump ahead of an actual format change.
        string serializationDir = FindSerializationDirectory();

        var offenders = new List<string>();
        foreach(string sourcePath in Directory.EnumerateFiles(serializationDir, "*.cs"))
        {
            string text = File.ReadAllText(sourcePath);
            if(CurrentVersionAssignment.IsMatch(text))
            {
                offenders.Add(Path.GetFileName(sourcePath));
            }
        }

        Assert.True(offenders.Count == 0,
            $"Save paths stamping Version from SerializationVersion.Current instead of the pinned per-format constant: {string.Join(", ", offenders)}");
    }

    /// <summary>
    /// Matches a migration registration that passes
    /// <c>SerializationVersion.Current</c> as any version argument. Migration
    /// targets must be the format's own pinned per-format constant:
    /// <c>Current</c> is a loadability ceiling shared by every format, so
    /// targeting it would silently re-version a migration whenever any
    /// unrelated format bumps the global ceiling.
    /// </summary>
    private static readonly Regex MigrationRegisteringCurrentVersion = new(
        @"SerializationMigrations\.Register\s*\([^;]*?SerializationVersion\.Current\b",
        RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void NoMigrationRegistrationTargetsSerializationVersionCurrent()
    {
        string serializationDir = FindSerializationDirectory();

        var offenders = new List<string>();
        foreach(string sourcePath in Directory.EnumerateFiles(serializationDir, "*.cs"))
        {
            string text = File.ReadAllText(sourcePath);
            if(MigrationRegisteringCurrentVersion.IsMatch(text))
            {
                offenders.Add(Path.GetFileName(sourcePath));
            }
        }

        Assert.True(offenders.Count == 0,
            $"Migrations registered against SerializationVersion.Current instead of the pinned per-format constant: {string.Join(", ", offenders)}");
    }

    /// <summary>
    /// Walks up from the test assembly's output directory until a directory
    /// containing Engine/Serialization is found (the repo root).
    /// </summary>
    private static string FindSerializationDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "Engine", "Serialization");
            if(Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate Engine/Serialization above {AppContext.BaseDirectory}; the repo layout may have changed.");
    }
}
