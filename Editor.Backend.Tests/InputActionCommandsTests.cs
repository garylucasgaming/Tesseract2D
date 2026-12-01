using System.Security.Cryptography;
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
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the editor-owned input-action metadata tool. The DTO
/// boundary contains only names, bindings, scopes, and a project-relative config
/// path; no InputManager, Keys instance, GameManager, or live engine object is
/// exposed. The commands never alter input behavior.
/// </summary>
public sealed class InputActionCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string ConfigRelativePath = "Content/InputActions.json";

    private static readonly string[] CommandIds =
    {
        "input.actions.list",
        "input.action.set",
        "input.actions.save",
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
    public async Task ListReturnsSeededEditorActionsAndProjectRelativeConfigPath()
    {
        var result = await Dispatch("input.actions.list", new { });

        Assert.True(result.Success, ErrorMessage(result));
        var dto = ReadList(result);
        Assert.Equal(ConfigRelativePath, dto.ConfigPath);
        var fullPath = Path.GetFullPath(Path.Combine(_root, dto.ConfigPath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.StartsWith(Path.TrimEndingDirectorySeparator(_root) + Path.DirectorySeparatorChar, fullPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            new[]
            {
                new InputActionDto("Translate", "D1", "Editor"),
                new InputActionDto("Scale", "D2", "Editor"),
                new InputActionDto("Size", "D3", "Editor"),
                new InputActionDto("TilePaint", "D4", "Editor"),
            },
            dto.Actions);
        Assert.DoesNotContain(dto.Actions, action => action.Scope == "Gameplay");
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task SetUpdatesOnlyExistingNamedActionAndPreservesScope()
    {
        var result = await Dispatch("input.action.set", new
        {
            actionName = "Translate",
            binding = "D5",
            scope = "Editor",
        });

        Assert.True(result.Success, ErrorMessage(result));
        var actions = ReadList(result).Actions;
        Assert.Equal(
            new InputActionDto("Translate", "D5", "Editor"),
            actions.Single(action => action.Name == "Translate"));
        Assert.Equal(
            new[]
            {
                new InputActionDto("Scale", "D2", "Editor"),
                new InputActionDto("Size", "D3", "Editor"),
                new InputActionDto("TilePaint", "D4", "Editor"),
            },
            actions.Where(action => action.Name != "Translate").ToArray());
        Assert.Equal(actions, ReadList(await Dispatch("input.actions.list", new { })).Actions);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task SaveRoundTripsNamesBindingsAndScopesThroughFreshService()
    {
        var set = await Dispatch("input.action.set", new
        {
            actionName = "TilePaint",
            binding = "F5",
            scope = "Editor",
        });
        Assert.True(set.Success, ErrorMessage(set));

        var saved = await Dispatch("input.actions.save", new { });
        Assert.True(saved.Success, ErrorMessage(saved));
        Assert.Equal(ConfigRelativePath, ReadList(saved).ConfigPath);

        var configPath = Path.Combine(_root, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(configPath));
        using var document = JsonDocument.Parse(File.ReadAllText(configPath));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
        var onDisk = document.RootElement.GetProperty("actions").EnumerateArray()
            .Select(action => new InputActionDto(
                action.GetProperty("name").GetString()!,
                action.GetProperty("binding").GetString()!,
                action.GetProperty("scope").GetString()!))
            .ToArray();
        Assert.Equal(ReadList(saved).Actions, onDisk);

        var (_, freshDispatcher) = CreateFreshDispatcher(_root);
        var reloaded = ReadList(await freshDispatcher.DispatchAsync(
            new CommandRequest("input.actions.list", JsonSerializer.SerializeToElement(new { }))));
        Assert.Equal(onDisk, reloaded.Actions);
        Assert.Equal(ConfigRelativePath, reloaded.ConfigPath);
    }

    [Fact]
    public async Task SetRejectsDuplicateBindingWithinSameScope()
    {
        var before = ReadList(await Dispatch("input.actions.list", new { })).Actions;
        var result = await Dispatch("input.action.set", new
        {
            actionName = "Translate",
            binding = "D2",
            scope = "Editor",
        });

        Assert.False(result.Success);
        Assert.Contains("D2", ErrorMessage(result), StringComparison.Ordinal);
        Assert.Contains("duplicate", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, ReadList(await Dispatch("input.actions.list", new { })).Actions);
    }

    [Fact]
    public async Task SetAllowsSameBindingInDifferentScope()
    {
        var configPath = Path.Combine(_root, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        File.WriteAllText(configPath, """
            {
              "version": 1,
              "actions": [
                { "name": "Translate", "binding": "D1", "scope": "Editor" },
                { "name": "MoveForward", "binding": "D1", "scope": "Gameplay" }
              ]
            }
            """);

        // The new service instance must load the on-disk config rather than reseeding.
        var (_, dispatcher) = CreateFreshDispatcher(_root);
        Task<CommandResult> Set(string actionName, string binding, string scope)
            => dispatcher.DispatchAsync(new CommandRequest(
                "input.action.set",
                JsonSerializer.SerializeToElement(new { actionName, binding, scope })));

        var gameplaySameValue = await Set("MoveForward", "D1", "Gameplay");
        Assert.True(gameplaySameValue.Success, ErrorMessage(gameplaySameValue));

        var editorChange = await Set("Translate", "D5", "Editor");
        Assert.True(editorChange.Success, ErrorMessage(editorChange));

        var gameplayChange = await Set("MoveForward", "D5", "Gameplay");
        Assert.True(gameplayChange.Success, ErrorMessage(gameplayChange));

        var actions = ReadList(await dispatcher.DispatchAsync(
            new CommandRequest("input.actions.list", JsonSerializer.SerializeToElement(new { })))).Actions;
        Assert.Equal(new InputActionDto("Translate", "D5", "Editor"), actions.Single(a => a.Name == "Translate"));
        Assert.Equal(new InputActionDto("MoveForward", "D5", "Gameplay"), actions.Single(a => a.Name == "MoveForward"));
    }

    [Theory]
    [InlineData("DoesNotExist", "D5", "Editor", "DoesNotExist")]
    [InlineData("Translate", "", "Editor", "binding")]
    [InlineData("Translate", "NotAKey", "Editor", "NotAKey")]
    [InlineData("Translate", "12", "Editor", "12")]
    [InlineData("Translate", "D5", "Runtime", "Runtime")]
    public async Task SetRejectsUnknownActionInvalidBindingAndUnknownScopeWithReadableErrors(
        string actionName,
        string binding,
        string scope,
        string expectedDetail)
    {
        var before = ReadList(await Dispatch("input.actions.list", new { })).Actions;
        var result = await Dispatch("input.action.set", new { actionName, binding, scope });

        Assert.False(result.Success);
        Assert.Contains(expectedDetail, ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, ReadList(await Dispatch("input.actions.list", new { })).Actions);
    }

    [Fact]
    public async Task CommandCatalogRegistersExactlyThreeNonMutatingReadOnlyMetadataCommands()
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
        Assert.Contains("input:write", descriptions["input.action.set"].Permissions);
        Assert.Contains("input:write", descriptions["input.actions.save"].Permissions);
        Assert.Contains("actionName", descriptions["input.action.set"].InputSchema.GetProperty("required").EnumerateArray()
            .Select(element => element.GetString()));
        Assert.Equal("object", descriptions["input.actions.save"].InputSchema.GetProperty("type").GetString());
    }

    [Fact]
    public async Task SaveDoesNotMutateCopiedAuthorFixtureOrItsOriginalFiles()
    {
        var source = AuthorFixtureSource();
        var sourceSnapshot = Snapshot(source);
        var copyRoot = Path.Combine(Path.GetTempPath(), $"t2d-input-actions-copy-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(copyRoot);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var target = Path.Combine(copyRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }

            WriteMinimalProject(copyRoot);
            var (_, dispatcher) = CreateFreshDispatcher(copyRoot);
            var result = await dispatcher.DispatchAsync(new CommandRequest(
                "input.actions.save", JsonSerializer.SerializeToElement(new { })));
            Assert.True(result.Success, ErrorMessage(result));
            Assert.True(File.Exists(Path.Combine(copyRoot, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar))));
            Assert.False(File.Exists(Path.Combine(source, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar))));
            Assert.Equal(sourceSnapshot, Snapshot(source));
        }
        finally
        {
            TryDelete(copyRoot);
        }
    }

    [Fact]
    public async Task ConfigPathFallsBackInsideProjectWhenManifestContentRootEscapes()
    {
        File.WriteAllText(Path.Combine(_root, "Content", "ProjectManifest.db"), """
            { "content": { "contentRoot": "../Outside" } }
            """);

        var result = await Dispatch("input.actions.list", new { });

        Assert.True(result.Success, ErrorMessage(result));
        var configPath = ReadList(result).ConfigPath;
        var fullPath = Path.GetFullPath(Path.Combine(_root, configPath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(ConfigRelativePath, configPath);
        Assert.StartsWith(Path.TrimEndingDirectorySeparator(_root) + Path.DirectorySeparatorChar, fullPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExplicitProjectRelativeConfigPathRoundTripsInsideContentRoot()
    {
        const string customPath = "Content/CustomInputActions.json";
        var listed = await Dispatch("input.actions.list", new { configPath = customPath });
        Assert.True(listed.Success, ErrorMessage(listed));
        Assert.Equal(customPath, ReadList(listed).ConfigPath);

        var saved = await Dispatch("input.actions.save", new { configPath = customPath });
        Assert.True(saved.Success, ErrorMessage(saved));
        Assert.Equal(customPath, ReadList(saved).ConfigPath);
        Assert.True(File.Exists(Path.Combine(_root, customPath.Replace('/', Path.DirectorySeparatorChar))));
        Assert.False(File.Exists(Path.Combine(_root, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public async Task RootedAndTraversalConfigPathsAreRejectedWithReadableErrors()
    {
        var invalidPaths = new[]
        {
            "../Outside.json",
            "Content/../Outside.json",
            Path.Combine(_root, "Outside.json"),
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
    public async Task IntermediateLinkEscapingContentRootIsRejectedBeforeWrite()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"t2d-input-actions-outside-{Guid.NewGuid():N}");
        var linkedDirectory = Path.Combine(_root, "Content", "Linked");
        var outsideTarget = Path.Combine(outside, "Linked");
        try
        {
            var (_, dispatcher) = CreateFreshDispatcher(_root, MapLink(linkedDirectory, outsideTarget));
            var result = await dispatcher.DispatchAsync(new CommandRequest(
                "input.actions.save",
                JsonSerializer.SerializeToElement(new { configPath = "Content/Linked/InputActions.json" })));

            AssertOnlyCommandFailed(result);
            Assert.Contains("outside", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(outside));
            Assert.False(File.Exists(Path.Combine(linkedDirectory, "InputActions.json")));
        }
        finally
        {
            TryDelete(outside);
        }
    }

    [Fact]
    public async Task FinalEntryLinkEscapingContentRootIsRejectedBeforeWrite()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"t2d-input-actions-outside-{Guid.NewGuid():N}");
        var linkedFile = Path.Combine(_root, "Content", "InputActions.json");
        var outsideTarget = Path.Combine(outside, "InputActions.json");
        try
        {
            var (_, dispatcher) = CreateFreshDispatcher(_root, MapLink(linkedFile, outsideTarget));
            var result = await dispatcher.DispatchAsync(new CommandRequest(
                "input.actions.save",
                JsonSerializer.SerializeToElement(new { })));

            AssertOnlyCommandFailed(result);
            Assert.Contains("outside", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outsideTarget));
            Assert.False(File.Exists(linkedFile));
        }
        finally
        {
            TryDelete(outside);
        }
    }

    [Fact]
    public async Task LinkedProjectRootUsesCanonicalRootForConfigResolution()
    {
        var linkRoot = Path.Combine(Path.GetTempPath(), $"t2d-input-actions-linkroot-{Guid.NewGuid():N}");
        WriteMinimalProject(linkRoot);
        try
        {
            var (_, dispatcher) = CreateFreshDispatcher(linkRoot, MapLink(linkRoot, _root));
            var result = await dispatcher.DispatchAsync(new CommandRequest(
                "input.actions.save",
                JsonSerializer.SerializeToElement(new { })));

            Assert.True(result.Success, ErrorMessage(result));
            Assert.Equal(ConfigRelativePath, ReadList(result).ConfigPath);
            Assert.True(File.Exists(Path.Combine(_root, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar))));
            Assert.False(File.Exists(Path.Combine(linkRoot, ConfigRelativePath.Replace('/', Path.DirectorySeparatorChar))));
        }
        finally
        {
            TryDelete(linkRoot);
        }
    }

    [Fact]
    public async Task LinkedContentRootEscapingProjectIsRejectedBeforeWrite()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"t2d-input-actions-outside-{Guid.NewGuid():N}");
        var linkedContent = Path.Combine(_root, "Content");
        var outsideTarget = Path.Combine(outside, "Content");
        try
        {
            var (_, dispatcher) = CreateFreshDispatcher(_root, MapLink(linkedContent, outsideTarget));
            var result = await dispatcher.DispatchAsync(new CommandRequest(
                "input.actions.save",
                JsonSerializer.SerializeToElement(new { })));

            AssertOnlyCommandFailed(result);
            Assert.Contains("outside", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(outside));
            Assert.False(File.Exists(Path.Combine(linkedContent, "InputActions.json")));
        }
        finally
        {
            TryDelete(outside);
        }
    }

    [Fact]
    public async Task InRootConfigPathStillWorksWithResolverSeam()
    {
        var (_, dispatcher) = CreateFreshDispatcher(_root, _ => null);
        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "input.actions.save",
            JsonSerializer.SerializeToElement(new { configPath = "Content/Nested/InputActions.json" })));

        Assert.True(result.Success, ErrorMessage(result));
        Assert.Equal("Content/Nested/InputActions.json", ReadList(result).ConfigPath);
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Nested", "InputActions.json")));
    }

    [Fact]
    public async Task DotSegmentsAreRejected()
    {
        var result = await Dispatch("input.actions.list", new { configPath = "Content/./InputActions.json" });

        Assert.False(result.Success);
        Assert.Contains("traversal", ErrorMessage(result), StringComparison.OrdinalIgnoreCase);
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static InputActionListDto ReadList(CommandResult result)
        => result.Output.Deserialize<InputActionListDto>(DtoOptions)
           ?? throw new InvalidOperationException("Input actions output was empty.");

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

    private static void AssertOnlyCommandFailed(CommandResult result)
    {
        Assert.False(result.Success);
        Assert.Single(result.Events);
        Assert.Equal(EditorEventTypes.CommandFailed, result.Events[0].Type);
    }

    private static Func<string, string?> MapLink(string link, string target)
        => path => PathEquals(path, link) ? target : null;

    private static bool PathEquals(string left, string right)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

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

    private static string AuthorFixtureSource()
    {
        var authorFixture = Path.Combine(
            Path.GetPathRoot(AppContext.BaseDirectory)!,
            "GameDevelopment",
            "TestFolderEngine",
            "supernewtest");
        if (Directory.Exists(authorFixture))
        {
            return authorFixture;
        }

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var portable = Path.Combine(root!.FullName, "Engine.Tests", "TestContent", "Fonts");
        Assert.True(Directory.Exists(portable), $"No input-actions fixture source at {authorFixture} or {portable}.");
        return portable;
    }

    private static Dictionary<string, string> Snapshot(string root)
        => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetRelativePath(root, path).Replace('\\', '/'),
                path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
                StringComparer.Ordinal);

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
