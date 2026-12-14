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

    /// <summary>Alpha import size cap for one dropped file, decoded bytes.</summary>
    private const long MaxImportBytes = 64L * 1024 * 1024;

    /// <summary>Preview cap for text content and image data URLs.</summary>
    private const long MaxPreviewTextBytes = 256L * 1024;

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
                "files.import",
                "Import Project File",
                new[] { "relativePath", "contentBase64" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(Import(request.RelativePath, request.ContentBase64));
            });

        catalog.Register(
            CreateMetadata(
                "files.createScript",
                "Create Project Script",
                new[] { "relativePath", "kind", "className" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "files:write",
                properties: new
                {
                    kind = new
                    {
                        type = "string",
                        description = "Template kind; one of the ScriptTemplateKinds keys (case-insensitive).",
                        @enum = ScriptTemplateKinds.Keys.ToArray(),
                    },
                }),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(CreateScript(request.RelativePath, request.Kind, request.ClassName));
            });

        catalog.Register(
            CreateMetadata(
                "files.preview",
                "Preview Project File",
                new[] { "relativePath" },
                Array.Empty<string>(),
                "files:read"),
            (input, _) =>
            {
                var request = Deserialize(input);
                return Serialize(Preview(request.RelativePath));
            });

        catalog.Register(
            CreateMetadata(
                "project.openCode",
                "Open Code Project",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "project:read"),
            (input, _) => Serialize(OpenCodeProject()));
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

    /// <summary>
    /// Resolves a project-relative path with the full path-safety rules used by
    /// every project file mutation (no rooted paths, no '.'/'..' traversal, no
    /// invalid file-name characters, junction/symlink containment enforced).
    /// Exposed for scene-domain commands that create scene files outside the
    /// generic files.* surface without duplicating these rules.
    /// </summary>
    public (string Root, string RelativePath, string FullPath) ResolveProjectPath(string? relativePath)
        => Resolve(relativePath, allowRoot: false);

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

        try
        {
            _launchProcess(new ProcessLaunchRequest(resolved.FullPath, string.Empty, UseShellExecute: true));
            return new ProjectFileMutationDto(
                resolved.RelativePath,
                "file",
                Classify(resolved.Root, resolved.FullPath),
                $"Opened '{resolved.RelativePath}' with the operating system shell.");
        }
        catch (Exception ex)
        {
            // Files without a shell association (source code on machines without
            // an IDE handler) would otherwise surface a bare "command failed";
            // reveal the file in Explorer instead and say so honestly. The lead
            // sentence describes the fallback, not a guessed cause.
            var arguments = $"/select,\"{resolved.FullPath}\"";
            _launchProcess(new ProcessLaunchRequest("explorer.exe", arguments, UseShellExecute: false));
            return new ProjectFileMutationDto(
                resolved.RelativePath,
                "file",
                Classify(resolved.Root, resolved.FullPath),
                $"Could not open '{resolved.RelativePath}' with the operating system shell ({ex.Message}); "
                + "revealed it in File Explorer instead.");
        }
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

    /// <summary>
    /// Writes one imported asset file (base64 content from a browser file drop)
    /// under a project-relative path. A name collision auto-renames with a
    /// numeric suffix — the same rule the prefab/spritesheet flows use — and the
    /// mutation DTO returns the final path so the caller can select it.
    /// </summary>
    public ProjectFileMutationDto Import(string? relativePath, string? contentBase64)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        RejectReparsePoint(resolved.FullPath, resolved.RelativePath);

        if (contentBase64 is null)
        {
            throw new ArgumentException(
                "Imported file content is required as base64.", nameof(contentBase64));
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(contentBase64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException(
                "Imported file content is not valid base64.", exception);
        }

        if (bytes.Length > MaxImportBytes)
        {
            throw new ArgumentException(
                $"Imported file exceeds the {MaxImportBytes / (1024 * 1024)} MB Alpha import limit.",
                nameof(contentBase64));
        }

        var directory = Path.GetDirectoryName(resolved.FullPath);
        if (string.IsNullOrEmpty(directory) || !IsWithin(resolved.Root, directory))
        {
            throw new InvalidOperationException(
                $"Import path '{resolved.RelativePath}' resolves outside the project root.");
        }

        Directory.CreateDirectory(directory);
        var finalPath = UniqueTarget(resolved.FullPath);
        File.WriteAllBytes(finalPath, bytes);

        var finalRelative = ToRelativePath(resolved.Root, finalPath);
        return new ProjectFileMutationDto(
            finalRelative,
            "file",
            Classify(resolved.Root, finalPath),
            $"Imported '{finalRelative}' under the project root.");
    }

    private string UniqueTarget(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return fullPath;
        }

        var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var extension = Path.GetExtension(fullPath);
        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private (string Root, string RelativePath, string FullPath) ResolveForShell(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        RejectReparsePoint(resolved.FullPath, resolved.RelativePath);
        return resolved;
    }

    /// <summary>
    /// Opens the project's code in the system's associated IDE — the Unity
    /// "Open C# Project" equivalent (A28). Resolution order:
    /// <c>&lt;root&gt;/&lt;ProjectName&gt;.sln</c>, then any <c>*.sln</c> at the
    /// project root, then the gameplay csproj via
    /// <see cref="ProjectPaths.GetGameplayProjectPath"/>, then any
    /// <c>Source/**/*.csproj</c>. Shell-executes the resolved file, falling back
    /// to an Explorer reveal with an honest message when nothing is associated.
    /// </summary>
    public ProjectFileMutationDto OpenCodeProject()
    {
        var rootPath = _session.RequireProjectRootPath();
        var projectName = _session.RequireProjectName();
        var manifest = _session.RequireProjectManifest();
        var candidates = new List<string>
        {
            Path.Combine(rootPath, $"{manifest.ProjectName}.sln"),
            Path.Combine(rootPath, $"{projectName}.sln"),
            ProjectPaths.GetGameplayProjectPath(rootPath, projectName),
            Path.Combine(rootPath, "Source", $"{projectName}.Gameplay", $"{projectName}.Gameplay.csproj"),
        };

        // Suffix candidates: any solution/csproj on disk (first by path order).
        candidates.AddRange(Directory.EnumerateFiles(rootPath, "*.sln", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        var sourceRoot = Path.Combine(rootPath, "Source");
        if (Directory.Exists(sourceRoot))
        {
            candidates.AddRange(Directory.EnumerateFiles(
                    sourceRoot,
                    "*.csproj",
                    SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        }

        var resolvedPath = candidates
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? throw new FileNotFoundException(
                "No solution or gameplay project file was found for this project "
                + $"looked for '<root>/<name>.sln' and 'Source/<name>.Gameplay/<name>.Gameplay.csproj' under '{rootPath}'.");

        try
        {
            _launchProcess(new ProcessLaunchRequest(resolvedPath, string.Empty, UseShellExecute: true));
            return new ProjectFileMutationDto(
                resolvedPath[rootPath.Length..].TrimStart('\\', '/').Replace('\\', '/'),
                "file",
                "Source",
                $"Opened '{Path.GetFileName(resolvedPath)}' with the operating system shell.");
        }
        catch (Exception ex)
        {
            var arguments = $"/select,\"{resolvedPath}\"";
            _launchProcess(new ProcessLaunchRequest("explorer.exe", arguments, UseShellExecute: false));
            return new ProjectFileMutationDto(
                resolvedPath[rootPath.Length..].TrimStart('\\', '/').Replace('\\', '/'),
                "file",
                "Source",
                $"Could not open '{Path.GetFileName(resolvedPath)}' with the operating system shell ({ex.Message}); "
                + "revealed it in File Explorer instead.");
        }
    }

    /// <summary>
    /// Validates a project-relative path with the standard guards (canonical
    /// resolution, root containment, reparse-point rejection, existence) and
    /// returns the canonical forward-slash project-relative path. Used by
    /// navigation commands that must not trust frontend-supplied paths.
    /// </summary>
    public string Canonicalize(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        RejectReparsePoint(resolved.FullPath, resolved.RelativePath);
        if (!File.Exists(resolved.FullPath) && !Directory.Exists(resolved.FullPath))
        {
            throw new FileNotFoundException(
                $"Project path '{resolved.RelativePath}' does not exist.",
                resolved.FullPath);
        }

        return resolved.RelativePath;
    }

    /// <summary>
    /// Alpha asset preview: images become CSP-safe data URLs (PNG + JPEG via
    /// magic-byte checks), text-family files return their content with a size
    /// cap, and everything else reports <c>unsupported</c>. Read-only — no file
    /// bytes leave unless the format is previewable.
    /// </summary>
    public FilePreviewDto Preview(string? relativePath)
    {
        var resolved = Resolve(relativePath, allowRoot: false);
        RejectReparsePoint(resolved.FullPath, resolved.RelativePath);

        if (!File.Exists(resolved.FullPath))
        {
            throw new FileNotFoundException(
                $"Project file '{resolved.RelativePath}' does not exist.",
                resolved.FullPath);
        }

        // Check the size before reading: a multi-GB asset must be rejected without
        // allocating the full byte array.
        var fileInfo = new FileInfo(resolved.FullPath);
        if (fileInfo.Length > MaxPreviewTextBytes)
        {
            var extensionForCap = Path.GetExtension(resolved.FullPath).ToLowerInvariant();
            return new FilePreviewDto(
                resolved.RelativePath,
                extensionForCap is ".png" or ".jpg" or ".jpeg" ? "image" : "text",
                null,
                $"file-exceeds-{MaxPreviewTextBytes / 1024}KB",
                null);
        }

        var bytes = File.ReadAllBytes(resolved.FullPath);
        var extension = Path.GetExtension(resolved.FullPath).ToLowerInvariant();

        if (extension is ".png" or ".jpg" or ".jpeg")
        {
            if (TryBuildImageDataUrl(bytes, extension, out var dataUrl, out var imageError))
            {
                return new FilePreviewDto(
                    resolved.RelativePath,
                    "image",
                    dataUrl,
                    null,
                    null);
            }

            return new FilePreviewDto(
                resolved.RelativePath,
                "image",
                null,
                imageError ?? "unrecognized",
                null);
        }

        if (extension is ".cs" or ".scene" or ".data" or ".json" or ".yaml" or ".yml"
            or ".txt" or ".spritefont" or ".prefab" or ".sprsheet" or ".tmpl" or ".fx" or ".shaderfx")
        {
            if (bytes.Length > MaxPreviewTextBytes)
            {
                return new FilePreviewDto(
                    resolved.RelativePath,
                    "text",
                    null,
                    null,
                    $"File exceeds the {MaxPreviewTextBytes / 1024} KB text preview cap.");
            }

            return new FilePreviewDto(
                resolved.RelativePath,
                "text",
                System.Text.Encoding.UTF8.GetString(bytes),
                null,
                null);
        }

        return new FilePreviewDto(
            resolved.RelativePath,
            "unsupported",
            null,
            null,
            $"No preview for '{extension}' files in Alpha.");
    }

    /// <summary>
    /// The approved template kinds: five C# kinds matching the original WinForms
    /// project explorer's "C#" context submenu, plus the MonoGame font asset.
    /// Templates live in <c>Editor.Backend/Templates/.cs/&lt;kind&gt;.tmpl</c> and
    /// <c>Editor.Backend/Templates/.spritefont/Font.spritefont</c> in the repository
    /// and are copied next to the backend assembly at build time.
    /// </summary>
    private static readonly Dictionary<string, (string TemplateFile, string Extension)> ScriptTemplateKinds
        = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Script"] = ("Script.tmpl", ".cs"),
            ["Component"] = ("Component.tmpl", ".cs"),
            ["DataComponent"] = ("DataComponent.tmpl", ".cs"),
            ["SystemComponent"] = ("SystemComponent.tmpl", ".cs"),
            ["Manager"] = ("Manager.tmpl", ".cs"),
            ["Font"] = ("Font.spritefont", ".spritefont"),
            ["Effect"] = ("Effect.fx", ".fx"),
            // Tier 2 lighting (LIGHTING_PLAN.md decision 15): the engine-authored
            // lighting shader (LightAccumulation + NormalMapping techniques).
            // Must be created as Content/Assets/Effects/lighting.fx so the
            // LightingSystem finds it by its reserved asset key.
            ["LightingEffect"] = ("lighting.fx", ".fx"),
            ["ShaderGraph"] = ("ShaderGraph.shaderfx", ".shaderfx"),
            ["ShaderGraphLitDirectional"] = ("LitDirectional.shaderfx", ".shaderfx"),
            ["ShaderGraphLitLightMap"] = ("LitLightMap.shaderfx", ".shaderfx"),
        };

    /// <summary>
    /// Creates one project script/asset from a repository template — the React
    /// equivalent of the frozen WinForms "C#" context submenu (plus the New Font
    /// item). The class name is validated, the destination resolved with the same
    /// guards as every write command, and duplicates are rejected.
    /// </summary>
    public ProjectFileMutationDto CreateScript(string? relativePath, string? kind, string? className)
    {
        var directory = Resolve(relativePath, allowRoot: true);
        // Create the destination folder on demand: the JuiceFX "New Shader
        // Graph" flow targets Content/Assets/Shaders, which does not exist in
        // a fresh project. Missing intermediate folders are created eagerly
        // (CreateDirectory is a no-op when the tree already exists), so the
        // tool never fails with "Project directory does not exist".
        Directory.CreateDirectory(directory.FullPath);

        RejectReparsePoint(directory.FullPath, directory.RelativePath);
        if (string.IsNullOrWhiteSpace(kind) ||
            !ScriptTemplateKinds.TryGetValue(kind.Trim(), out var template))
        {
            throw new ArgumentException(
                $"'{kind}' is not a supported script kind; use one of: "
                + $"{string.Join(", ", ScriptTemplateKinds.Keys)}.", nameof(kind));
        }

        // The generated gameplay project compiles ONLY Content/Assets/**/*.cs
        // (the Compile glob in Source/<Name>.Gameplay). A script template
        // written anywhere else would be silently absent from the gameplay
        // assembly — and therefore from every desktop and web package — so
        // reject it here and make the failure immediate and self-explanatory.
        if (template.Extension == ".cs")
        {
            var scriptSourceRoot = ProjectPaths.GetScriptSourceRoot(directory.Root);
            if (!IsWithin(scriptSourceRoot, directory.FullPath))
            {
                throw new InvalidOperationException(
                    $"Script templates must be created under Content/Assets (the gameplay project compiles only Content/Assets/**/*.cs); '{directory.RelativePath}' is outside it.");
            }
        }

        var name = (className ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("A class or asset name is required.", nameof(className));
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(
                $"Name '{name}' contains invalid file-name characters.", nameof(className));
        }

        // The name becomes the template's class name, so for C# kinds it must
        // also be a valid C# identifier — a numeric file name like "12" would
        // otherwise write uncompilable code ("public class 12 : ...").
        if (template.Extension == ".cs" && !IsValidCSharpIdentifier(name))
        {
            throw new ArgumentException(
                $"Name '{name}' is not a valid C# class name; use letters, digits, or underscores and do not start with a digit.",
                nameof(className));
        }

        var fileName = Path.GetFileNameWithoutExtension(name) + template.Extension;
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

        var templateContent = ReadTemplateContent(kind.Trim(), className);
        File.WriteAllText(target.FullPath, templateContent);
        return new ProjectFileMutationDto(
            target.RelativePath,
            "file",
            Classify(target.Root, target.FullPath),
            $"Created {kind} '{target.RelativePath}' under the project root.");
    }

    /// <summary>
    /// Reads one template file and substitutes <c>{"ClassName"}</c>. The build
    /// copies the repository templates next to the backend assembly
    /// (<c>AppContext.BaseDirectory/Templates/...); when that copy is absent the
    /// lookup falls back to walking up to the solution root, the anchor the
    /// original WinForms generator used.
    /// </summary>
    private static string ReadTemplateContent(string kind, string className)
    {
        var templateFile = ScriptTemplateKinds[kind].TemplateFile;
        var extension = Path.GetExtension(templateFile).ToLowerInvariant();
        var languageFolder = extension switch
        {
            ".spritefont" => ".spritefont",
            ".fx" => ".fx",
            ".shaderfx" => ".shaderfx",
            _ => ".cs"
        };

        // Preferred: the build-time copy beside the backend assembly
        // (Editor.Backend.csproj links the repository templates there).
        var copiedPath = Path.Combine(AppContext.BaseDirectory, "Templates", languageFolder, templateFile);
        if (File.Exists(copiedPath))
        {
            return File.ReadAllText(copiedPath)
                .Replace("{ClassName}", Path.GetFileNameWithoutExtension(className));
        }

        // Fallback: the repository copy, located from the solution root.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tesseract2D.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException(
                $"[CreateScript] Cannot locate the solution root for template '{templateFile}'.");
        }

        var templatePath = Path.Combine(
            directory.FullName, "Editor.Backend", "Templates", languageFolder, templateFile);
        if (!File.Exists(templatePath))
        {
            throw new InvalidOperationException(
                $"[CreateScript] Template file '{templateFile}' not found under '{templatePath}'.");
        }

        return File.ReadAllText(templatePath)
            .Replace("{ClassName}", Path.GetFileNameWithoutExtension(className));
    }

    /// <summary>
    /// True when <paramref name="name"/> can serve as a C# class name: a letter
    /// or underscore followed by letters, digits, or underscores.
    /// </summary>
    private static bool IsValidCSharpIdentifier(string name)
    {
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryBuildImageDataUrl(byte[] bytes, string extension, out string? dataUrl, out string? error)
    {        dataUrl = null;
        error = null;

        var isPng = bytes.Length >= 8 &&
                    bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G' &&
                    bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;
        var isJpeg = bytes.Length >= 3 &&
                     bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

        if (extension is ".png" && !isPng)
        {
            error = "not-png";
            return false;
        }

        if (extension is ".jpg" or ".jpeg" && !isJpeg)
        {
            error = "not-jpeg";
            return false;
        }

        if (!isPng && !isJpeg)
        {
            error = "unrecognized";
            return false;
        }

        if (bytes.Length > MaxPreviewTextBytes)
        {
            error = $"file-exceeds-{MaxPreviewTextBytes / 1024}KB";
            return false;
        }

        var mime = isPng ? "image/png" : "image/jpeg";
        dataUrl = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        return true;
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

        if (!request.UseShellExecute)
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Unable to launch '{request.FileName}'.");
            return;
        }

        // Crash evidence (2026-12-04, WER dump Engine.Frontend.exe.1792.dmp):
        // ShellExecuteEx pumps Windows messages while it waits for the shell
        // to launch the target. When the caller is a Photino tool-window or
        // launcher thread that also services WebView2, that nested pump
        // re-enters the browser window procedure in the middle of a webview
        // callback and Chromium fail-fasts (0x80000003 in
        // EmbeddedBrowserWebView.dll), killing the whole editor. Run the
        // shell launch on a dedicated STA thread so the shell's message pump
        // can never re-enter a WebView2 message loop.
        Exception? failure = null;
        var shellThread = new Thread(() =>
        {
            try
            {
                using var process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException($"Unable to launch '{request.FileName}'.");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        if (OperatingSystem.IsWindows())
            shellThread.SetApartmentState(ApartmentState.STA);
        shellThread.Start();
        shellThread.Join();
        if (failure is not null)
            throw failure;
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
            (Label: "Bin", Path: ProjectPaths.GetContentBinPath(root, manifest)),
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
        string permission,
        object? properties = null)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(
                properties is null
                    ? (object)new { type = "object", required }
                    : new { type = "object", required, properties }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false,
            // Every files:write command in this tool creates/modifies project
            // files; surface that so agents do not classify them as reads.
            MutatesFiles: string.Equals(permission, "files:write", StringComparison.Ordinal));

    private static PathRequest Deserialize(JsonElement input)
        => input.Deserialize<PathRequest>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class PathRequest
    {
        public string? RelativePath { get; set; }

        public string? Contents { get; set; }

        public string? ContentBase64 { get; set; }

        public string? NewName { get; set; }

        public string? Kind { get; set; }

        public string? ClassName { get; set; }
    }
}
