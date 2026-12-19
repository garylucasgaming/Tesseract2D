using System.Text.Json;
using Editor.Backend.Settings;
using Engine.Core.Utilities;

namespace Editor.Backend.Tools;

/// <summary>
/// Reads the tool.json/views.json format; declarative views may also be inlined in
/// tool.json when no views.json is present. Project manifests never feed the project's
/// YAML serializers, and tier-3 handler assemblies are never touched.
/// </summary>
public static class ToolManifestLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HashSet<string> SupportedSurfaces = new(StringComparer.Ordinal)
    {
        "declarative", "react",
    };

    private static readonly HashSet<string> SupportedDocks = new(StringComparer.Ordinal)
    {
        "left", "right", "top", "bottom", "center",
    };

    private static readonly HashSet<string> SupportedViewKinds = new(StringComparer.Ordinal)
    {
        "button", "list", "form", "keyValueGrid", "status",
    };

    public static ToolManifestDto LoadFile(string toolJsonPath)
    {
        if (string.IsNullOrWhiteSpace(toolJsonPath))
        {
            throw new ArgumentException("A tool.json path is required.", nameof(toolJsonPath));
        }

        var path = Path.GetFullPath(toolJsonPath);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Tool manifest '{path}' does not exist.");
        }

        ToolManifestFileDto? file;
        try
        {
            file = JsonSerializer.Deserialize<ToolManifestFileDto>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            LogCorruptJson(path, ex);
            throw new InvalidOperationException($"Invalid tool manifest '{path}': {ex.Message}", ex);
        }

        if (file is null)
        {
            throw new InvalidOperationException($"Tool manifest '{path}' did not contain an object.");
        }

        Require(!string.IsNullOrWhiteSpace(file.Id), path, "id must be a non-blank string.");
        Require(!string.IsNullOrWhiteSpace(file.Title), path, "title must be a non-blank string.");
        Require(file.ApiVersion == 1, path, "apiVersion must be 1.");

        var surface = string.IsNullOrWhiteSpace(file.Surface) ? "declarative" : file.Surface;
        var dock = string.IsNullOrWhiteSpace(file.Dock) ? "right" : file.Dock;
        Require(SupportedSurfaces.Contains(surface!), path, $"surface '{surface}' is not supported.");
        Require(SupportedDocks.Contains(dock!), path, $"dock '{dock}' is not supported.");

        var views = surface == "declarative" ? LoadViews(path, file.Views) : Array.Empty<ToolViewDto>();
        var contributed = ValidateContributedCommands(file.Contributes, path);

        return new ToolManifestDto
        {
            Id = file.Id!,
            Title = file.Title!,
            ApiVersion = 1,
            Surface = surface!,
            Dock = dock!,
            Dockable = file.Dockable ?? true,
            Permissions = ValidateStringList(file.Permissions, path, "permissions"),
            Commands = ValidateStringList(file.Commands, path, "commands"),
            Events = ValidateStringList(file.Events, path, "events"),
            Views = views,
            ContributedCommands = contributed,
            Icon = file.Icon,
            Menu = file.Menu,
            Category = string.IsNullOrWhiteSpace(file.Category) ? "General" : file.Category!.Trim(),
            PinOrder = ValidatePinOrder(file.PinOrder, path),
            DefaultVisible = file.DefaultVisible ?? false,
            DefaultGeometry = ValidateDefaultGeometry(file.DefaultGeometry, path),
            MinWidth = ValidateOptionalMinimum(file.MinWidth, path, "minWidth"),
            MinHeight = ValidateOptionalMinimum(file.MinHeight, path, "minHeight"),
        };
    }

    public static IReadOnlyList<ToolManifestDto> LoadDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("A tool directory is required.", nameof(directory));
        }

        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            return Array.Empty<ToolManifestDto>();
        }

        var manifests = new List<ToolManifestDto>();
        foreach (var child in Directory.GetDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
        {
            var toolPath = Path.Combine(child, "tool.json");
            if (File.Exists(toolPath))
            {
                manifests.Add(LoadFile(toolPath));
            }
        }

        return manifests;
    }

    private static IReadOnlyList<ToolViewDto> LoadViews(string toolJsonPath, List<ToolViewDto>? inlineViews)
    {
        var directory = Path.GetDirectoryName(toolJsonPath)!;
        var viewsPath = Path.Combine(directory, "views.json");

        // A separate views.json remains authoritative for declarative tools; the inline
        // array keeps single-file bundles (including the built-ins) copyable as one folder.
        if (File.Exists(viewsPath))
        {
            ViewsFileDto? file;
            try
            {
                file = JsonSerializer.Deserialize<ViewsFileDto>(File.ReadAllText(viewsPath), JsonOptions);
            }
            catch (JsonException ex)
            {
                LogCorruptJson(viewsPath, ex);
                throw new InvalidOperationException($"Invalid tool views '{viewsPath}': {ex.Message}", ex);
            }

            return ValidateViews(file?.Views, viewsPath);
        }

        return ValidateViews(inlineViews, toolJsonPath);
    }

    private static IReadOnlyList<ToolViewDto> ValidateViews(List<ToolViewDto>? declaredViews, string path)
    {
        IReadOnlyList<ToolViewDto> views = declaredViews is { } values
            ? values
            : Array.Empty<ToolViewDto>();
        for (var index = 0; index < views.Count; index++)
        {
            Require(!string.IsNullOrWhiteSpace(views[index].Kind), path, $"views[{index}].kind is required.");
            Require(SupportedViewKinds.Contains(views[index].Kind), path,
                $"views[{index}].kind '{views[index].Kind}' is not supported.");
        }

        return views;
    }

    private static IReadOnlyList<ToolContributedCommandDto> ValidateContributedCommands(
        ContributesFileDto? contributes,
        string path)
    {
        var commands = contributes?.Commands is { } declaredCommands
            ? (IReadOnlyList<ContributedCommandFileDto>)declaredCommands
            : Array.Empty<ContributedCommandFileDto>();
        var result = new List<ToolContributedCommandDto>(commands.Count);
        for (var index = 0; index < commands.Count; index++)
        {
            var command = commands[index];
            var prefix = $"contributes.commands[{index}]";
            Require(!string.IsNullOrWhiteSpace(command.Id), path, $"{prefix}.id is required.");
            Require(command.CommandApiVersion == 1, path, $"{prefix}.commandApiVersion must be 1.");
            Require(!string.IsNullOrWhiteSpace(command.Handler), path, $"{prefix}.handler is required.");
            Require(command.Input.ValueKind == JsonValueKind.Object, path, $"{prefix}.input must be an object.");
            Require(command.Emits is not null, path, $"{prefix}.emits is required.");
            Require(command.Permissions is not null, path, $"{prefix}.permissions is required.");

            result.Add(new ToolContributedCommandDto
            {
                Id = command.Id!,
                CommandApiVersion = 1,
                Handler = command.Handler!,
                Input = command.Input,
                Emits = ValidateStringList(command.Emits, path, $"{prefix}.emits"),
                Permissions = ValidateStringList(command.Permissions, path, $"{prefix}.permissions"),
            });
        }

        return result;
    }

    private static IReadOnlyList<string> ValidateStringList(
        List<string>? values,
        string path,
        string field)
    {
        if (values is null)
        {
            return Array.Empty<string>();
        }

        Require(!values.Any(value => string.IsNullOrWhiteSpace(value)), path,
            $"{field} must not contain blank values.");
        return values.ToArray();
    }

    private static WindowGeometryDto? ValidateDefaultGeometry(WindowGeometryDto? geometry, string path)
    {
        if (geometry is null)
        {
            return null;
        }

        Require(geometry.X >= 0 && geometry.Y >= 0, path,
            "defaultGeometry x and y must not be negative.");
        Require(geometry.Width > 0 && geometry.Height > 0, path,
            "defaultGeometry width and height must be positive.");
        return geometry;
    }

    private static int ValidateOptionalMinimum(int? value, string path, string field)
    {
        if (value is null)
        {
            return 0;
        }

        Require(value > 0, path, $"{field} must be positive.");
        return value.Value;
    }

    private static int? ValidatePinOrder(int? value, string path)
    {
        if (value is null)
        {
            return null;
        }

        Require(value > 0, path, "pinOrder must be positive.");
        return value;
    }

    private static void Require(bool condition, string path, string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Invalid tool manifest '{path}': {reason}");
        }
    }

    private static void LogCorruptJson(string path, JsonException exception)
        => Log.Warning(
            $"Failed to parse tool JSON at '{path}': {exception.Message}",
            source: "ToolManifest",
            category: "Tools",
            data: new Dictionary<string, object?>
            {
                ["path"] = path,
                ["error"] = exception.Message,
            });

    private sealed class ToolManifestFileDto
    {
        public string? Id { get; set; }

        public string? Title { get; set; }

        public int? ApiVersion { get; set; }

        public string? Surface { get; set; }

        public string? Dock { get; set; }

        public bool? Dockable { get; set; }

        public List<string>? Permissions { get; set; }

        public List<string>? Commands { get; set; }

        public List<string>? Events { get; set; }

        public List<ToolViewDto>? Views { get; set; }

        public string? Icon { get; set; }

        public string? Menu { get; set; }

        public int? PinOrder { get; set; }

        public string? Category { get; set; }

        public bool? DefaultVisible { get; set; }

        public WindowGeometryDto? DefaultGeometry { get; set; }

        public int? MinWidth { get; set; }

        public int? MinHeight { get; set; }

        public ContributesFileDto? Contributes { get; set; }
    }

    private sealed class ViewsFileDto
    {
        public List<ToolViewDto>? Views { get; set; }
    }

    private sealed class ContributesFileDto
    {
        public List<ContributedCommandFileDto>? Commands { get; set; }
    }

    private sealed class ContributedCommandFileDto
    {
        public string? Id { get; set; }

        public int? CommandApiVersion { get; set; }

        public string? Handler { get; set; }

        public JsonElement Input { get; set; }

        public List<string>? Emits { get; set; }

        public List<string>? Permissions { get; set; }
    }
}
