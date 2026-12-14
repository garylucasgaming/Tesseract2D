using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Files;
using Editor.Backend.Scenes;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using EngineInputFacade = Engine.Core.Runtime.Input;

namespace Editor.Backend.Input;

/// <summary>
/// Registers the editor commands behind the Input Actions tool. The service reads
/// and writes the engine's runtime binding file <c>Content/GameplayInput.inputactions</c>
/// through <c>GameplayInputActionMapSerializer</c> (YAML v2, v1 files load and are
/// upgraded on first save), plus the user override profile at
/// <c>Config/InputActionOverrides.yaml</c> and a gamepad poll for listen mode.
/// Everything crossing the Photino bridge is a DTO; no engine type crosses.
/// The retired <c>Content/InputActions.json</c> editor-metadata flow is gone.
/// </summary>
public static class InputActionCommands
{
    private const string DefaultMapFileName = "GameplayInput.inputactions";

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly HashSet<string> MouseCodes = new(StringComparer.Ordinal)
    {
        InputBinding.MouseLeftCode,
        InputBinding.MouseRightCode,
        InputBinding.MouseMiddleCode,
        InputBinding.MouseDeltaXCode,
        InputBinding.MouseDeltaYCode,
    };

    private const int MaxLinkHops = 40;
    private const float ListenAxisThreshold = 0.5f;

    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        Func<string, string?>? resolveLinkTarget = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        var service = new GameplayInputMapService(
            session,
            resolveLinkTarget ?? ProjectFileCommands.ResolveLinkTargetDefault);

        RegisterCommand(
            catalog,
            "input.actions.list",
            "List Input Actions",
            "input:read",
            Array.Empty<string>(),
            new { configPath = new { type = "string" } },
            input => service.List(ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.action.add",
            "Add Input Action",
            "input:write",
            new[] { "name" },
            new { name = new { type = "string" }, type = new { type = "string", @enum = new[] { "Button", "Axis" } }, configPath = new { type = "string" } },
            input => service.AddAction(
                Require(input, "name"),
                ReadOptionalActionType(input),
                ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.action.remove",
            "Remove Input Action",
            "input:write",
            new[] { "name" },
            new { name = new { type = "string" }, configPath = new { type = "string" } },
            input => service.RemoveAction(Require(input, "name"), ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.action.rename",
            "Rename Input Action",
            "input:write",
            new[] { "from", "to" },
            new { from = new { type = "string" }, to = new { type = "string" }, configPath = new { type = "string" } },
            input => service.RenameAction(Require(input, "from"), Require(input, "to"), ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.action.setType",
            "Set Input Action Type",
            "input:write",
            new[] { "name", "type" },
            new { name = new { type = "string" }, type = new { type = "string", @enum = new[] { "Button", "Axis" } }, configPath = new { type = "string" } },
            input => service.SetActionType(Require(input, "name"), ParseActionType(Require(input, "type")), ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.action.setProperties",
            "Set Input Action Properties",
            "input:write",
            new[] { "name" },
            new
            {
                name = new { type = "string" },
                deadzone = new { type = "number" },
                invert = new { type = "boolean" },
                sensitivity = new { type = "number" },
                configPath = new { type = "string" },
            },
            input => service.SetActionProperties(
                Require(input, "name"),
                ReadOptionalFloat(input, "deadzone"),
                ReadOptionalBool(input, "invert"),
                ReadOptionalFloat(input, "sensitivity"),
                ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.binding.add",
            "Add Input Binding",
            "input:write",
            new[] { "actionName", "binding" },
            new
            {
                actionName = new { type = "string" },
                binding = BindingSchemaShape,
                configPath = new { type = "string" },
            },
            input => service.AddBinding(
                Require(input, "actionName"),
                ReadBindingRequest(input),
                ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.binding.remove",
            "Remove Input Binding",
            "input:write",
            new[] { "actionName", "binding" },
            new
            {
                actionName = new { type = "string" },
                binding = BindingSchemaShape,
                configPath = new { type = "string" },
            },
            input => service.RemoveBinding(
                Require(input, "actionName"),
                ReadBindingRequest(input),
                ReadConfigPath(input)));

        RegisterCommand(
            catalog,
            "input.overrides.get",
            "Get Input Action Overrides",
            "input:read",
            Array.Empty<string>(),
            new { },
            _ => service.GetOverrides());

        RegisterCommand(
            catalog,
            "input.overrides.clear",
            "Clear Input Action Overrides",
            "input:write",
            Array.Empty<string>(),
            new { actionName = new { type = "string" } },
            input => service.ClearOverrides(ReadOptionalName(input, "actionName")));

        RegisterCommand(
            catalog,
            "input.monitor.poll",
            "Poll Input Monitor",
            "input:read",
            Array.Empty<string>(),
            new { },
            _ => service.Poll());
    }

    /// <summary>
    /// Inner shape of the <c>binding</c> input object shared by
    /// <c>input.binding.add</c>/<c>input.binding.remove</c> (mirrors what
    /// <see cref="ReadBindingRequest"/> accepts: device + code required, sign
    /// and modifiers optional).
    /// </summary>
    private static readonly object BindingSchemaShape = new
    {
        type = "object",
        required = new[] { "device", "code" },
        properties = new
        {
            device = new { type = "string", @enum = new[] { "Keyboard", "Mouse", "Gamepad" } },
            code = new { type = "string" },
            sign = new { type = "number" },
            modifiers = new { type = "array", items = new { type = "string" } },
        },
    };

    private static void RegisterCommand(
        CommandCatalog catalog,
        string id,
        string title,
        string permission,
        string[] required,
        object properties,
        Func<JsonElement, object> execute)
        => catalog.Register(
            new CommandMetadata(
                Id: id,
                Title: title,
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    required,
                    properties,
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { permission },
                Undoable: false,
                MutatesScene: false),
            (input, _) => JsonSerializer.SerializeToElement(execute(input), OutputOptions));

    private sealed record BindingRequest(InputDevice Device, string Code, float Sign, IReadOnlyList<string> Modifiers);

    private static InputActionType? ReadOptionalActionType(JsonElement input)
        => input.TryGetProperty("type", out var value) && value.ValueKind == JsonValueKind.String
            ? ParseActionType(value.GetString()!)
            : null;

    private static string? ReadOptionalName(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"'{propertyName}' must be a string.", propertyName);
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static float? ReadOptionalFloat(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number)
        {
            throw new ArgumentException($"'{propertyName}' must be a number.", propertyName);
        }

        return value.GetSingle();
    }

    private static bool? ReadOptionalBool(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
        {
            throw new ArgumentException($"'{propertyName}' must be a boolean.", propertyName);
        }

        return value.GetBoolean();
    }

    private static BindingRequest ReadBindingRequest(JsonElement input)
    {
        if (!input.TryGetProperty("binding", out var value) || value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("'binding' must be an object.", "binding");
        }

        var deviceText = Require(value, "device");
        var device = deviceText.ToLowerInvariant() switch
        {
            "keyboard" => InputDevice.Keyboard,
            "mouse" => InputDevice.Mouse,
            "gamepad" => InputDevice.Gamepad,
            _ => throw new ArgumentException(
                $"Unknown device '{deviceText}'. Expected 'Keyboard', 'Mouse' or 'Gamepad'.", "device"),
        };

        var modifiers = Array.Empty<string>();
        if (value.TryGetProperty("modifiers", out var modifierValue) &&
            modifierValue.ValueKind == JsonValueKind.Array)
        {
            modifiers = modifierValue.EnumerateArray()
                .Where(element => element.ValueKind == JsonValueKind.String)
                .Select(element => element.GetString()!.Trim())
                .Where(text => text.Length > 0)
                .ToArray();
        }

        var sign = 1f;
        if (value.TryGetProperty("sign", out var signValue) && signValue.ValueKind == JsonValueKind.Number)
        {
            sign = signValue.GetSingle();
        }

        return new BindingRequest(device, Require(value, "code"), sign, modifiers);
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

    private static string? ReadConfigPath(JsonElement input)
        => ReadOptionalName(input, "configPath");

    private static InputActionType ParseActionType(string text)
        => text.Trim().ToLowerInvariant() switch
        {
            "button" => InputActionType.Button,
            "axis" => InputActionType.Axis,
            _ => throw new ArgumentException($"Unknown action type '{text}'. Expected 'Button' or 'Axis'.", nameof(text)),
        };

    private sealed class GameplayInputMapService
    {
        private readonly EditorSceneSession _session;
        private readonly Func<string, string?> _resolveLinkTarget;

        public GameplayInputMapService(
            EditorSceneSession session,
            Func<string, string?> resolveLinkTarget)
        {
            _session = session;
            _resolveLinkTarget = resolveLinkTarget;
        }

        // ---- actions -------------------------------------------------------

        public InputActionListDto List(string? configPath = null)
            => ToListDto(ResolveMapPath(configPath));

        public InputActionListDto AddAction(string name, InputActionType? type, string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            ValidateName(name);
            if (map.TryGet(name, out _))
            {
                throw new InvalidOperationException($"An action named '{name.Trim()}' already exists (names are case-insensitive).");
            }

            var actions = new List<InputActionBinding>(map.Actions)
            {
                new(name.Trim(), type ?? InputActionType.Button, null),
            };
            return SaveAndRead(fullPath, actions);
        }

        public InputActionListDto RemoveAction(string name, string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            if (!map.TryGet(name, out var existing))
            {
                throw new InvalidOperationException($"Unknown action '{name}'.");
            }

            var actions = map.Actions
                .Where(action => !string.Equals(action.Name, existing.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return SaveAndRead(fullPath, actions);
        }

        public InputActionListDto RenameAction(string from, string to, string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            ValidateName(from);
            ValidateName(to);
            var targetName = to.Trim();
            if (!map.TryGet(from, out var existing))
            {
                throw new InvalidOperationException($"Unknown action '{from}'.");
            }

            if (map.TryGet(targetName, out var clash) &&
                !string.Equals(clash.Name, existing.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"An action named '{targetName}' already exists (names are case-insensitive).");
            }

            var actions = map.Actions
                .Select(action => ReferenceEquals(action, existing) || string.Equals(action.Name, existing.Name, StringComparison.OrdinalIgnoreCase)
                    ? Rebuild(existing, name: targetName)
                    : action)
                .ToList();
            return SaveAndRead(fullPath, actions);
        }

        public InputActionListDto SetActionType(string name, InputActionType type, string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            if (!map.TryGet(name, out var existing))
            {
                throw new InvalidOperationException($"Unknown action '{name}'.");
            }

            var actions = map.Actions
                .Select(action => string.Equals(action.Name, existing.Name, StringComparison.OrdinalIgnoreCase)
                    ? Rebuild(existing, type: type)
                    : action)
                .ToList();
            return SaveAndRead(fullPath, actions);
        }

        public InputActionListDto SetActionProperties(
            string name,
            float? deadzone,
            bool? invert,
            float? sensitivity,
            string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            if (!map.TryGet(name, out var existing))
            {
                throw new InvalidOperationException($"Unknown action '{name}'.");
            }

            if (deadzone is < 0f or > 0.95f)
            {
                throw new ArgumentException("'deadzone' must be between 0 and 0.95.", nameof(deadzone));
            }

            if (sensitivity is <= 0f)
            {
                throw new ArgumentException("'sensitivity' must be greater than zero.", nameof(sensitivity));
            }

            var actions = map.Actions
                .Select(action => string.Equals(action.Name, existing.Name, StringComparison.OrdinalIgnoreCase)
                    ? Rebuild(
                        existing,
                        deadzone: deadzone ?? existing.Deadzone,
                        invert: invert ?? existing.Invert,
                        sensitivity: sensitivity ?? existing.Sensitivity)
                    : action)
                .ToList();
            return SaveAndRead(fullPath, actions);
        }

        // ---- bindings ------------------------------------------------------

        public InputActionListDto AddBinding(string actionName, BindingRequest request, string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            if (!map.TryGet(actionName, out var existing))
            {
                throw new InvalidOperationException($"Unknown action '{actionName}'.");
            }

            var binding = CreateBinding(request);
            if (existing.Bindings.Any(candidate => SameBinding(candidate, binding)))
            {
                throw new InvalidOperationException(
                    $"Action '{existing.Name}' already binds '{binding.ToCompactString()}'.");
            }

            var actions = map.Actions
                .Select(action => string.Equals(action.Name, existing.Name, StringComparison.OrdinalIgnoreCase)
                    ? Rebuild(existing, bindings: existing.Bindings.Concat(new[] { binding }).ToArray())
                    : action)
                .ToList();
            return SaveAndRead(fullPath, actions);
        }

        public InputActionListDto RemoveBinding(string actionName, BindingRequest request, string? configPath = null)
        {
            var fullPath = ResolveMapPath(configPath);
            var map = LoadMap(fullPath);
            if (!map.TryGet(actionName, out var existing))
            {
                throw new InvalidOperationException($"Unknown action '{actionName}'.");
            }

            var binding = CreateBinding(request);
            var remaining = existing.Bindings
                .Where(candidate => !SameBinding(candidate, binding))
                .ToArray();
            if (remaining.Length == existing.Bindings.Count)
            {
                throw new InvalidOperationException(
                    $"Action '{existing.Name}' has no binding '{binding.ToCompactString()}'.");
            }

            var actions = map.Actions
                .Select(action => string.Equals(action.Name, existing.Name, StringComparison.OrdinalIgnoreCase)
                    ? Rebuild(existing, bindings: remaining)
                    : action)
                .ToList();
            return SaveAndRead(fullPath, actions);
        }

        // ---- user overrides ------------------------------------------------

        public InputOverridesDto GetOverrides()
        {
            var profilePath = ResolveOverridesPath();
            var profile = TryLoadOverrides(profilePath);
            return ToOverridesDto(profilePath, profile);
        }

        public InputOverridesDto ClearOverrides(string? actionName = null)
        {
            var profilePath = ResolveOverridesPath();
            var profile = TryLoadOverrides(profilePath);
            if (actionName is null)
            {
                profile.Actions.Clear();
            }
            else
            {
                profile.Actions.RemoveAll(entry =>
                    string.Equals(entry.Name, actionName, StringComparison.OrdinalIgnoreCase));
            }

            if (profile.Actions.Count == 0)
            {
                if (File.Exists(profilePath))
                {
                    File.Delete(profilePath);
                }
            }
            else
            {
                InputActionOverrides.Save(profile, profilePath);
            }

            return ToOverridesDto(profilePath, TryLoadOverrides(profilePath));
        }

        // ---- monitor / gamepad listen --------------------------------------

        public InputMonitorDto Poll()
        {
            var pad = GamePad.GetState(PlayerIndex.One);
            var gamepad = new InputGamepadStateDto(
                pad.IsConnected,
                Enum.GetValues<Buttons>()
                    .Where(button => button != Buttons.None && pad.IsButtonDown(button))
                    .Select(button => button.ToString())
                    .ToArray(),
                pad.ThumbSticks.Left.X,
                pad.ThumbSticks.Left.Y,
                pad.ThumbSticks.Right.X,
                pad.ThumbSticks.Right.Y,
                pad.Triggers.Left,
                pad.Triggers.Right);

            return new InputMonitorDto(
                gamepad,
                ReadPressedActions(),
                SelectGamepadActivity(pad));
        }

        private IReadOnlyList<InputMonitorActionDto> ReadPressedActions()
        {
            var manager = EngineInputFacade.Current;
            if (manager is null)
            {
                return Array.Empty<InputMonitorActionDto>();
            }

            InputActionMap? map = null;
            try
            {
                map = LoadOptionalMap(ResolveMapPath(null));
            }
            catch (InvalidOperationException)
            {
                // A broken map file must not take the monitor down; report device state only.
            }

            if (map is null)
            {
                return Array.Empty<InputMonitorActionDto>();
            }

            var pressed = new List<InputMonitorActionDto>();
            foreach (var action in map.Actions)
            {
                if (action.Type == InputActionType.Axis)
                {
                    var value = manager.GetActionAxis(action.Name);
                    if (Math.Abs(value) > 0f)
                    {
                        pressed.Add(new InputMonitorActionDto(action.Name, value));
                    }
                }
                else if (manager.IsActionDown(action.Name))
                {
                    pressed.Add(new InputMonitorActionDto(action.Name, 1f));
                }
            }

            return pressed;
        }

        private static InputActivityDto? SelectGamepadActivity(GamePadState pad)
        {
            if (!pad.IsConnected)
            {
                return null;
            }

            foreach (var button in Enum.GetValues<Buttons>())
            {
                if (button != Buttons.None && pad.IsButtonDown(button))
                {
                    return ToActivityDto(new InputBinding(InputDevice.Gamepad, button.ToString()));
                }
            }

            for (var axis = 0; axis < 4; axis++)
            {
                var value = axis switch
                {
                    0 => pad.ThumbSticks.Left.X,
                    1 => pad.ThumbSticks.Left.Y,
                    2 => pad.ThumbSticks.Right.X,
                    _ => pad.ThumbSticks.Right.Y,
                };
                if (Math.Abs(value) >= ListenAxisThreshold)
                {
                    return ToActivityDto(new InputBinding(InputDevice.Gamepad, $"Axis{axis}", value < 0f ? -1f : 1f));
                }
            }

            if (pad.Triggers.Left >= ListenAxisThreshold)
            {
                return ToActivityDto(new InputBinding(InputDevice.Gamepad, InputBinding.GamepadTriggerLeftCode));
            }

            if (pad.Triggers.Right >= ListenAxisThreshold)
            {
                return ToActivityDto(new InputBinding(InputDevice.Gamepad, InputBinding.GamepadTriggerRightCode));
            }

            return null;
        }

        private static InputActionMap LoadOptionalMap(string fullPath)
        {
            if (!File.Exists(fullPath))
            {
                return new InputActionMap(Array.Empty<InputActionBinding>());
            }

            return GameplayInputActionMapSerializer.Load(fullPath);
        }

        private InputActionMap LoadMap(string fullPath)
        {
            try
            {
                return LoadOptionalMap(fullPath);
            }
            catch (Exception ex) when (ex is not FileNotFoundException)
            {
                throw new InvalidOperationException(
                    $"Failed to read the runtime input map '{RelativeMapPath(fullPath)}': {ex.Message}", ex);
            }
        }

        private InputActionListDto SaveAndRead(string fullPath, IReadOnlyList<InputActionBinding> actions)
        {
            GameplayInputActionMapSerializer.Save(new InputActionMap(actions), fullPath);

            // Verification is a real re-read from disk, not a re-serialization of memory.
            return ToListDto(fullPath, GameplayInputActionMapSerializer.Load(fullPath));
        }

        private InputActionOverridesProfile TryLoadOverrides(string profilePath)
        {
            if (!File.Exists(profilePath))
            {
                return new InputActionOverridesProfile();
            }

            try
            {
                return InputActionOverrides.Load(profilePath);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to read the user overrides profile '{RelativeProfilePath(profilePath)}': {ex.Message}", ex);
            }
        }

        // ---- DTO conversion ------------------------------------------------

        private InputActionListDto ToListDto(string fullPath)
            => ToListDto(fullPath, LoadMap(fullPath));

        private InputActionListDto ToListDto(string fullPath, InputActionMap map)
        {
            var conflicts = map.Actions
                .SelectMany(action => action.Bindings.Select(binding => (Action: action.Name, Binding: binding)))
                .GroupBy(pair => pair.Binding.ToCompactString(), StringComparer.Ordinal)
                .Select(group => (Key: group.Key, Binding: group.First().Binding,
                    Actions: group.Select(pair => pair.Action).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
                .Where(group => group.Actions.Length > 1)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new InputActionConflictDto(group.Key, group.Binding.GetDisplayName(), group.Actions))
                .ToArray();

            return new(
                RelativeMapPath(fullPath),
                map.Actions.Select(ToDto).ToArray(),
                conflicts);
        }

        private static InputActionDto ToDto(InputActionBinding action)
            => new(
                action.Name,
                action.Type.ToString(),
                action.Deadzone,
                action.Invert,
                action.Sensitivity,
                action.Bindings.Select(ToBindingDto).ToArray());

        private static InputBindingDto ToBindingDto(InputBinding binding)
            => new(
                binding.Device.ToString(),
                binding.Code,
                binding.Sign,
                binding.Modifiers.Select(modifier => modifier.ToString()).ToArray(),
                binding.GetDisplayName(),
                binding.ToCompactString());

        private static InputActivityDto ToActivityDto(InputBinding binding)
            => new(binding.Device.ToString(), binding.Code, binding.Sign, binding.GetDisplayName());

        private InputOverridesDto ToOverridesDto(string profilePath, InputActionOverridesProfile profile)
            => new(
                RelativeProfilePath(profilePath),
                File.Exists(profilePath),
                profile.Actions.Select(entry => new InputOverrideEntryDto(
                    entry.Name,
                    (entry.Bindings ?? new List<InputBinding>()).Select(ToBindingDto).ToArray())).ToArray());

        private static InputActionBinding Rebuild(
            InputActionBinding source,
            string? name = null,
            InputActionType? type = null,
            IEnumerable<InputBinding>? bindings = null,
            float? deadzone = null,
            bool? invert = null,
            float? sensitivity = null)
            => new(
                name ?? source.Name,
                type ?? source.Type,
                bindings ?? source.Bindings,
                deadzone ?? source.Deadzone,
                invert ?? source.Invert,
                sensitivity ?? source.Sensitivity);

        // ---- validation ----------------------------------------------------

        private static void ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("'name' cannot be blank.", nameof(name));
            }
        }

        private static InputBinding CreateBinding(BindingRequest request)
        {
            var sign = request.Sign < 0f ? -1f : 1f;
            var code = request.Code.Trim();
            if (code.Length == 0)
            {
                throw new ArgumentException("'binding.code' cannot be blank.", nameof(request));
            }

            switch (request.Device)
            {
                case InputDevice.Keyboard:
                    var key = ParseKeysName(code);
                    if (request.Modifiers.Count > 0)
                    {
                        return new InputBinding(
                            InputDevice.Keyboard,
                            key.ToString(),
                            sign,
                            request.Modifiers.Select(ParseKeysName).Distinct().ToList());
                    }

                    return new InputBinding(InputDevice.Keyboard, key.ToString(), sign);

                case InputDevice.Mouse:
                    if (request.Modifiers.Count > 0)
                    {
                        throw new ArgumentException("Mouse bindings cannot require modifier keys.", nameof(request));
                    }

                    var mouseCode = MouseCodes.FirstOrDefault(candidate
                        => string.Equals(candidate, code, StringComparison.OrdinalIgnoreCase));
                    if (mouseCode is null)
                    {
                        throw new ArgumentException(
                            $"Unknown mouse code '{code}'. Expected one of: {string.Join(", ", MouseCodes)}.", nameof(request));
                    }

                    return new InputBinding(InputDevice.Mouse, mouseCode, sign);

                default:
                    if (request.Modifiers.Count > 0)
                    {
                        throw new ArgumentException("Gamepad bindings cannot require modifier keys.", nameof(request));
                    }

                    return new InputBinding(InputDevice.Gamepad, ParseGamepadCode(code), sign);
            }
        }

        private static Keys ParseKeysName(string code)
        {
            if (code != nameof(Keys.None) && Enum.GetNames<Keys>().Contains(code, StringComparer.Ordinal))
            {
                return Enum.Parse<Keys>(code);
            }

            throw new ArgumentException($"Unknown keyboard code '{code}'. Expected a MonoGame Keys enum name.", nameof(code));
        }

        private static string ParseGamepadCode(string code)
        {
            if (code != nameof(Buttons.None) &&
                Enum.GetNames<Buttons>().Contains(code, StringComparer.Ordinal))
            {
                return Enum.Parse<Buttons>(code).ToString();
            }

            if (code.Length == 5 &&
                code.StartsWith("Axis", StringComparison.OrdinalIgnoreCase) &&
                code[4] is (>= '0' and <= '3'))
            {
                return $"Axis{code[4]}";
            }

            if (string.Equals(code, InputBinding.GamepadTriggerLeftCode, StringComparison.OrdinalIgnoreCase))
            {
                return InputBinding.GamepadTriggerLeftCode;
            }

            if (string.Equals(code, InputBinding.GamepadTriggerRightCode, StringComparison.OrdinalIgnoreCase))
            {
                return InputBinding.GamepadTriggerRightCode;
            }

            throw new ArgumentException(
                $"Unknown gamepad code '{code}'. Expected a MonoGame Buttons enum name, 'Axis0'..'Axis3', 'TriggerLeft' or 'TriggerRight'.",
                nameof(code));
        }

        private static bool SameBinding(InputBinding left, InputBinding right)
            => left.Device == right.Device &&
               string.Equals(left.Code, right.Code, StringComparison.OrdinalIgnoreCase) &&
               left.Sign.Equals(right.Sign) &&
               left.Modifiers.Count == right.Modifiers.Count &&
               left.Modifiers
                   .OrderBy(modifier => modifier.ToString(), StringComparer.Ordinal)
                   .SequenceEqual(
                       right.Modifiers.OrderBy(modifier => modifier.ToString(), StringComparer.Ordinal));

        // ---- path resolution -------------------------------------------------

        private string ResolveMapPath(string? configuredPath)
        {
            var configuredRoot = Path.GetFullPath(_session.RequireProjectRootPath());
            var root = CanonicalizeRoot(configuredRoot);
            var manifest = _session.RequireProjectManifest();
            var configuredContentRoot = Path.GetFullPath(ProjectLayout.GetContentPath(root, manifest));
            var contentRoot = CanonicalizeRoot(configuredContentRoot);
            RequireWithin(contentRoot, root, "project root");

            if (configuredPath is null)
            {
                var textualPath = Path.Combine(contentRoot, DefaultMapFileName);
                return CanonicalizeTarget(root, contentRoot, textualPath);
            }

            if (Path.IsPathRooted(configuredPath))
            {
                throw new ArgumentException(
                    $"Input action map path '{configuredPath}' must be project-relative.", "configPath");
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
                    $"Input action map path '{configuredPath}' cannot contain '.' or '..' traversal segments.",
                    "configPath");
            }

            var fullPath = Path.GetFullPath(Path.Combine(root, relative));
            return CanonicalizeTarget(root, contentRoot, fullPath);
        }

        private string ResolveOverridesPath()
        {
            var root = CanonicalizeRoot(Path.GetFullPath(_session.RequireProjectRootPath()));
            return InputActionOverrides.GetProfilePath(root);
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
                $"Input action map root link chain is too deep or cyclic: '{path}'.");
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
                    $"Input action map path '{candidate}' resolves outside the {boundary}.");
            }
        }

        private string RelativeMapPath(string fullPath)
        {
            var root = CanonicalizeRoot(Path.GetFullPath(_session.RequireProjectRootPath()));
            return Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        }

        private string RelativeProfilePath(string profilePath)
        {
            var root = CanonicalizeRoot(Path.GetFullPath(_session.RequireProjectRootPath()));
            return Path.GetRelativePath(root, profilePath).Replace('\\', '/');
        }
    }
}
