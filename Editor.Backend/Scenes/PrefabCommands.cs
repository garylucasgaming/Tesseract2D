using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers the hierarchy prefab actions: list project prefabs, export the
/// selected subtree ("Make Prefab"), and instantiate a prefab file into the
/// active scene ("Load Prefab"). Export links the live root with an inert
/// <see cref="PrefabInstanceComponent"/> and writes one <c>.prefab</c> file;
/// instantiate spawns fresh-GUID copies. Both mutate the live scene, so they
/// are editor-mode-only and the dispatcher marks the scene dirty. All results
/// are DTOs; engine objects never cross the boundary.
/// </summary>
public static class PrefabCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            CreateMetadata(
                "prefab.list",
                "List Prefabs",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "scene:read", "files:read" },
                mutatesScene: false),
            (_, _) => Serialize(List(session)));

        catalog.Register(
            CreateMetadata(
                "prefab.create",
                "Make Prefab",
                new[] { "entityId" },
                new[] { EditorEventTypes.SceneHierarchyChanged },
                new[] { "scene:write", "files:write" },
                mutatesScene: true,
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<CreatePrefabRequest>(input);
                return Serialize(Create(session, request.EntityId!, request.Name));
            });

        catalog.Register(
            CreateMetadata(
                "prefab.instantiate",
                "Load Prefab",
                new[] { "path" },
                new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
                new[] { "scene:write" },
                mutatesScene: true,
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<InstantiatePrefabRequest>(input);
                return Serialize(Instantiate(session, request.Path!, request.ParentId));
            });
    }

    /// <summary>
    /// Scans the project's Prefabs assets folder for <c>.prefab</c> files and
    /// returns project-relative paths plus the stored name/prefab id when the
    /// file parses. An unreadable file is listed with an error instead of
    /// breaking the whole listing.
    /// </summary>
    private static PrefabListDto List(EditorSceneSession session)
    {
        var rootPath = session.RequireProjectRootPath();
        var prefabsRootPath = session.RequirePrefabsRootPath();
        var entries = new List<PrefabSummaryDto>();

        if (Directory.Exists(prefabsRootPath) && new DirectoryInfo(prefabsRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(prefabsRootPath, "*.prefab", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                {
                    continue;
                }

                entries.Add(ToSummary(rootPath, file));
            }
        }

        return new PrefabListDto(rootPath, entries);
    }

    /// <summary>
    /// Exports the entity's subtree to the Prefabs assets folder (name defaults
    /// to the entity's name; collisions get a numeric suffix) and links the live
    /// root, then returns the refreshed hierarchy.
    /// </summary>
    private static SceneHierarchyDto Create(EditorSceneSession session, string entityId, string? name)
    {
        if (string.IsNullOrWhiteSpace(entityId))
        {
            throw new ArgumentException("An entity id is required.", nameof(entityId));
        }

        var scene = session.RequireActiveScene();
        if (!session.TryGetEntity(entityId, out var entity) || entity is null)
        {
            throw new InvalidOperationException($"Unknown entity id '{entityId}'.");
        }

        var prefabName = SanitizePrefabName(string.IsNullOrWhiteSpace(name) ? entity.Name : name);
        var target = ResolveTargetFile(session, prefabName);

        PrefabRuntime.ExportPrefab(scene, entity, target.FullPath);
        return session.GetHierarchy();
    }

    /// <summary>
    /// Loads a project-relative <c>.prefab</c> path, spawns its subtree with
    /// fresh GUIDs, optionally parents the spawned root, selects the spawned
    /// root, and returns the refreshed hierarchy.
    /// </summary>
    private static SceneHierarchyDto Instantiate(EditorSceneSession session, string path, string? parentId)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A prefab path is required.", nameof(path));
        }

        var scene = session.RequireActiveScene();
        var fullPath = ResolvePrefabFile(session, path!);
        var root = PrefabRuntime.InstantiatePrefab(scene, fullPath, isRuntimeCreated: false);

        if (!string.IsNullOrWhiteSpace(parentId))
        {
            if (!session.TryGetEntity(parentId!, out var parent) || parent is null)
            {
                throw new InvalidOperationException($"Unknown entity id '{parentId}'.");
            }

            root.SetParent(parent);
        }

        session.SetSelection(root.Id.ToString("D"));
        return session.GetHierarchy();
    }

    private static PrefabSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var dto = PrefabSerializer.Load(file.FullName);
            return new PrefabSummaryDto(relativePath, dto.Name, dto.PrefabId, null);
        }
        catch (Exception exception)
        {
            return new PrefabSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                null,
                exception.Message);
        }
    }

    private static string SanitizePrefabName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".prefab".Length].Trim();
        }

        return cleaned.Length == 0 ? "Prefab" : cleaned;
    }

    private static (string FullPath, string RelativePath) ResolveTargetFile(
        EditorSceneSession session,
        string prefabName)
    {
        var rootPath = session.RequireProjectRootPath();
        var prefabsRootPath = session.RequirePrefabsRootPath();
        Directory.CreateDirectory(prefabsRootPath);

        var candidate = Path.Combine(prefabsRootPath, $"{prefabName}.prefab");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(prefabsRootPath, $"{prefabName} ({index}).prefab");
            index++;
        }

        return (candidate, Path.GetRelativePath(rootPath, candidate).Replace('\\', '/'));
    }

    /// <summary>
    /// Resolves a project-relative prefab path to an absolute file path. The
    /// result must stay inside the project root, must not be a reparse point,
    /// and must exist.
    /// </summary>
    private static string ResolvePrefabFile(EditorSceneSession session, string relativePath)
    {
        var rootPath = session.RequireProjectRootPath();
        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".prefab";
        }

        var root = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Prefab path '{relativePath}' resolves outside the project root.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Prefab path '{relativePath}' is a reparse point.");
        }

        if (!file.Exists)
        {
            throw new FileNotFoundException($"Prefab file not found: '{relativePath}'.", fullPath);
        }

        return fullPath;
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions,
        bool mutatesScene,
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: mutatesScene,
            RequiresEditorMode: requiresEditorMode);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class CreatePrefabRequest
    {
        public string? EntityId { get; set; }
        public string? Name { get; set; }
    }

    private sealed class InstantiatePrefabRequest
    {
        public string? Path { get; set; }
        public string? ParentId { get; set; }
    }
}

/// <summary>Result of <c>prefab.list</c>: one project's prefab summaries.</summary>
public sealed record PrefabListDto(string RootPath, IReadOnlyList<PrefabSummaryDto> Prefabs);

/// <summary>
/// One <c>.prefab</c> file found under the Prefabs assets folder.
/// <see cref="Name"/>/<see cref="PrefabId"/> come from the stored DTO; when the
/// file cannot be parsed, <see cref="Error"/> carries the reason and the name
/// falls back to the file stem.
/// </summary>
public sealed record PrefabSummaryDto(string Path, string Name, string? PrefabId, string? Error);
