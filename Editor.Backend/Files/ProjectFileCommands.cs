using System.Diagnostics;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Engine.Core.Runtime;
using Engine.Core.Serialization;

namespace Editor.Backend.Files;

/// <summary>
/// Alpha bridge for the React Project tool. Every path is project-relative,
/// canonicalized from the session-owned root and checked before any write;
/// results are DTOs only. This class never touches .mgcb files and never runs a
/// content build — the author's dev-branch pipeline owns those steps.
/// </summary>
public sealed class ProjectFileCommands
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

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private const int MaxLinkHops = 40;

    private readonly EditorSceneSession _session;
    private readonly IRecycleBinDeleter _recycleBin;
    private readonly Func<string, string?> _resolveLinkTarget;
    private readonly Action<ProcessLaunchRequest> _launchProcess;

    /// <summary>
    /// <paramref name="resolveLinkTarget"/> is a test seam: null means "not a
    /// reparse point", a non-null value is the final link target. The default
    /// checks <see cref="FileAttributes.ReparsePoint"/> and uses
    /// <see cref="FileSystemInfo.ResolveLinkTarget"/>.
    /// <paramref name="launchProcess"/> is a test seam for shell open/reveal;
    /// the default starts a <see cref="Process"/> from the recorded request.
    /// </summary>
    public ProjectFileCommands(
        EditorSceneSession session,
        IRecycleBinDeleter recycleBin,
        Func<string, string?>? resolveLinkTarget = null,
        Action<ProcessLaunchRequest>? launchProcess = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _recycleBin = recycleBin ?? throw new ArgumentNullException(nameof(recycleBin));
        _resolveLinkTarget = resolveLinkTarget ?? ResolveLinkTargetDefault;
        _launchProcess = launchProcess ?? LaunchProcessDefault;
    }

    public void Register(CommandCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        catalog.Register(
            CreateMetadata(
                "files.list",
                "List Project Files",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "files:read"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(List(request.RelativePath));
            });

        catalog.Register(
            CreateMetadata(
                "files.createFolder",
                "Create Project Folder",
                new[] { "relativePath" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(CreateFolder(request.RelativePath));
            });

        catalog.Register(
            CreateMetadata(
                "files.createFile",
                "Create Project File",
                new[] { "relativePath" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(CreateFile(request.RelativePath, request.Contents));
            });

        catalog.Register(
            CreateMetadata(
                "files.delete",
                "Delete Project File",
                new[] { "relativePath" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(Delete(request.RelativePath));
            });

        catalog.Register(
            CreateMetadata(
                "files.rename",
                "Rename Project File",
                new[] { "relativePath", "newName" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(Rename(request.RelativePath, request.NewName));
            });

        catalog.Register(
            CreateMetadata(
                "files.open",
                "Open Project File",
                new[] { "relativePath" },
                Array.Empty<string>(),
                "files:read"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(Open(request.RelativePath));
            });

        catalog.Register(
            CreateMetadata(
                "files.reveal",
                "Reveal Project File",
                new[] { "relativePath" },
                Array.Empty<string>(),
                "files:read"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(Reveal(request.RelativePath));
            });

        catalog.Register(
            CreateMetadata(
                "files.createTemplate",
                "Create Project C# Template",
                new[] { "relativePath", "kind", "className" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(CreateTemplate(request.RelativePath, request.Kind, request.ClassName));
            });
    }

    public ProjectFileListDto List(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: true);
        if (!Directory.Exists(resolved.FullPath))
        {
            throw new DirectoryNotFoundException(
                $"Project directory '{resolved.RelativePath}' does not exist.");
        }

        var entries = new List<ProjectFileDto>();
        foreach (var directory in Directory.GetDirectories(resolved.FullPath)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            // A reparse point is a navigation escape, even if its target is currently
            // inside the root. List it nowhere so the UI cannot follow it.
            if (_resolveLinkTarget(directory) is not null) continue;
            entries.Add(ToDto(resolved.Root, directory, "folder"));
        }

        foreach (var file in Directory.GetFiles(resolved.FullPath)
                     .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            if (_resolveLinkTarget(file) is not null) continue;
            entries.Add(ToDto(resolved.Root, file, "file"));
        }

        return new ProjectFileListDto(resolved.RelativePath, entries);
    }

    public ProjectFileMutationDto CreateFolder(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        if (Directory.Exists(resolved.FullPath) || File.Exists(resolved.FullPath))
        {
            throw new InvalidOperationException(
                $"Project path '{resolved.RelativePath}' already exists.");
        }

        Directory.CreateDirectory(resolved.FullPath);
        return new ProjectFileMutationDto(
            resolved.RelativePath,
            "folder",
            Classify(resolved.Root, resolved.FullPath),
            $"Created folder '{resolved.RelativePath}' under the project root.");
    }

    public ProjectFileMutationDto CreateFile(string? relativePath, string? contents)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        if (Directory.Exists(resolved.FullPath) || File.Exists(resolved.FullPath))
        {
            throw new InvalidOperationException(
                $"Project path '{resolved.RelativePath}' already exists.");
        }

        var parent = Path.GetDirectoryName(resolved.FullPath);
        if (string.IsNullOrEmpty(parent) || !IsWithin(resolved.Root, parent))
        {
            throw new InvalidOperationException(
                $"Project path '{resolved.RelativePath}' resolves outside the project root.");
        }

        Directory.CreateDirectory(parent);
        File.WriteAllText(resolved.FullPath, contents ?? string.Empty);
        return new ProjectFileMutationDto(
            resolved.RelativePath,
            "file",
            Classify(resolved.Root, resolved.FullPath),
            $"Created file '{resolved.RelativePath}' under the project root.");
    }

    public ProjectFileMutationDto Delete(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        var isDirectory = Directory.Exists(resolved.FullPath);
        var isFile = File.Exists(resolved.FullPath);
        if (!isDirectory && !isFile)
        {
            throw new FileNotFoundException(
                $"Project path '{resolved.RelativePath}' does not exist.",
                resolved.FullPath);
        }

        // No permanent-delete fallback: if the abstraction fails, the command fails.
        if (isDirectory)
        {
            _recycleBin.DeleteDirectory(resolved.FullPath);
        }
        else
        {
            _recycleBin.DeleteFile(resolved.FullPath);
        }

        return new ProjectFileMutationDto(
            resolved.RelativePath,
            isDirectory ? "folder" : "file",
            Classify(resolved.Root, resolved.FullPath),
            $"Sent '{resolved.RelativePath}' to the recycle bin abstraction.");
    }

    public ProjectFileMutationDto Rename(string? relativePath, string? newName)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        RejectReparsePoint(resolved.FullPath, resolved.RelativePath);

        var isDirectory = Directory.Exists(resolved.FullPath);
        var isFile = File.Exists(resolved.FullPath);
        if (!isDirectory && !isFile)
        {
            throw new FileNotFoundException(
                $"Project path '{resolved.RelativePath}' does not exist.",
                resolved.FullPath);
        }

        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new ArgumentException("A new file or folder name is required.", nameof(newName));
        }

        var name = newName.Trim();
        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\'))
        {
            throw new ArgumentException(
                $"New name '{newName}' is not a valid single file or folder name.",
                nameof(newName));
        }

        // Mirror the frozen WinForms explorer: a file keeps its extension when the
        // user typed only a stem; a folder name is used verbatim.
        if (isFile && string.IsNullOrEmpty(Path.GetExtension(name)))
        {
            name += Path.GetExtension(resolved.FullPath);
        }

        var parentRelative = Path.GetDirectoryName(resolved.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var targetRelative = string.IsNullOrEmpty(parentRelative)
            ? name
            : string.Join('/', parentRelative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
                .Append(name));
        var target = Resolve(targetRelative, allowRoot: false);
        RejectReparsePoint(target.FullPath, target.RelativePath);

        if (string.Equals(target.FullPath, resolved.FullPath, PathComparison) ||
            File.Exists(target.FullPath) || Directory.Exists(target.FullPath))
        {
            throw new InvalidOperationException(
                $"Project path '{target.RelativePath}' already exists.");
        }

        if (isDirectory)
        {
            Directory.Move(resolved.FullPath, target.FullPath);
        }
        else
        {
            File.Move(resolved.FullPath, target.FullPath);
        }

        return new ProjectFileMutationDto(
            target.RelativePath,
            isDirectory ? "folder" : "file",
            Classify(resolved.Root, target.FullPath),
            $"Renamed '{resolved.RelativePath}' to '{target.RelativePath}'.");
    }

    public ProjectFileMutationDto Open(string? relativePath)
    {
        var resolved = ResolveForShell(relativePath);
        if (!File.Exists(resolved.FullPath))
        {
            throw new FileNotFoundException(
                $"Project file '{resolved.RelativePath}' does not exist.",
                resolved.FullPath);
        }

        _launchProcess(new ProcessLaunchRequest(resolved.FullPath, string.Empty, UseShellExecute: true));
        return new ProjectFileMutationDto(
            resolved.RelativePath,
            "file",
            Classify(resolved.Root, resolved.FullPath),
            $"Opened '{resolved.RelativePath}' with the operating system shell.");
    }

    public ProjectFileMutationDto Reveal(string? relativePath)
    {
        var resolved = ResolveForShell(relativePath);
        var isDirectory = Directory.Exists(resolved.FullPath);
        if (!isDirectory && !File.Exists(resolved.FullPath))
        {
            throw new FileNotFoundException(
                $"Project path '{resolved.RelativePath}' does not exist.",
                resolved.FullPath);
        }

        var arguments = isDirectory
            ? $"\"{resolved.FullPath}\""
            : $"/select,\"{resolved.FullPath}\"";
        _launchProcess(new ProcessLaunchRequest("explorer.exe", arguments, UseShellExecute: false));
        return new ProjectFileMutationDto(
            resolved.RelativePath,
            isDirectory ? "folder" : "file",
            Classify(resolved.Root, resolved.FullPath),
            $"Revealed '{resolved.RelativePath}' in File Explorer.");
    }

    public ProjectFileMutationDto CreateTemplate(string? relativePath, string? kind, string? className)
    {
        var directory = Resolve(relativePath, allowRoot: true);
        if (!Directory.Exists(directory.FullPath))
        {
            throw new DirectoryNotFoundException(
                $"Project directory '{directory.RelativePath}' does not exist.");
        }

        RejectReparsePoint(directory.FullPath, directory.RelativePath);
        if (!FileTemplateService.IsKnownKind(kind))
        {
            throw new ArgumentException($"'{kind}' is not a supported template kind.", nameof(kind));
        }

        var name = FileTemplateService.ValidateClassName(className);
        var fileName = $"{name}.cs";
        var targetRelative = string.IsNullOrEmpty(directory.RelativePath)
            ? fileName
            : $"{directory.RelativePath}/{fileName}";
        var target = Resolve(targetRelative, allowRoot: false);
        RejectReparsePoint(target.FullPath, target.RelativePath);

        if (File.Exists(target.FullPath) || Directory.Exists(target.FullPath))
        {
            throw new InvalidOperationException(
                $"Project path '{target.RelativePath}' already exists.");
        }

        var parent = Path.GetDirectoryName(target.FullPath);
        if (string.IsNullOrEmpty(parent) || !IsWithin(target.Root, parent))
        {
            throw new InvalidOperationException(
                $"Project path '{target.RelativePath}' resolves outside the project root.");
        }

        File.WriteAllText(target.FullPath, FileTemplateService.Render(kind!, name));
        return new ProjectFileMutationDto(
            target.RelativePath,
            "file",
            Classify(target.Root, target.FullPath),
            $"Created {kind} template '{target.RelativePath}' under the project root.");
    }

    private (string Root, string RelativePath, string FullPath) ResolveForShell(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        RejectReparsePoint(resolved.FullPath, resolved.RelativePath);
        return resolved;
    }

    private void RejectReparsePoint(string fullPath, string relativePath)
    {
        if (_resolveLinkTarget(fullPath) is not null)
        {
            throw new InvalidOperationException(
                $"Project path '{relativePath}' is a reparse point and cannot be used by this command.");
        }
    }

    private static void LaunchProcessDefault(ProcessLaunchRequest request)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            Arguments = request.Arguments,
            UseShellExecute = request.UseShellExecute,
        };
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Unable to launch '{request.FileName}'.");
    }

    private ProjectFileDto ToDto(string root, string fullPath, string kind)
    {
        var relative = ToRelativePath(root, fullPath);
        return new ProjectFileDto(
            relative,
            Path.GetFileName(fullPath),
            kind,
            Classify(root, fullPath));
    }

    private (string Root, string RelativePath, string FullPath) Resolve(
        string? relativePath,
        bool allowRoot)
    {
        var root = CanonicalizeRoot(_session.RequireProjectRootPath());
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            if (allowRoot)
            {
                return (root, string.Empty, root);
            }

            throw new ArgumentException(
                "A project-relative path is required for this command.",
                nameof(relativePath));
        }

        if (Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException(
                $"Path '{relativePath}' must be project-relative; rooted paths are not allowed.",
                nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            if (allowRoot)
            {
                return (root, string.Empty, root);
            }

            throw new ArgumentException(
                "A project-relative path is required for this command.",
                nameof(relativePath));
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        foreach (var segment in segments)
        {
            if (segment == ".." || segment == ".")
            {
                throw new InvalidOperationException(
                    $"Path '{relativePath}' resolves outside the project root; '.' and '..' segments are not allowed.");
            }

            if (segment.IndexOfAny(invalidChars) >= 0)
            {
                throw new ArgumentException(
                    $"Path '{relativePath}' contains invalid file-name characters.",
                    nameof(relativePath));
            }
        }

        var relative = string.Join('/', segments);
        var textualPath = Path.GetFullPath(Path.Combine(
            root,
            string.Join(Path.DirectorySeparatorChar, segments)));

        // Textual containment is not enough: an existing junction/symlink inside
        // the root can redirect a write or delete to a path outside it.
        var fullPath = CanonicalizeTarget(root, textualPath, relativePath);
        if (!IsWithin(root, fullPath))
        {
            throw new InvalidOperationException(
                $"Path '{relativePath}' resolves outside the project root '{root}'.");
        }

        return (root, relative, fullPath);
    }

    private string CanonicalizeRoot(string configuredRoot)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot));
        for (var hop = 0; hop < MaxLinkHops; hop++)
        {
            var target = _resolveLinkTarget(current);
            if (target is null) return current;

            var next = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            if (string.Equals(next, current, PathComparison)) return current;
            current = next;
        }

        throw new InvalidOperationException(
            $"Project root link chain is too deep or cyclic: '{configuredRoot}'.");
    }

    private string CanonicalizeTarget(string root, string textualPath, string originalPath)
    {
        var current = root;
        var segments = Path.GetRelativePath(root, textualPath)
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            var next = Path.Combine(current, segment);
            var target = _resolveLinkTarget(next);
            if (target is null)
            {
                current = next;
                continue;
            }

            var targetFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            if (!IsWithin(root, targetFull))
            {
                throw new InvalidOperationException(
                    $"Path '{originalPath}' resolves through a link target outside the project root '{root}'.");
            }

            current = targetFull;
        }

        var final = Path.GetFullPath(current);
        if (!IsWithin(root, final))
        {
            throw new InvalidOperationException(
                $"Path '{originalPath}' resolves outside the project root '{root}'.");
        }

        return final;
    }

    /// <summary>
    /// Default reparse-point resolver used by the bridge and available to test
    /// fixtures that combine real filesystem links with deterministic mappings.
    /// </summary>
    public static string? ResolveLinkTargetDefault(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if ((attributes & FileAttributes.ReparsePoint) == 0) return null;

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        var target = info.ResolveLinkTarget(returnFinalTarget: true);
        return target?.FullName
            ?? throw new IOException($"Unable to resolve reparse point '{path}'.");
    }

    private string Classify(string root, string fullPath)
    {
        var manifest = _session.RequireProjectManifest();
        var contentRoot = ProjectLayout.GetContentPath(root, manifest);
        var candidates = new[]
        {
            (Label: "Bin", Path: Path.Combine(contentRoot, "Bin")),
            (Label: "Bin", Path: ProjectPaths.GetGameplayOutputDirectory(root, manifest.ProjectName)),
            (Label: "Scenes", Path: ProjectLayout.GetScenesPath(root, manifest)),
            (Label: "Databases", Path: ProjectLayout.GetDatabasesPath(root, manifest)),
            (Label: "Scripts", Path: ProjectLayout.GetScriptsPath(root, manifest)),
            (Label: "Assets", Path: ProjectLayout.GetAssetsPath(root, manifest)),
            (Label: "Source", Path: ProjectPaths.GetGameplayProjectDirectory(root, manifest.ProjectName)),
            (Label: "Content", Path: contentRoot),
        };
        foreach (var candidate in candidates)
        {
            if (IsWithin(candidate.Path, fullPath))
            {
                return candidate.Label;
            }
        }

        var relative = ToRelativePath(root, fullPath);
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || (segments.Length == 1 && File.Exists(fullPath)))
        {
            return "Project";
        }

        if (segments.Any(segment => segment.Equals("bin", StringComparison.OrdinalIgnoreCase)))
        {
            return "Bin";
        }

        if (segments[0].Equals("Source", StringComparison.OrdinalIgnoreCase))
        {
            return "Source";
        }

        if (segments[0].Equals("Content", StringComparison.OrdinalIgnoreCase))
        {
            return "Content";
        }

        return "Other";
    }

    private static string ToRelativePath(string root, string fullPath)
        => Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static bool IsWithin(string root, string candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var candidateFull = Path.GetFullPath(candidate);
        var prefix = Path.EndsInDirectorySeparator(rootFull)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        return string.Equals(candidateFull, rootFull, PathComparison)
               || candidateFull.StartsWith(prefix, PathComparison);
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false);

    private static PathRequest Deserialize(JsonElement input)
        => input.Deserialize<PathRequest>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class PathRequest
    {
        public string? RelativePath { get; set; }

        public string? Contents { get; set; }

        public string? NewName { get; set; }

        public string? Kind { get; set; }

        public string? ClassName { get; set; }
    }
}
