using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Consistency guard over the BF30 built-in-system exclusion list
/// (<c>BuiltInSystemTypes</c>, Engine/Serialization/SceneSerializer.cs) against
/// the framework-owned systems SystemsManager's constructor recreates on load.
///
/// Source-scan (not reflection) by design, matching the
/// SerializationSourceScanTests style: the two facts compared both live in
/// source text (a HashSet initializer and a constructor body), and a
/// reflection check would have to construct a SystemsManager — instantiating
/// ~20 gameplay systems and binding SessionGlobals.Current — just to read
/// which systems its constructor creates.
///
/// The invariant, adapted to what is actually true in source: the 11 excluded
/// types are all constructed in SystemsManager's constructor and are never
/// serialized (they are recreated on load). Nine other constructor-created
/// systems (PlayerControllerSystem, CharacterControllerSystem, AnimTreeSystem,
/// LightingSystem, TileMapColliderSystem, KinematicPathfindingSystem,
/// PhysicsPathfindingSystem, TimelineSystem, GraphSystem) are deliberately NOT
/// excluded and ARE serialized into scene files; they stay single-instance on
/// load only because SceneSerializer's "Reconstruct Custom Systems" loop skips
/// any serialized type the constructor already created
/// (<c>GetSystem(systemType) != null</c>). So the guarded directions are:
///  1. every type in <c>BuiltInSystemTypes</c> must still be constructed in
///     SystemsManager's constructor — an excluded type the constructor no
///     longer creates would be dropped on save AND never recreated on load
///     (silent round-trip data loss);
///  2. every constructor-created type NOT in the list is serialized and
///     depends on that load-path skip; if the skip disappears while such
///     types exist, loading a saved scene would double-create them.
/// A new constructor-created system forgotten in the exclusion list fails
/// direction 2 with the type named; a removed/renamed constructor system left
/// in the list fails direction 1 with the type named.
/// </summary>
public class SystemsManagerExclusionGuardTests
{
    [Fact]
    public void EveryExcludedBuiltInSystemIsConstructedInSystemsManagerConstructor()
    {
        var constructed = ExtractConstructorCreatedSystemTypes(ReadSystemsManagerSource());
        var excluded = ExtractExcludedSystemTypes(ReadSceneSerializerSource());

        var missing = excluded
            .Where(type => !constructed.Contains(type))
            .OrderBy(type => type, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            $"Built-in system exclusion list contains types SystemsManager's constructor no longer creates; " +
            $"they would be skipped on save AND never recreated on load (silent round-trip data loss): " +
            $"{string.Join(", ", missing)}");
    }

    [Fact]
    public void ConstructorCreatedSystemsOutsideExclusionListKeepTheirLoadPathSkip()
    {
        var constructed = ExtractConstructorCreatedSystemTypes(ReadSystemsManagerSource());
        var excluded = ExtractExcludedSystemTypes(ReadSceneSerializerSource());

        var serialized = constructed
            .Where(type => !excluded.Contains(type))
            .OrderBy(type => type, StringComparer.Ordinal)
            .ToList();

        if(serialized.Count == 0)
        {
            // Vacuous: everything the constructor creates is excluded, so no
            // serialized entry can double-create a framework-owned system.
            return;
        }

        string sceneSerializerSource = ReadSceneSerializerSource();
        Assert.True(sceneSerializerSource.Contains("GetSystem(systemType) != null"),
            $"Constructor-created systems not in the exclusion list ({string.Join(", ", serialized)}) are serialized " +
            $"into scene files; the load-path skip (GetSystem(systemType) != null) in SceneSerializer's " +
            $"'Reconstruct Custom Systems' loop that keeps them from being double-created is missing.");
    }

    /// <summary>
    /// System types constructed in SystemsManager's constructor, taken from
    /// the constructor's body only (bounded by its signature and the first
    /// 8-space closing brace after it, which the if-blocks at 12-space indent
    /// never produce earlier).
    /// </summary>
    private static HashSet<string> ExtractConstructorCreatedSystemTypes(string source)
    {
        int start = source.IndexOf("public SystemsManager(", StringComparison.Ordinal);
        Assert.True(start >= 0,
            "SystemsManager constructor signature not found; the file layout may have changed.");

        int end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
        Assert.True(end > start,
            "SystemsManager constructor body end not found; the file layout may have changed.");

        string body = source.Substring(start, end - start);
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach(Match match in Regex.Matches(body, @"new\s+(\w+System)\s*\("))
        {
            types.Add(match.Groups[1].Value);
        }

        return types;
    }

    /// <summary>Types in SceneSerializer's BuiltInSystemTypes HashSet initializer.</summary>
    private static HashSet<string> ExtractExcludedSystemTypes(string source)
    {
        int start = source.IndexOf("BuiltInSystemTypes = new()", StringComparison.Ordinal);
        Assert.True(start >= 0,
            "BuiltInSystemTypes initializer not found in SceneSerializer.cs; the file layout may have changed.");

        int end = source.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start,
            "BuiltInSystemTypes initializer end not found in SceneSerializer.cs; the file layout may have changed.");

        string block = source.Substring(start, end - start);
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach(Match match in Regex.Matches(block, @"typeof\((\w+)\)"))
        {
            types.Add(match.Groups[1].Value);
        }

        return types;
    }

    private static string ReadSystemsManagerSource()
    {
        return File.ReadAllText(FindEngineSourceFile(
            "ECS", "Managers", "SystemsManager.cs"));
    }

    private static string ReadSceneSerializerSource()
    {
        return File.ReadAllText(FindEngineSourceFile(
            "Serialization", "SceneSerializer.cs"));
    }

    /// <summary>
    /// Walks up from the test assembly's output directory until the given
    /// path under the repo's Engine/ folder is found (the repo root).
    /// </summary>
    private static string FindEngineSourceFile(params string[] segments)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null)
        {
            string candidate = Path.Combine(new[] { dir.FullName, "Engine" }.Concat(segments).ToArray());
            if(File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate Engine/{string.Join("/", segments)} above {AppContext.BaseDirectory}; the repo layout may have changed.");
    }
}
