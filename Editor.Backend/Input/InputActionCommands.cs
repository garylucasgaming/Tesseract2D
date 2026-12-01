using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Files;
using Editor.Backend.Scenes;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Input;

namespace Editor.Backend.Input;

/// <summary>
/// Registers the three approved editor input-action metadata commands. The
/// service owns a project-local JSON config; it never reads or changes engine
/// input semantics, gizmo modes, or gameplay bindings. All results are DTOs.
/// </summary>
public static class InputActionCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private const int MaxLinkHops = 40;

    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        Func<string, string?>? resolveLinkTarget = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        var service = new InputActionService(
            session,
            resolveLinkTarget ?? ProjectFileCommands.ResolveLinkTargetDefault);

        RegisterCommand(
            catalog,
            "input.actions.list",
            "List Input Actions",
            Array.Empty<string>(),
            "input:read",
            input => service.List(ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.action.set",
            "Set Input Action Binding",
            new[] { "actionName", "binding", "scope" },
            "input:write",
            input => service.Set(ReadSetRequest(input), ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.actions.save",
            "Save Input Actions",
            Array.Empty<string>(),
            "input:write",
            input => service.Save(ReadConfigPath(input)));
    }

    private static void RegisterCommand(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        string permission,
        Func<JsonElement, InputActionListDto> execute)
        => catalog.Register(
            new CommandMetadata(
                Id: id,
                Title: title,
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    required,
                    properties = new { configPath = new { type = "string" } },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { permission },
                Undoable: false,
                MutatesScene: false),
            (input, _) => JsonSerializer.SerializeToElement(execute(input), OutputOptions));

    private static SetRequest ReadSetRequest(JsonElement input)
        => new(
            Require(input, "actionName"),
            Require(input, "binding"),
            Require(input, "scope"));

    private static string? ReadConfigPath(JsonElement input)
    {
        if (!input.TryGetProperty("configPath", out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("'configPath' must be a string.", "configPath");
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("'configPath' cannot be blank.", "configPath");
        }

        return text.Trim();
    }

    private static string Require(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException($"'{propertyName}' cannot be blank.", propertyName);
        }

        return text.Trim();
    }

    private sealed record SetRequest(string ActionName, string Binding, string Scope);

    private sealed class InputActionService
    {
        private readonly EditorSceneSession _session;
        private readonly Func<string, string?> _resolveLinkTarget;
        private readonly Dictionary<string, List<InputActionDto>> _actionsByPath = new(StringComparer.OrdinalIgnoreCase);

        public InputActionService(
            EditorSceneSession session,
            Func<string, string?> resolveLinkTarget)
        {
            _session = session;
            _resolveLinkTarget = resolveLinkTarget;
        }

        public InputActionListDto List(string? configPath = null)
        {
            var fullPath = ResolveConfigPath(configPath);
            EnsureLoaded(fullPath);
            return ToDto(fullPath);
        }

        public InputActionListDto Set(SetRequest request, string? configPath = null)
        {
            var fullPath = ResolveConfigPath(configPath);
            EnsureLoaded(fullPath);
            var actions = _actionsByPath[fullPath];
            var scope = ValidateScope(request.Scope);
            var binding = ValidateBinding(request.Binding);
            var action = actions.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, request.ActionName, StringComparison.Ordinal) &&
                string.Equals(candidate.Scope, scope, StringComparison.Ordinal))
                ?? throw new InvalidOperationException(
                    $"Unknown action '{request.ActionName}' in scope '{scope}'. Actions cannot be added or removed.");

            var conflict = actions.FirstOrDefault(candidate =>
                !string.Equals(candidate.Name, action.Name, StringComparison.Ordinal) &&
                string.Equals(candidate.Scope, scope, StringComparison.Ordinal) &&
                string.Equals(candidate.Binding, binding, StringComparison.Ordinal));
            if (conflict is not null)
            {
                throw new InvalidOperationException(
                    $"Binding '{binding}' is a duplicate of '{conflict.Name}' in scope '{scope}'.");
            }

            if (!string.Equals(action.Binding, binding, StringComparison.Ordinal))
            {
                var index = actions.IndexOf(action);
                actions[index] = action with { Binding = binding };
            }

            return ToDto(fullPath);
        }

        public InputActionListDto Save(string? configPath = null)
        {
            var fullPath = ResolveConfigPath(configPath);
            EnsureLoaded(fullPath);
            var config = new InputActionConfigDto
            {
                Version = InputActionConfig.Version,
                Actions = _actionsByPath[fullPath].Select(action => action with { }).ToList(),
            };

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(config, OutputOptions));
                File.Move(tempPath, fullPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }

            // Verification is a real re-read, not just a re-serialization of memory.
            InputActionConfigDto? reread;
            try
            {
                reread = JsonSerializer.Deserialize<InputActionConfigDto>(
                    File.ReadAllText(fullPath), OutputOptions);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Saved input actions config '{RelativePath(fullPath)}' could not be read back: {ex.Message}",
                    ex);
            }

            if (reread is null || reread.Version != InputActionConfig.Version ||
                !reread.Actions.SequenceEqual(config.Actions))
            {
                throw new InvalidOperationException(
                    $"Saved input actions config '{RelativePath(fullPath)}' did not round-trip.");
            }

            _actionsByPath[fullPath] = Normalize(reread.Actions);
            return ToDto(fullPath);
        }

        private InputActionListDto ToDto(string fullPath)
            => new(
                RelativePath(fullPath),
                _actionsByPath[fullPath].Select(action => action with { }).ToArray());

        private void EnsureLoaded(string fullPath)
        {
            if (_actionsByPath.ContainsKey(fullPath))
            {
                return;
            }

            if (!File.Exists(fullPath))
            {
                _actionsByPath[fullPath] = DefaultActions();
                return;
            }

            InputActionConfigDto? config;
            try
            {
                config = JsonSerializer.Deserialize<InputActionConfigDto>(
                    File.ReadAllText(fullPath), OutputOptions);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to read input actions config '{RelativePath(fullPath)}': {ex.Message}", ex);
            }

            if (config is null || config.Version != InputActionConfig.Version)
            {
                throw new InvalidOperationException(
                    $"Unsupported input actions config version in '{RelativePath(fullPath)}'. Expected version {InputActionConfig.Version}.");
            }

            _actionsByPath[fullPath] = Normalize(config.Actions);
        }

        private string ResolveConfigPath(string? configuredPath)
        {
            var configuredRoot = Path.GetFullPath(_session.RequireProjectRootPath());
            var root = CanonicalizeRoot(configuredRoot);
            var manifest = _session.RequireProjectManifest();
            var configuredContentRoot = Path.GetFullPath(ProjectLayout.GetContentPath(root, manifest));
            var contentRoot = CanonicalizeRoot(configuredContentRoot);
            RequireWithin(contentRoot, root, "project root");

            if (configuredPath is null)
            {
                var textualPath = Path.Combine(contentRoot, InputActionConfig.FileName);
                return CanonicalizeTarget(root, contentRoot, textualPath);
            }

            if (Path.IsPathRooted(configuredPath))
            {
                throw new ArgumentException(
                    $"Input actions config path '{configuredPath}' must be project-relative.", "configPath");
            }

            var relative = configuredPath
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            var segments = relative.Split(
                Path.DirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Contains("..", StringComparer.Ordinal) || segments.Contains(".", StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    $"Input actions config path '{configuredPath}' cannot contain '.' or '..' traversal segments.",
                    "configPath");
            }

            var fullPath = Path.GetFullPath(Path.Combine(root, relative));
            return CanonicalizeTarget(root, contentRoot, fullPath);
        }

        private string CanonicalizeRoot(string path)
        {
            var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            for (var hop = 0; hop < MaxLinkHops; hop++)
            {
                var target = _resolveLinkTarget(current);
                if (target is null) return current;

                var next = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
                if (string.Equals(next, current, PathComparison)) return current;
                current = next;
            }

            throw new InvalidOperationException(
                $"Input actions root link chain is too deep or cyclic: '{path}'.");
        }

        private string CanonicalizeTarget(string root, string contentRoot, string textualPath)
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
                RequireWithin(targetFull, root, "project root");
                RequireWithin(targetFull, contentRoot, "project content root");
                current = targetFull;
            }

            var final = Path.GetFullPath(current);
            RequireWithin(final, root, "project root");
            RequireWithin(final, contentRoot, "project content root");
            return final;
        }

        private static bool IsWithin(string root, string candidate)
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var candidateFull = Path.GetFullPath(candidate);
            var prefix = rootFull + Path.DirectorySeparatorChar;
            return string.Equals(candidateFull, rootFull, PathComparison)
                   || candidateFull.StartsWith(prefix, PathComparison);
        }

        private static void RequireWithin(string candidate, string root, string boundary)
        {
            if (!IsWithin(root, candidate))
            {
                throw new InvalidOperationException(
                    $"Input actions config path '{candidate}' resolves outside the {boundary}.");
            }
        }

        private string RelativePath(string fullPath)
        {
            var root = CanonicalizeRoot(Path.GetFullPath(_session.RequireProjectRootPath()));
            return Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        }

        private static List<InputActionDto> DefaultActions()
            => new()
            {
                new InputActionDto("Translate", "D1", InputActionScopes.Editor),
                new InputActionDto("Scale", "D2", InputActionScopes.Editor),
                new InputActionDto("Size", "D3", InputActionScopes.Editor),
                new InputActionDto("TilePaint", "D4", InputActionScopes.Editor),
            };

        private static List<InputActionDto> Normalize(IEnumerable<InputActionDto>? source)
        {
            var result = new List<InputActionDto>();
            foreach (var action in source ?? Array.Empty<InputActionDto>())
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Name))
                {
                    throw new InvalidOperationException("An input action must have a name.");
                }

                var name = ValidateName(action.Name);
                var scope = ValidateScope(action.Scope);
                var binding = ValidateBinding(action.Binding);
                if (result.Any(candidate =>
                        string.Equals(candidate.Scope, scope, StringComparison.Ordinal) &&
                        string.Equals(candidate.Binding, binding, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException(
                        $"Duplicate binding '{binding}' in scope '{scope}'.");
                }

                result.Add(new InputActionDto(name, binding, scope));
            }

            return result;
        }

        private static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("'actionName' cannot be blank.", nameof(name));
            }

            return name.Trim();
        }

        private static string ValidateScope(string scope)
            => scope switch
            {
                InputActionScopes.Editor => InputActionScopes.Editor,
                InputActionScopes.Gameplay => InputActionScopes.Gameplay,
                _ => throw new ArgumentException(
                    $"Unknown scope '{scope}'. Expected 'Editor' or 'Gameplay'.", nameof(scope)),
            };

        private static string ValidateBinding(string binding)
        {
            if (string.IsNullOrWhiteSpace(binding))
            {
                throw new ArgumentException("'binding' cannot be blank.", nameof(binding));
            }

            var trimmed = binding.Trim();
            if (!Enum.GetNames<Keys>().Contains(trimmed, StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    $"Unknown binding '{trimmed}'. Expected a MonoGame Keys enum name.", nameof(binding));
            }

            return trimmed;
        }
    }
}
