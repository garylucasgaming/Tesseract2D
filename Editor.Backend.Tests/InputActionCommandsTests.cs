using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Input;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the Input Actions tool backend. The commands read and write
/// the engine's runtime map <c>Content/GameplayInput.inputactions</c> through
/// <c>GameplayInputActionMapSerializer</c> (v2 YAML, v1 files load and upgrade on
/// save) and the user override profile at <c>Config/InputActionOverrides.yaml</c>.
/// The DTO boundary carries strings/numbers/lists only; every mutation is verified
/// by re-reading the file from disk.
/// </summary>
public sealed class InputActionCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string MapRelativePath = "Content/GameplayInput.inputactions";

    private static readonly string[] CommandIds =
    {
        "input.actions.list",
        "input.action.add",
        "input.action.remove",
        "input.action.rename",
        "input.action.setType",
        "input.action.setProperties",
        "input.binding.add",
        "input.binding.remove",
        "input.overrides.get",
        "input.overrides.clear",
        "input.monitor.poll",
    };

    private static readonly JsonSerializerOptions DtoOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _root;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly EventBus _eventBus;
    private readonly CommandDispatcher _dispatcher;

    public InputActionCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-input-actions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        WriteMinimalProject(_root);

        var settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _session = new EditorSceneSession(settings);
        _session.OpenProject(ProjectInfo(_root));
        _catalog = new CommandCatalog();
        InputActionCommands.Register(_catalog, _session);
        _eventBus = new EventBus();
        _dispatcher = new CommandDispatcher(
            _catalog,
            _eventBus,
            new DirtyState(_eventBus),
            new UndoStack());
    }

    public void Dispose()
    {
        _session.Clear();
        TryDelete(_root);
    }

    [Fact]
    public async Task ListOnMissingFileReturnsEmptyMapWithProjectRelativePath()
    {
        var result = await Dispatch("input.actions.list", new { });

        Assert.True(result.Success, ErrorMessage(result));
        var dto = ReadList(result);
        Assert.Equal(MapRelativePath, dto.ConfigPath);
        Assert.Empty(dto.Actions);
        Assert.Empty(dto.Conflicts);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task AddActionWritesVersion2YamlAndIsVerifiedByReread()
    {
        var result = await Dispatch("input.action.add", new { name = "Jump", type = "Button" });
        Assert.True(result.Success, ErrorMessage(result));

        var fullPath = Path.Combine(_root, MapRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath));
        var map = GameplayInputActionMapSerializer.Load(fullPath);
        var action = Assert.Single(map.Actions);
        Assert.Equal("Jump", action.Name);
        Assert.Equal(InputActionType.Button, action.Type);

        var dto = ReadList(result);
        var listed = Assert.Single(dto.Actions);
        Assert.Equal("Jump", listed.Name);
        Assert.Equal("Button", listed.Type);
        Assert.Empty(listed.Bindings);
    }

    [Fact]
    public async Task AddRejectsCaseInsensitiveDuplicateNames()
    {
        await Dispatch("input.action.add", new { name = "Jump" });
        var before = ReadList(await Dispatch("input.actions.list", new { })).Actions;

        var result = await Dispatch("input.action.add", new { name = "jump" });

        Assert.False(result.Success);
        Assert.Contains("already exists", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Fingerprint(before), Fingerprint(ReadList(await Dispatch("input.actions.list", new { })).Actions));
    }

    [Fact]
    public async Task RenameKeepsBindingsAndProperties()
    {
        await Dispatch("input.action.add", new { name = "Horizontal", type = "Axis" });
        await Dispatch("input.binding.add", new
        {
            actionName = "Horizontal",
            binding = new { device = "Gamepad", code = "Axis0", sign = 1f, modifiers = Array.Empty<string>() },
        });

        var result = await Dispatch("input.action.rename", new { from = "Horizontal", to = "MoveX" });
        Assert.True(result.Success, ErrorMessage(result));

        var listed = ReadList(result).Actions.Single(action => action.Name == "MoveX");
        var binding = Assert.Single(listed.Bindings);
        Assert.Equal("Gamepad", binding.Device);
        Assert.Equal("Axis0", binding.Code);
        Assert.Equal("Left Stick Right", binding.Label);
        Assert.Equal("Gamepad:Axis0+", binding.Compact);
        Assert.Empty(ReadList(await Dispatch("input.actions.list", new { })).Actions
            .Where(action => action.Name == "Horizontal"));
    }

    [Fact]
    public async Task SetTypeAndPropertiesPersistThroughTheSerializer()
    {
        await Dispatch("input.action.add", new { name = "Look" });

        var type = await Dispatch("input.action.setType", new { name = "Look", type = "Axis" });
        Assert.True(type.Success, ErrorMessage(type));
        var props = await Dispatch("input.action.setProperties", new
        {
            name = "Look",
            deadzone = 0.3f,
            invert = true,
            sensitivity = 2.5f,
        });
        Assert.True(props.Success, ErrorMessage(props));

        var fullPath = Path.Combine(_root, MapRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var action = GameplayInputActionMapSerializer.Load(fullPath).Actions.Single();
        Assert.Equal(InputActionType.Axis, action.Type);
        Assert.Equal(0.3f, action.Deadzone, 3);
        Assert.True(action.Invert);
        Assert.Equal(2.5f, action.Sensitivity, 3);

        var listed = ReadList(props).Actions.Single();
        Assert.Equal("Axis", listed.Type);
        Assert.True(listed.Invert);
        Assert.Equal(2.5f, listed.Sensitivity, 3);
    }

    [Theory]
    [InlineData(1.2f)]
    [InlineData(-0.1f)]
    public async Task SetPropertiesRejectsOutOfRangeDeadzones(float deadzone)
    {
        await Dispatch("input.action.add", new { name = "Look" });
        var before = ReadList(await Dispatch("input.actions.list", new { })).Actions;

        var result = await Dispatch("input.action.setProperties", new { name = "Look", deadzone });

        Assert.False(result.Success);
        Assert.Contains("deadzone", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Fingerprint(before), Fingerprint(ReadList(await Dispatch("input.actions.list", new { })).Actions));
    }

    [Fact]
    public async Task AddBindingValidatesStructuredDtoAndWritesEngineShape()
    {
        await Dispatch("input.action.add", new { name = "Fire" });

        var result = await Dispatch("input.binding.add", new
        {
            actionName = "Fire",
            binding = new
            {
                device = "Keyboard",
                code = "X",
                sign = 1f,
                modifiers = new[] { "LeftControl" },
            },
        });
        Assert.True(result.Success, ErrorMessage(result));

        var binding = ReadList(result).Actions.Single().Bindings.Single();
        Assert.Equal("Keyboard", binding.Device);
        Assert.Equal("X", binding.Code);
        Assert.Equal(new[] { "LeftControl" }, binding.Modifiers);
        Assert.Equal("Ctrl + X", binding.Label);
        Assert.Equal("Keyboard:LeftControl+X", binding.Compact);

        var fullPath = Path.Combine(_root, MapRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var engineBinding = GameplayInputActionMapSerializer.Load(fullPath).Actions.Single().Bindings.Single();
        Assert.Equal(InputDevice.Keyboard, engineBinding.Device);
        Assert.Equal(Keys.X, engineBinding.KeyboardKey);
        Assert.Equal(new[] { Keys.LeftControl }, engineBinding.Modifiers);
    }

    [Fact]
    public async Task AddBindingSupportsSignedGamepadAxisAndMouseCodes()
    {
        await Dispatch("input.action.add", new { name = "Move" });

        var left = await Dispatch("input.binding.add", new
        {
            actionName = "Move",
            binding = new { device = "Gamepad", code = "Axis0", sign = -1f, modifiers = Array.Empty<string>() },
        });
        Assert.True(left.Success, ErrorMessage(left));
        var right = await Dispatch("input.binding.add", new
        {
            actionName = "Move",
            binding = new { device = "Gamepad", code = "TriggerRight", sign = 1f, modifiers = Array.Empty<string>() },
        });
        Assert.True(right.Success, ErrorMessage(right));
        var mouse = await Dispatch("input.binding.add", new
        {
            actionName = "Move",
            binding = new { device = "Mouse", code = "DeltaX", sign = 1f, modifiers = Array.Empty<string>() },
        });
        Assert.True(mouse.Success, ErrorMessage(mouse));

        var bindings = ReadList(mouse).Actions.Single().Bindings;
        Assert.Equal(new[] { "Left Stick Left", "Right Trigger", "Mouse Delta X" }, bindings.Select(binding => binding.Label).ToArray());
        Assert.Equal(new[] { "Gamepad:Axis0-", "Gamepad:TriggerRight+", "Mouse:DeltaX+" }, bindings.Select(binding => binding.Compact).ToArray());
    }

    [Fact]
    public async Task AddBindingRejectsDuplicatesUnknownCodesAndMisplacedModifiers()
    {
        await Dispatch("input.action.add", new { name = "Fire" });
        await Dispatch("input.binding.add", new
        {
            actionName = "Fire",
            binding = new { device = "Keyboard", code = "X", sign = 1f, modifiers = Array.Empty<string>() },
        });
        var before = ReadList(await Dispatch("input.actions.list", new { })).Actions;

        var failures = new[]
        {
            (Input: (object)new { actionName = "Fire", binding = (object)new { device = "Keyboard", code = "X", sign = 1f, modifiers = Array.Empty<string>() } }, Detail: "already binds"),
            (Input: (object)new { actionName = "Fire", binding = (object)new { device = "Keyboard", code = "NotAKey", sign = 1f, modifiers = Array.Empty<string>() } }, Detail: "NotAKey"),
            (Input: (object)new { actionName = "Fire", binding = (object)new { device = "Keyboard", code = "3", sign = 1f, modifiers = Array.Empty<string>() } }, Detail: "3"),
            (Input: (object)new { actionName = "Fire", binding = (object)new { device = "Gamepad", code = "Axis9", sign = 1f, modifiers = Array.Empty<string>() } }, Detail: "Axis9"),
            (Input: (object)new { actionName = "Fire", binding = (object)new { device = "Mouse", code = "Wheel", sign = 1f, modifiers = Array.Empty<string>() } }, Detail: "Wheel"),
            (Input: (object)new { actionName = "Fire", binding = (object)new { device = "Mouse", code = "Left", sign = 1f, modifiers = new[] { "LeftControl" } } }, Detail: "modifier"),
            (Input: (object)new { actionName = "Missing", binding = (object)new { device = "Keyboard", code = "X", sign = 1f, modifiers = Array.Empty<string>() } }, Detail: "Missing"),
        };

        foreach (var (input, detail) in failures)
        {
            var result = await Dispatch("input.binding.add", input);
            Assert.False(result.Success, $"Expected '{detail}' failure.");
            Assert.Contains(detail, ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Fingerprint(before), Fingerprint(ReadList(await Dispatch("input.actions.list", new { })).Actions));
        }
    }

    [Fact]
    public async Task RemoveBindingRemovesTheExactStructuredMatch()
    {
        await Dispatch("input.action.add", new { name = "Move" });
        await Dispatch("input.binding.add", new
        {
            actionName = "Move",
            binding = new { device = "Gamepad", code = "Axis0", sign = -1f, modifiers = Array.Empty<string>() },
        });

        var result = await Dispatch("input.binding.remove", new
        {
            actionName = "Move",
            binding = new { device = "Gamepad", code = "Axis0", sign = -1f, modifiers = Array.Empty<string>() },
        });
        Assert.True(result.Success, ErrorMessage(result));
        Assert.Empty(ReadList(result).Actions.Single().Bindings);

        var missing = await Dispatch("input.binding.remove", new
        {
            actionName = "Move",
            binding = new { device = "Gamepad", code = "Axis0", sign = 1f, modifiers = Array.Empty<string>() },
        });
        Assert.False(missing.Success);
        Assert.Contains("has no binding", ErrorMessage(missing), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ListReportsCrossActionBindingConflicts()
    {
        await Dispatch("input.action.add", new { name = "Fire" });
        await Dispatch("input.action.add", new { name = "Alt" });
        await Dispatch("input.binding.add", new
        {
            actionName = "Fire",
            binding = new { device = "Keyboard", code = "Space", sign = 1f, modifiers = Array.Empty<string>() },
        });
        await Dispatch("input.binding.add", new
        {
            actionName = "Alt",
            binding = new { device = "Keyboard", code = "Space", sign = 1f, modifiers = Array.Empty<string>() },
        });

        var dto = ReadList(await Dispatch("input.actions.list", new { }));
        var conflict = Assert.Single(dto.Conflicts);
        Assert.Equal("Keyboard:Space", conflict.Binding);
        Assert.Equal(new[] { "Fire", "Alt" }, conflict.Actions);
    }

    [Fact]
    public async Task LegacyVersion1FilesLoadAndUpgradeToVersion2OnFirstEdit()
    {
        var fullPath = Path.Combine(_root, MapRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllTextAsync(fullPath, """
            Version: 1
            Actions:
            - Name: Legacy
              Keys:
              - D1
              Buttons:
              - A
            """);

        var listed = ReadList(await Dispatch("input.actions.list", new { }));
        var legacy = Assert.Single(listed.Actions);
        Assert.Equal("Legacy", legacy.Name);
        Assert.Equal(
            new[] { "D1", "Gamepad A" },
            legacy.Bindings.Select(binding => binding.Label).ToArray());

        var result = await Dispatch("input.action.add", new { name = "New" });
        Assert.True(result.Success, ErrorMessage(result));
        var text = await File.ReadAllTextAsync(fullPath);
        Assert.Contains("Version: 2", text, StringComparison.Ordinal);

        var reloaded = ReadList(await Dispatch("input.actions.list", new { }));
        Assert.Equal(new[] { "Legacy", "New" }, reloaded.Actions.Select(action => action.Name).ToArray());
        var legacyReloaded = reloaded.Actions.Single(action => action.Name == "Legacy");
        Assert.Equal(2, legacyReloaded.Bindings.Count);
    }

    [Fact]
    public async Task RemoveAndAddRoundTripThroughFreshService()
    {
        await Dispatch("input.action.add", new { name = "Jump" });
        await Dispatch("input.binding.add", new
        {
            actionName = "Jump",
            binding = new { device = "Keyboard", code = "Space", sign = 1f, modifiers = Array.Empty<string>() },
        });

        var (_, dispatcher) = CreateFreshDispatcher(_root);
        var reloaded = ReadList(await dispatcher.DispatchAsync(
            new CommandRequest("input.actions.list", JsonSerializer.SerializeToElement(new { }))));
        var action = Assert.Single(reloaded.Actions);
        Assert.Equal("Jump", action.Name);
        Assert.Equal("Space", action.Bindings.Single().Label);

        var removed = await dispatcher.DispatchAsync(
            new CommandRequest("input.action.remove", JsonSerializer.SerializeToElement(new { name = "Jump" })));
        Assert.True(removed.Success, ErrorMessage(removed));
        Assert.Empty(ReadList(await dispatcher.DispatchAsync(
            new CommandRequest("input.actions.list", JsonSerializer.SerializeToElement(new { })))).Actions);
    }

    [Fact]
    public async Task OverridesGetClearAndPerActionClearRoundTrip()
    {
        var missing = await Dispatch("input.overrides.get", new { });
        Assert.True(missing.Success, ErrorMessage(missing));
        var emptyDto = ReadOverrides(missing);
        Assert.False(emptyDto.Exists);
        Assert.Equal("Config/InputActionOverrides.yaml", emptyDto.ProfilePath);

        var profilePath = Path.Combine(_root, "Config", "InputActionOverrides.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(profilePath)!);
        var profile = new InputActionOverridesProfile();
        profile.Actions.Add(new InputActionOverrideEntry
        {
            Name = "Jump",
            Bindings = new List<InputBinding> { new(InputDevice.Keyboard, Keys.Space.ToString(), 1f) },
        });
        InputActionOverrides.Save(profile, profilePath);

        var listed = ReadOverrides(await Dispatch("input.overrides.get", new { }));
        Assert.True(listed.Exists);
        var entry = Assert.Single(listed.Actions);
        Assert.Equal("Jump", entry.Name);
        Assert.Equal("Space", entry.Bindings.Single().Label);

        var clearedOne = await Dispatch("input.overrides.clear", new { actionName = "jump" });
        Assert.True(clearedOne.Success, ErrorMessage(clearedOne));
        Assert.False(File.Exists(profilePath));

        InputActionOverrides.Save(profile, profilePath);
        var clearedAll = await Dispatch("input.overrides.clear", new { });
        Assert.True(clearedAll.Success, ErrorMessage(clearedAll));
        Assert.False(File.Exists(profilePath));
        Assert.False(ReadOverrides(clearedAll).Exists);
    }

    [Fact]
    public async Task PollReturnsMonitorStateWithoutRequiringASession()
    {
        var result = await Dispatch("input.monitor.poll", new { });

        Assert.True(result.Success, ErrorMessage(result));
        var dto = ReadMonitor(result);
        Assert.False(dto.Gamepad.Connected);
        Assert.Empty(dto.Gamepad.Buttons);
        Assert.Empty(dto.PressedActions);
        Assert.Null(dto.Activity);
    }

    [Fact]
    public async Task RootedTraversalAndDotConfigPathsAreRejected()
    {
        var invalidPaths = new[]
        {
            "../Outside.inputactions",
            "Content/../Outside.inputactions",
            Path.Combine(_root, "Outside.inputactions"),
            "Content/./GameplayInput.inputactions",
        };

        foreach (var invalidPath in invalidPaths)
        {
            var result = await Dispatch("input.actions.list", new { configPath = invalidPath });
            Assert.False(result.Success);
            Assert.NotNull(result.Error);
            var message = ErrorMessage(result);
            Assert.True(
                message.Contains("project-relative", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("traversal", StringComparison.OrdinalIgnoreCase),
                $"Unreadable config path error for '{invalidPath}': {message}");
        }
    }

    [Fact]
    public async Task ExplicitProjectRelativeConfigPathStaysInsideContentRoot()
    {
        const string customPath = "Content/Custom/GameplayInput.inputactions";
        var listed = await Dispatch("input.actions.list", new { configPath = customPath });
        Assert.True(listed.Success, ErrorMessage(listed));
        Assert.Equal(customPath, ReadList(listed).ConfigPath);

        var added = await Dispatch("input.action.add", new { name = "Solo", configPath = customPath });
        Assert.True(added.Success, ErrorMessage(added));
        Assert.True(File.Exists(Path.Combine(_root, customPath.Replace('/', Path.DirectorySeparatorChar))));
        Assert.False(File.Exists(Path.Combine(_root, MapRelativePath.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public async Task CommandCatalogRegistersExactlyTheRuntimeMapCommands()
    {
        var catalog = new CommandCatalog();
        InputActionCommands.Register(catalog, _session);
        var descriptions = (await catalog.DescribeAsync()).ToDictionary(description => description.Id);

        Assert.Equal(CommandIds.OrderBy(id => id, StringComparer.Ordinal), descriptions.Keys.OrderBy(id => id, StringComparer.Ordinal));
        foreach (var id in CommandIds)
        {
            Assert.False(descriptions[id].Undoable);
            Assert.False(descriptions[id].MutatesScene);
            Assert.Empty(descriptions[id].EmittedEvents);
        }

        Assert.Contains("input:read", descriptions["input.actions.list"].Permissions);
        Assert.Contains("input:read", descriptions["input.monitor.poll"].Permissions);
        Assert.Contains("input:read", descriptions["input.overrides.get"].Permissions);
        Assert.Contains("input:write", descriptions["input.action.add"].Permissions);
        Assert.Contains("input:write", descriptions["input.binding.remove"].Permissions);
        Assert.Contains("input:write", descriptions["input.overrides.clear"].Permissions);
        Assert.Contains("actionName", descriptions["input.binding.add"].InputSchema.GetProperty("required").EnumerateArray()
            .Select(element => element.GetString()));
    }

    [Fact]
    public async Task BindingCommandsDeclareInnerBindingObjectShape()
    {
        var catalog = new CommandCatalog();
        InputActionCommands.Register(catalog, _session);
        var descriptions = (await catalog.DescribeAsync()).ToDictionary(description => description.Id);

        foreach (var id in new[] { "input.binding.add", "input.binding.remove" })
        {
            var binding = descriptions[id].InputSchema.GetProperty("properties").GetProperty("binding");
            Assert.Equal("object", binding.GetProperty("type").GetString());

            var inner = binding.GetProperty("properties");
            Assert.Equal(
                new[] { "Keyboard", "Mouse", "Gamepad" },
                inner.GetProperty("device").GetProperty("enum").EnumerateArray()
                    .Select(element => element.GetString()).ToArray());
            Assert.Equal("string", inner.GetProperty("code").GetProperty("type").GetString());
            Assert.Equal("number", inner.GetProperty("sign").GetProperty("type").GetString());
            var modifiers = inner.GetProperty("modifiers");
            Assert.Equal("array", modifiers.GetProperty("type").GetString());
            Assert.Equal("string", modifiers.GetProperty("items").GetProperty("type").GetString());

            Assert.Equal(
                new[] { "device", "code" },
                binding.GetProperty("required").EnumerateArray().Select(element => element.GetString()).ToArray());
        }
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    /// <summary>
    /// The DTO records hold IReadOnlyList members, which compare by reference;
    /// tests compare scalar fingerprints instead.
    /// </summary>
    private static string Fingerprint(InputActionDto action)
        => string.Join("|",
            action.Name,
            action.Type,
            action.Deadzone,
            action.Invert,
            action.Sensitivity,
            string.Join(";", action.Bindings.Select(binding =>
                $"{binding.Device}:{binding.Code}:{binding.Sign}:{binding.Compact}:{binding.Label}:{string.Join(",", binding.Modifiers)}")));

    private static string[] Fingerprint(IEnumerable<InputActionDto> actions)
        => actions.Select(Fingerprint).ToArray();

    private static InputActionListDto ReadList(CommandResult result)        => result.Output.Deserialize<InputActionListDto>(DtoOptions)
           ?? throw new InvalidOperationException("Input actions output was empty.");

    private static InputOverridesDto ReadOverrides(CommandResult result)
        => result.Output.Deserialize<InputOverridesDto>(DtoOptions)
           ?? throw new InvalidOperationException("Input overrides output was empty.");

    private static InputMonitorDto ReadMonitor(CommandResult result)
        => result.Output.Deserialize<InputMonitorDto>(DtoOptions)
           ?? throw new InvalidOperationException("Input monitor output was empty.");

    private static string ErrorMessage(CommandResult result)
    {
        var payload = result.Events.FirstOrDefault()?.Payload;
        if (payload is not JsonElement element || element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("message", out var message))
        {
            return result.Error ?? "No readable error was provided.";
        }

        return message.GetString() ?? result.Error ?? "No readable error was provided.";
    }

    private static (EditorSceneSession Session, CommandDispatcher Dispatcher) CreateFreshDispatcher(
        string root,
        Func<string, string?>? resolveLinkTarget = null)
    {
        var settings = new UserSettingsService(Path.Combine(root, "settings.json"));
        var session = new EditorSceneSession(settings);
        session.OpenProject(ProjectInfo(root));
        var catalog = new CommandCatalog();
        InputActionCommands.Register(catalog, session, resolveLinkTarget);
        var dispatcher = new CommandDispatcher(
            catalog,
            new EventBus(),
            new DirtyState(new EventBus()),
            new UndoStack());
        return (session, dispatcher);
    }

    private static ProjectInfoDto ProjectInfo(string root)
        => new(root, "InputActions", "1.0.0", "1", ScenePath, new[] { ScenePath }, new[] { "Desktop" });

    private static void WriteMinimalProject(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Content"));
        File.WriteAllText(Path.Combine(root, "Content", "ProjectManifest.db"), "{}\n");

        var context = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "InputActions",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("Root", 0f, 0f);
        var scenePath = Path.Combine(root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(scenePath)!);
        SceneSerializer.SaveScene(scene, scenePath);
    }

    private static void TryDelete(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
