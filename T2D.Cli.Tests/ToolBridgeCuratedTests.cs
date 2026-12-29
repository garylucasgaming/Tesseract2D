using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using T2D.Cli;
using T2D.Cli.Mcp;
using Xunit;

namespace T2D.Cli.Tests;

/// <summary>
/// Curated-tool tests for <see cref="ToolBridge"/>: each tool group must send
/// the exact backing command id and input JSON the Editor.Backend command
/// registrations expect (verified against those registrations), plus the
/// gameevent_set composite's validation paths and the catalog-degradation
/// filter in <see cref="ToolCatalog"/>.
/// </summary>
public sealed class ToolBridgeCuratedTests
{
    private readonly record struct CapturedRequest(int Id, string Command, JsonElement Input);

    private static string UniquePipeName() => $"t2d-test-{Guid.NewGuid():N}";

    private static CapturedRequest ParseRequest(string requestLine)
    {
        using var document = JsonDocument.Parse(requestLine);
        var root = document.RootElement;
        var input = root.TryGetProperty("input", out var inputElement) && inputElement.ValueKind == JsonValueKind.Object
            ? inputElement.Clone()
            : JsonSerializer.SerializeToElement(new { });
        return new(root.GetProperty("id").GetInt32(), root.GetProperty("command").GetString()!, input);
    }

    /// <summary>Starts a fake bridge that records every request line and answers ok with the responder's output JSON.</summary>
    private static (string PipeName, FakeBridgeServer Server) StartCapturing(
        ConcurrentQueue<CapturedRequest> requests,
        Func<string, JsonElement, string> respond)
    {
        var pipeName = UniquePipeName();
        var server = FakeBridgeServer.Start(pipeName, requestLine =>
        {
            var request = ParseRequest(requestLine);
            requests.Enqueue(request);
            using var output = JsonDocument.Parse(respond(request.Command, request.Input));
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = request.Id,
                ["ok"] = true,
                ["output"] = output.RootElement,
            });
        });
        return (pipeName, server);
    }

    /// <summary>
    /// Like <see cref="StartCapturing"/>, but the responder returns the full
    /// response line (ok and error responses alike) so stale-catalog tests can
    /// replay CommandNotFound rejections.
    /// </summary>
    private static (string PipeName, FakeBridgeServer Server) StartRecording(
        ConcurrentQueue<CapturedRequest> requests,
        Func<CapturedRequest, string> respond)
    {
        var pipeName = UniquePipeName();
        var server = FakeBridgeServer.Start(pipeName, requestLine =>
        {
            var request = ParseRequest(requestLine);
            requests.Enqueue(request);
            return respond(request);
        });
        return (pipeName, server);
    }

    private static string OkLine(CapturedRequest request, string outputJson = "{}")
    {
        using var output = JsonDocument.Parse(outputJson);
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = request.Id,
            ["ok"] = true,
            ["output"] = output.RootElement,
        });
    }

    private static string ErrorLine(CapturedRequest request, string error, string message)
        => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = request.Id,
            ["ok"] = false,
            ["error"] = error,
            ["message"] = message,
        });

    /// <summary>Bare-array command.describe payload, exactly the shape the editor writes.</summary>
    private static string CatalogJson(params string[] ids)
        => JsonSerializer.Serialize(ids.Select(id => new
        {
            id,
            title = id,
            mutatesScene = false,
            undoable = false,
            requiresEditorMode = false,
            available = true,
            inputSchema = """{"type":"object"}""",
        }).ToArray());

    private static ToolBridge CreateBridge(string pipeName, CommandCatalogSnapshot? catalog)
        => new(new PipeClient(pipeName), catalog);

    private static CommandCatalogSnapshot Catalog(params string[] ids)
        => CommandCatalogSnapshot.Parse(Json.SerializeToElement(
            ids.Select(id => new
            {
                id,
                title = id,
                mutatesScene = false,
                undoable = false,
                requiresEditorMode = false,
                available = true,
                inputSchema = """{"type":"object"}""",
            }).ToArray()));

    private static string ResultText(CallToolResult result)
        => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static JsonElement ResultJson(CallToolResult result)
    {
        using var document = JsonDocument.Parse(ResultText(result));
        return document.RootElement.Clone();
    }

    private static CapturedRequest Take(ConcurrentQueue<CapturedRequest> requests)
    {
        Assert.True(requests.TryDequeue(out var request), "expected one more captured request");
        return request;
    }

    // ---------------------------------------------------------------------
    // editor_status (ISS-001 fix support): always-registered zero-side-effect
    // bridge/editor ping.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task EditorStatus_Offline_SucceedsWithEditorRunningFalseAndHint()
    {
        var bridge = CreateBridge(UniquePipeName(), catalog: null);

        var result = await bridge.EditorStatus();

        Assert.NotEqual(true, result.IsError);
        var status = ResultJson(result);
        Assert.False(status.GetProperty("editorRunning").GetBoolean());
        Assert.False(status.GetProperty("catalogLoaded").GetBoolean());
        Assert.False(status.GetProperty("clientConnected").GetBoolean());
        Assert.Contains("Start Tesseract2D", status.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task EditorStatus_Online_MergesTheEditorStatusOutput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => JsonSerializer.Serialize(new
        {
            editorRunning = true,
            projectOpen = true,
            projectRoot = @"D:\Projects\Demo",
            simulationMode = "Editor",
            dirty = false,
            registeredCommands = 229,
        }));
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, Catalog("editor.status"));

        var result = await bridge.EditorStatus();

        Assert.NotEqual(true, result.IsError);
        var request = Take(requests);
        Assert.Equal("editor.status", request.Command);
        var status = ResultJson(result);
        Assert.True(status.GetProperty("editorRunning").GetBoolean());
        Assert.True(status.GetProperty("clientConnected").GetBoolean());
        Assert.True(status.GetProperty("catalogLoaded").GetBoolean());
        Assert.True(status.GetProperty("projectOpen").GetBoolean());
        Assert.Equal(@"D:\Projects\Demo", status.GetProperty("projectRoot").GetString());
        Assert.Equal("Editor", status.GetProperty("simulationMode").GetString());
        Assert.Equal(229, status.GetProperty("registeredCommands").GetInt32());
    }

    [Fact]
    public async Task SpritesheetSave_DispatchesBackingCommandAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => """{"path":"Sprites/Hero.spritesheet"}""");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.SpritesheetSave("Hero", "textures/hero.png", 32, 32, spacing: 2, margin: 1);

        Assert.NotEqual(true, result.IsError);
        var request = requests.Single();
        Assert.Equal("spritesheet.save", request.Command);
        Assert.Equal("Hero", request.Input.GetProperty("name").GetString());
        Assert.Equal("textures/hero.png", request.Input.GetProperty("texturePath").GetString());
        Assert.Equal(32, request.Input.GetProperty("cellWidth").GetInt32());
        Assert.Equal(32, request.Input.GetProperty("cellHeight").GetInt32());
        Assert.Equal(2, request.Input.GetProperty("spacing").GetInt32());
        Assert.Equal(1, request.Input.GetProperty("margin").GetInt32());
    }

    [Fact]
    public async Task AnimTreeSave_DispatchesBackingCommandWithNestedArrays()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => """{"path":"Animations/Hero.animtree"}""");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var states = Json.SerializeToElement(new object[]
        {
            new { id = "Idle", animationId = "idle", fps = 12f, loop = true },
            new { id = "Run", animationId = "run" },
        });
        var transitions = Json.SerializeToElement(new object[]
        {
            new
            {
                fromStateId = "Idle",
                toStateId = "Run",
                trigger = "Go",
                conditions = new object[] { new { componentType = "EnemyBrain", propertyName = "Speed", @operator = ">", value = "0.5" } },
            },
        });
        var animations = Json.SerializeToElement(new object[]
        {
            new { id = "idle", sheetPath = "Sprites/Hero.spritesheet", frames = new[] { 0, 1, 2 }, fps = 12f, loop = true },
        });

        var result = await bridge.AnimTreeSave("Hero", "Idle", states, transitions, animations, relativePath: null);

        Assert.NotEqual(true, result.IsError);
        var request = requests.Single();
        Assert.Equal("animtree.save", request.Command);
        Assert.Equal("Hero", request.Input.GetProperty("name").GetString());
        Assert.Equal("Idle", request.Input.GetProperty("entryStateId").GetString());
        Assert.Equal(2, request.Input.GetProperty("states").GetArrayLength());
        Assert.Equal("Idle", request.Input.GetProperty("states")[0].GetProperty("id").GetString());
        Assert.Equal(1, request.Input.GetProperty("transitions").GetArrayLength());
        Assert.Equal("Go", request.Input.GetProperty("transitions")[0].GetProperty("trigger").GetString());
        Assert.Equal("EnemyBrain", request.Input.GetProperty("transitions")[0].GetProperty("conditions")[0].GetProperty("componentType").GetString());
        Assert.Equal(1, request.Input.GetProperty("animations").GetArrayLength());
        Assert.Equal(3, request.Input.GetProperty("animations")[0].GetProperty("frames").GetArrayLength());
        Assert.False(request.Input.TryGetProperty("relativePath", out _));
    }

    [Fact]
    public async Task TimelineSave_DispatchesBackingCommandWithChains()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => """{"path":"Timelines/Intro.timeline"}""");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var chains = Json.SerializeToElement(new object[]
        {
            new
            {
                name = "Intro",
                actions = new object[]
                {
                    new { type = "wait", seconds = 0.5f },
                    new { type = "event", targetGameObjectId = "e2", targetComponentTypeName = "Enemy", methodName = "OnSpotted" },
                },
            },
        });

        var result = await bridge.TimelineSave("Intro", chains, relativePath: null);

        Assert.NotEqual(true, result.IsError);
        var request = requests.Single();
        Assert.Equal("timeline.save", request.Command);
        Assert.Equal("Intro", request.Input.GetProperty("name").GetString());
        Assert.Equal(1, request.Input.GetProperty("chains").GetArrayLength());
        var actions = request.Input.GetProperty("chains")[0].GetProperty("actions");
        Assert.Equal(2, actions.GetArrayLength());
        Assert.Equal("wait", actions[0].GetProperty("type").GetString());
        Assert.Equal("OnSpotted", actions[1].GetProperty("methodName").GetString());
        Assert.False(request.Input.TryGetProperty("relativePath", out _));
    }

    [Fact]
    public async Task InputActionsAndBindings_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.InputActionAdd("Jump", "Button", configPath: null);
        var actionAdd = Take(requests);
        Assert.Equal("input.action.add", actionAdd.Command);
        Assert.Equal("Jump", actionAdd.Input.GetProperty("name").GetString());
        Assert.Equal("Button", actionAdd.Input.GetProperty("type").GetString());
        Assert.False(actionAdd.Input.TryGetProperty("configPath", out _));

        var modifiers = Json.SerializeToElement(new[] { "LeftControl" });
        await bridge.InputBindingAdd("Shoot", "Keyboard", "X", sign: 1f, modifiers, configPath: null);
        var bindingAdd = Take(requests);
        Assert.Equal("input.binding.add", bindingAdd.Command);
        Assert.Equal("Shoot", bindingAdd.Input.GetProperty("actionName").GetString());
        var binding = bindingAdd.Input.GetProperty("binding");
        Assert.Equal("Keyboard", binding.GetProperty("device").GetString());
        Assert.Equal("X", binding.GetProperty("code").GetString());
        Assert.Equal(1f, binding.GetProperty("sign").GetSingle());
        Assert.Equal("LeftControl", binding.GetProperty("modifiers")[0].GetString());

        await bridge.InputActionSetProperties("Jump", deadzone: null, invert: true, sensitivity: null, configPath: null);
        var setProperties = Take(requests);
        Assert.Equal("input.action.setProperties", setProperties.Command);
        Assert.Equal("Jump", setProperties.Input.GetProperty("name").GetString());
        Assert.True(setProperties.Input.GetProperty("invert").GetBoolean());
        Assert.False(setProperties.Input.TryGetProperty("deadzone", out _));
        Assert.False(setProperties.Input.TryGetProperty("sensitivity", out _));
        Assert.False(setProperties.Input.TryGetProperty("configPath", out _));
    }

    [Fact]
    public async Task GameEventSet_HappyPathValidatesThenAssemblesTriple()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var responses = new Dictionary<string, string>
        {
            ["property.get"] = """{"name":"OnPressed","kind":"gameEvent","methodChoices":["OnSpotted","OnHit"]}""",
            ["property.set"] = """{"value":"e2|Enemy|OnSpotted"}""",
        };
        var (pipeName, server) = StartCapturing(requests, (command, _) => responses[command]);
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.GameEventSet("e1", "InputActionComponent", "OnPressed", "e2", "Enemy", "OnSpotted", CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(2, requests.Count);
        var describe = Take(requests);
        Assert.Equal("property.get", describe.Command);
        Assert.Equal("e1", describe.Input.GetProperty("entityId").GetString());
        Assert.Equal("InputActionComponent", describe.Input.GetProperty("componentTypeName").GetString());
        Assert.Equal("OnPressed", describe.Input.GetProperty("propertyName").GetString());
        Assert.Equal("Enemy", describe.Input.GetProperty("gameEventComponentTypeName").GetString());

        var set = Take(requests);
        Assert.Equal("property.set", set.Command);
        Assert.Equal("e1", set.Input.GetProperty("entityId").GetString());
        Assert.Equal("InputActionComponent", set.Input.GetProperty("componentTypeName").GetString());
        Assert.Equal("OnPressed", set.Input.GetProperty("propertyName").GetString());
        Assert.Equal("e2|Enemy|OnSpotted", set.Input.GetProperty("rawValue").GetString());
    }

    [Fact]
    public async Task GameEventSet_UnknownMethod_ReturnsErrorWithValidChoices()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var responses = new Dictionary<string, string>
        {
            ["property.get"] = """{"name":"OnPressed","kind":"gameEvent","methodChoices":["OnSpotted","OnHit"]}""",
        };
        var (pipeName, server) = StartCapturing(requests, (command, _) => responses[command]);
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.GameEventSet("e1", "InputActionComponent", "OnPressed", "e2", "Enemy", "ShootPlayer", CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Single(requests);
        var text = ResultText(result);
        Assert.Contains("UnknownMethod", text);
        Assert.Contains("OnSpotted", text);
        Assert.Contains("OnHit", text);
        Assert.Contains("scripts_reload_types", text);
    }

    [Fact]
    public async Task ScenegraphAndScripts_DispatchBackingCommands()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.ScenegraphGet("e1", CancellationToken.None);
        await bridge.ScriptsReloadTypes(CancellationToken.None);

        var get = Take(requests);
        Assert.Equal("scenegraph.get", get.Command);
        Assert.Equal("e1", get.Input.GetProperty("id").GetString());

        var reload = Take(requests);
        Assert.Equal("scripts.reloadTypes", reload.Command);
        Assert.Equal(JsonValueKind.Object, reload.Input.ValueKind);
    }

    [Fact]
    public async Task SimulationTools_DispatchBackingCommands()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => """{"state":"playing"}""");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.SimulationPlay(CancellationToken.None);
        await bridge.SimulationStop(CancellationToken.None);

        Assert.Equal("simulation.play", Take(requests).Command);
        Assert.Equal("simulation.stop", Take(requests).Command);
    }

    [Fact]
    public async Task TestRunnerRun_OmitsOptionalConfiguration()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.TestRunnerRun("PhysicsTests", configuration: null);

        var request = requests.Single();
        Assert.Equal("testrunner.run", request.Command);
        Assert.Equal("PhysicsTests", request.Input.GetProperty("project").GetString());
        Assert.False(request.Input.TryGetProperty("configuration", out _));
    }

    // ---------------------------------------------------------------------
    // viewport_screenshot (Engine.Frontend/Host/ViewportScreenshotCommands.cs):
    // optional options record rides the command input; the default call keeps
    // the bare {} input the parameterless wrapper sent before the options.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ViewportScreenshot_Default_DispatchesBareCommandInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, Catalog("viewport.screenshot"));

        await bridge.ViewportScreenshot();

        var request = requests.Single();
        Assert.Equal("viewport.screenshot", request.Command);
        Assert.Equal(JsonValueKind.Object, request.Input.ValueKind);
        Assert.False(request.Input.TryGetProperty("scale", out _));
        Assert.False(request.Input.TryGetProperty("includeThumbnail", out _));
    }

    [Fact]
    public async Task ViewportScreenshot_Options_RideTheCommandInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, Catalog("viewport.screenshot"));

        await bridge.ViewportScreenshot(new ViewportScreenshotOptions(Scale: 0.5, IncludeThumbnail: true));

        var request = requests.Single();
        Assert.Equal("viewport.screenshot", request.Command);
        Assert.Equal(0.5, request.Input.GetProperty("scale").GetDouble());
        Assert.True(request.Input.GetProperty("includeThumbnail").GetBoolean());
    }

    [Fact]
    public async Task LifecycleAddSystem_DispatchesBackingCommandAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.LifecycleAddSystem("EnemyChaseSystem", CancellationToken.None);

        var request = requests.Single();
        Assert.Equal("lifecycle.addSystem", request.Command);
        Assert.Equal("EnemyChaseSystem", request.Input.GetProperty("typeName").GetString());
    }

    [Fact]
    public async Task FilesOps_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.FilesDelete("Sprites/Old.png", CancellationToken.None);
        var delete = Take(requests);
        Assert.Equal("files.delete", delete.Command);
        Assert.Equal("Sprites/Old.png", delete.Input.GetProperty("relativePath").GetString());

        await bridge.FilesRename("Sprites/Hero.png", "Player.png", CancellationToken.None);
        var rename = Take(requests);
        Assert.Equal("files.rename", rename.Command);
        Assert.Equal("Sprites/Hero.png", rename.Input.GetProperty("relativePath").GetString());
        Assert.Equal("Player.png", rename.Input.GetProperty("newName").GetString());

        await bridge.FilesImport("Sprites/Hero.png", "aGVsbG8=", CancellationToken.None);
        var import = Take(requests);
        Assert.Equal("files.import", import.Command);
        Assert.Equal("Sprites/Hero.png", import.Input.GetProperty("relativePath").GetString());
        Assert.Equal("aGVsbG8=", import.Input.GetProperty("contentBase64").GetString());

        await bridge.FilesPreview("Scenes/Level01.scene", CancellationToken.None);
        var preview = Take(requests);
        Assert.Equal("files.preview", preview.Command);
        Assert.Equal("Scenes/Level01.scene", preview.Input.GetProperty("relativePath").GetString());
    }

    [Fact]
    public async Task TilemapPainting_DispatchesBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.MapList(CancellationToken.None);
        Assert.Equal("map.list", Take(requests).Command);

        await bridge.MapSetActive("Level01", CancellationToken.None);
        var setActive = Take(requests);
        Assert.Equal("map.setActive", setActive.Command);
        Assert.Equal("Level01", setActive.Input.GetProperty("mapName").GetString());

        await bridge.MapTileValueSet(3, 7, 5, CancellationToken.None);
        var valueSet = Take(requests);
        Assert.Equal("map.tile.value.set", valueSet.Command);
        Assert.Equal(3, valueSet.Input.GetProperty("x").GetInt32());
        Assert.Equal(7, valueSet.Input.GetProperty("y").GetInt32());
        Assert.Equal(5, valueSet.Input.GetProperty("value").GetInt32());

        await bridge.MapTileTypeSet(4, "1b6e8f5a-0000-0000-0000-000000000001", CancellationToken.None);
        var typeSet = Take(requests);
        Assert.Equal("map.tile.type.set", typeSet.Command);
        Assert.Equal(4, typeSet.Input.GetProperty("tileIndex").GetInt32());
        Assert.Equal("1b6e8f5a-0000-0000-0000-000000000001", typeSet.Input.GetProperty("rowId").GetString());

        // rowId '' (unbind) must still be sent: the registration requires the key.
        await bridge.MapTileTypeSet(4, null, CancellationToken.None);
        var unbind = Take(requests);
        Assert.Equal(string.Empty, unbind.Input.GetProperty("rowId").GetString());

        var tags = Json.SerializeToElement(new[] { "grass" });
        await bridge.MapTileDataGet(3, 7, CancellationToken.None);
        var dataGet = Take(requests);
        Assert.Equal("map.tile.data.get", dataGet.Command);
        Assert.Equal(3, dataGet.Input.GetProperty("x").GetInt32());
        Assert.Equal(7, dataGet.Input.GetProperty("y").GetInt32());

        await bridge.MapTileDataSet(3, 7, tileType: null, hasCollider: true, tags: tags, tileEventTargetId: "e2", tileEventComponentType: "Enemy", tileEventMethod: "OnStepped");
        var dataSet = Take(requests);
        Assert.Equal("map.tile.data.set", dataSet.Command);
        Assert.Equal(3, dataSet.Input.GetProperty("x").GetInt32());
        Assert.Equal(7, dataSet.Input.GetProperty("y").GetInt32());
        Assert.True(dataSet.Input.GetProperty("hasCollider").GetBoolean());
        Assert.Equal("grass", dataSet.Input.GetProperty("tags")[0].GetString());
        Assert.Equal("e2", dataSet.Input.GetProperty("tileEventTargetId").GetString());
        Assert.Equal("Enemy", dataSet.Input.GetProperty("tileEventComponentType").GetString());
        Assert.Equal("OnStepped", dataSet.Input.GetProperty("tileEventMethod").GetString());
        Assert.False(dataSet.Input.TryGetProperty("tileType", out _));
    }

    [Fact]
    public async Task MapRulesets_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.MapRulesetGet(CancellationToken.None);
        Assert.Equal("map.ruleset.get", Take(requests).Command);

        await bridge.MapRulesetCreate("Terrain", CancellationToken.None);
        var create = Take(requests);
        Assert.Equal("map.ruleset.create", create.Command);
        Assert.Equal("Terrain", create.Input.GetProperty("name").GetString());

        await bridge.MapRulesetLoad("Rules/Terrain.tilerules.yaml", CancellationToken.None);
        var load = Take(requests);
        Assert.Equal("map.ruleset.load", load.Command);
        Assert.Equal("Rules/Terrain.tilerules.yaml", load.Input.GetProperty("path").GetString());

        await bridge.MapRulesetSet("Rules/Terrain.tilerules.yaml", CancellationToken.None);
        var set = Take(requests);
        Assert.Equal("map.ruleset.set", set.Command);
        Assert.Equal("Rules/Terrain.tilerules.yaml", set.Input.GetProperty("path").GetString());

        await bridge.MapRulesetSave(CancellationToken.None);
        Assert.Equal("map.ruleset.save", Take(requests).Command);

        await bridge.MapRulesetFamilyAdd("Grass", 1, matchMode: null);
        var familyAdd = Take(requests);
        Assert.Equal("map.ruleset.family.add", familyAdd.Command);
        Assert.Equal("Grass", familyAdd.Input.GetProperty("name").GetString());
        Assert.Equal(1, familyAdd.Input.GetProperty("customValue").GetInt32());
        Assert.False(familyAdd.Input.TryGetProperty("matchMode", out _));

        await bridge.MapRulesetFamilyRemove(1, CancellationToken.None);
        var familyRemove = Take(requests);
        Assert.Equal("map.ruleset.family.remove", familyRemove.Command);
        Assert.Equal(1, familyRemove.Input.GetProperty("customValue").GetInt32());

        await bridge.MapRulesetOverrideSet(1, 5, 12, CancellationToken.None);
        var overrideSet = Take(requests);
        Assert.Equal("map.ruleset.family.override.set", overrideSet.Command);
        Assert.Equal(1, overrideSet.Input.GetProperty("customValue").GetInt32());
        Assert.Equal(5, overrideSet.Input.GetProperty("neighborMask").GetInt32());
        Assert.Equal(12, overrideSet.Input.GetProperty("sheetTileIndex").GetInt32());

        await bridge.MapRulesetOverrideRemove(1, 5, CancellationToken.None);
        var overrideRemove = Take(requests);
        Assert.Equal("map.ruleset.family.override.remove", overrideRemove.Command);
        Assert.Equal(5, overrideRemove.Input.GetProperty("neighborMask").GetInt32());

        await bridge.MapRulesetVariantSet(1, 12, weight: 3);
        var variantSet = Take(requests);
        Assert.Equal("map.ruleset.family.variant.set", variantSet.Command);
        Assert.Equal(12, variantSet.Input.GetProperty("sheetTileIndex").GetInt32());
        Assert.Equal(3, variantSet.Input.GetProperty("weight").GetInt32());

        await bridge.MapRulesetVariantRemove(1, 12, CancellationToken.None);
        var variantRemove = Take(requests);
        Assert.Equal("map.ruleset.family.variant.remove", variantRemove.Command);
        Assert.Equal(12, variantRemove.Input.GetProperty("sheetTileIndex").GetInt32());

        var frames = Json.SerializeToElement(new[] { 10, 11, 12 });
        await bridge.MapRulesetAnimationSet(10, frames, fps: 12f, loop: false);
        var animationSet = Take(requests);
        Assert.Equal("map.ruleset.animation.set", animationSet.Command);
        Assert.Equal(10, animationSet.Input.GetProperty("sheetTileIndex").GetInt32());
        Assert.Equal(3, animationSet.Input.GetProperty("frames").GetArrayLength());
        Assert.Equal(10, animationSet.Input.GetProperty("frames")[0].GetInt32());
        Assert.Equal(12f, animationSet.Input.GetProperty("fps").GetSingle());
        Assert.False(animationSet.Input.GetProperty("loop").GetBoolean());

        await bridge.MapRulesetAnimationRemove(10, CancellationToken.None);
        var animationRemove = Take(requests);
        Assert.Equal("map.ruleset.animation.remove", animationRemove.Command);
        Assert.Equal(10, animationRemove.Input.GetProperty("sheetTileIndex").GetInt32());
    }

    [Fact]
    public async Task DatabaseTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.DatabaseList(CancellationToken.None);
        Assert.Equal("database.list", Take(requests).Command);

        await bridge.DatabaseGet("EnemyTypes", CancellationToken.None);
        var get = Take(requests);
        Assert.Equal("database.describe", get.Command);
        Assert.Equal("EnemyTypes", get.Input.GetProperty("databaseName").GetString());

        await bridge.DatabaseCreate("EnemyTypes", "TileDataComponent", CancellationToken.None);
        var create = Take(requests);
        Assert.Equal("database.create", create.Command);
        Assert.Equal("EnemyTypes", create.Input.GetProperty("name").GetString());
        Assert.Equal("TileDataComponent", create.Input.GetProperty("typeName").GetString());

        await bridge.DatabaseRowAdd("EnemyTypes", CancellationToken.None);
        var rowAdd = Take(requests);
        Assert.Equal("database.row.add", rowAdd.Command);
        Assert.Equal("EnemyTypes", rowAdd.Input.GetProperty("databaseName").GetString());

        await bridge.DatabaseRowSet("EnemyTypes", "9e2a3bd4-1f0b-4c8e-9f2a-6b1c5d7e0a31", "SpritePath", "hero");
        var rowSet = Take(requests);
        Assert.Equal("database.row.set", rowSet.Command);
        Assert.Equal("EnemyTypes", rowSet.Input.GetProperty("databaseName").GetString());
        Assert.Equal("9e2a3bd4-1f0b-4c8e-9f2a-6b1c5d7e0a31", rowSet.Input.GetProperty("assetId").GetString());
        Assert.Equal("SpritePath", rowSet.Input.GetProperty("fieldName").GetString());
        Assert.Equal("hero", rowSet.Input.GetProperty("rawValue").GetString());

        await bridge.DatabaseRowRemove("EnemyTypes", "9e2a3bd4-1f0b-4c8e-9f2a-6b1c5d7e0a31", CancellationToken.None);
        var rowRemove = Take(requests);
        Assert.Equal("database.row.remove", rowRemove.Command);
        Assert.Equal("EnemyTypes", rowRemove.Input.GetProperty("databaseName").GetString());
        Assert.Equal("9e2a3bd4-1f0b-4c8e-9f2a-6b1c5d7e0a31", rowRemove.Input.GetProperty("assetId").GetString());
    }

    /// <summary>
    /// The database curated specs bind the exact tool names / backing command
    /// ids the docs promise (doc 22 §6 Databases group), with the read-back
    /// pair read-only and no database_save spec (row mutations auto-save).
    /// </summary>
    [Fact]
    public void DatabaseTools_CuratedSpecsBindCommandsAndReadOnlyFlags()
    {
        var specs = ToolCatalog.Curated.Where(spec => spec.ToolName.StartsWith("database_", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
            new[]
            {
                ("database_list", "database.list", true),
                ("database_get", "database.describe", true),
                ("database_create", "database.create", false),
                ("database_row_add", "database.row.add", false),
                ("database_row_set", "database.row.set", false),
                ("database_row_remove", "database.row.remove", false),
            },
            specs.Select(spec => (spec.ToolName, spec.BackingCommandId!, spec.ReadOnly)).ToArray());
    }

    /// <summary>
    /// The scene curated specs bind the exact tool names / backing command ids
    /// the docs promise (doc 22 §6 Scenes group); scene_list is the only
    /// read-only one and scene.reload shares scene.activate's hard-reload
    /// semantics (unsaved editor state is discarded).
    /// </summary>
    [Fact]
    public void SceneTools_CuratedSpecsBindCommandsAndReadOnlyFlags()
    {
        var specs = ToolCatalog.Curated.Where(spec => spec.ToolName.StartsWith("scene_", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
            new[]
            {
                ("scene_list", "scene.list", true),
                ("scene_activate", "scene.activate", false),
                ("scene_save", "scene.save", false),
                ("scene_reload", "scene.reload", false),
                ("scene_create", "scene.create", false),
            },
            specs.Select(spec => (spec.ToolName, spec.BackingCommandId!, spec.ReadOnly)).ToArray());
    }

    [Fact]
    public async Task SceneTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.SceneList(CancellationToken.None);
        Assert.Equal("scene.list", Take(requests).Command);

        await bridge.SceneActivate("Scenes/Level01.scene", CancellationToken.None);
        var activate = Take(requests);
        Assert.Equal("scene.activate", activate.Command);
        Assert.Equal("Scenes/Level01.scene", activate.Input.GetProperty("scenePath").GetString());

        await bridge.SceneSave(CancellationToken.None);
        Assert.Equal("scene.save", Take(requests).Command);

        await bridge.SceneReload(CancellationToken.None);
        Assert.Equal("scene.reload", Take(requests).Command);
    }

    [Fact]
    public async Task GraphTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.GraphList(CancellationToken.None);
        Assert.Equal("graph.list", Take(requests).Command);

        await bridge.GraphGet("Graphs/dialogue/intro.graph", CancellationToken.None);
        var get = Take(requests);
        Assert.Equal("graph.get", get.Command);
        Assert.Equal("Graphs/dialogue/intro.graph", get.Input.GetProperty("path").GetString());

        await bridge.GraphNodeTypes(CancellationToken.None);
        Assert.Equal("graph.nodeTypes", Take(requests).Command);

        await bridge.GraphValidate("Graphs/dialogue/intro.graph", CancellationToken.None);
        var validate = Take(requests);
        Assert.Equal("graph.validate", validate.Command);
        Assert.Equal("Graphs/dialogue/intro.graph", validate.Input.GetProperty("path").GetString());

        var nodes = Json.SerializeToElement(new object?[]
        {
            new { id = "line1", type = "dialogue.line", x = 0f, y = 0f, properties = new { dataId = "hello" } },
            new { id = "end1", type = "dialogue.end", x = 200f, y = 0f },
        });
        var edges = Json.SerializeToElement(new[]
        {
            new { from = "line1.exec", to = "end1.exec" },
        });
        await bridge.GraphSave("intro", nodes, edges, databaseName: "DialogueLines", relativePath: "Graphs/dialogue/intro.graph");
        var save = Take(requests);
        Assert.Equal("graph.save", save.Command);
        Assert.Equal("intro", save.Input.GetProperty("name").GetString());
        Assert.Equal("DialogueLines", save.Input.GetProperty("databaseName").GetString());
        Assert.Equal("Graphs/dialogue/intro.graph", save.Input.GetProperty("relativePath").GetString());
        Assert.Equal("dialogue.line", save.Input.GetProperty("nodes")[0].GetProperty("type").GetString());
        Assert.Equal("hello", save.Input.GetProperty("nodes")[0].GetProperty("properties").GetProperty("dataId").GetString());
        Assert.Equal("line1.exec", save.Input.GetProperty("edges")[0].GetProperty("from").GetString());
        Assert.Equal("end1.exec", save.Input.GetProperty("edges")[0].GetProperty("to").GetString());

        await bridge.GraphSave("intro2", nodes, edges);
        var saveNew = Take(requests);
        Assert.Equal("graph.save", saveNew.Command);
        Assert.Equal("intro2", saveNew.Input.GetProperty("name").GetString());
        Assert.False(saveNew.Input.TryGetProperty("databaseName", out _));
        Assert.False(saveNew.Input.TryGetProperty("relativePath", out _));
    }

    /// <summary>
    /// The graph curated specs bind the exact tool names / backing command ids
    /// the docs promise (doc 22 §6 Graphs group): the read-back trio plus
    /// validation are read-only, and graph.save is the only writing tool.
    /// graph_node_types is extra palette discovery beyond the minimum set.
    /// </summary>
    [Fact]
    public void GraphTools_CuratedSpecsBindCommandsAndReadOnlyFlags()
    {
        var specs = ToolCatalog.Curated.Where(spec => spec.ToolName.StartsWith("graph_", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
            new[]
            {
                ("graph_list", "graph.list", true),
                ("graph_get", "graph.get", true),
                ("graph_node_types", "graph.nodeTypes", true),
                ("graph_validate", "graph.validate", true),
                ("graph_save", "graph.save", false),
            },
            specs.Select(spec => (spec.ToolName, spec.BackingCommandId!, spec.ReadOnly)).ToArray());
    }

    [Fact]
    public async Task DialogueTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.DialogueList(CancellationToken.None);
        Assert.Equal("dialogue.list", Take(requests).Command);

        var nodes = Json.SerializeToElement(new object?[]
        {
            new { id = "line1", type = "dialogue.line", x = 0f, y = 0f, properties = new { dataId = "8821a996-7f83-4762-b957-88877ca974d2" } },
            new { id = "end1", type = "dialogue.end", x = 480f, y = 0f },
        });
        var edges = Json.SerializeToElement(new[]
        {
            new { from = "line1.choice0", to = "end1.exec" },
        });
        await bridge.DialogueSave("intro", "DialogueLines", nodes, edges, relativePath: "Graphs/dialogue/intro.graph");
        var save = Take(requests);
        Assert.Equal("dialogue.save", save.Command);
        Assert.Equal("intro", save.Input.GetProperty("name").GetString());
        Assert.Equal("DialogueLines", save.Input.GetProperty("databaseName").GetString());
        Assert.Equal("Graphs/dialogue/intro.graph", save.Input.GetProperty("relativePath").GetString());
        Assert.Equal("dialogue.line", save.Input.GetProperty("nodes")[0].GetProperty("type").GetString());
        Assert.Equal("8821a996-7f83-4762-b957-88877ca974d2", save.Input.GetProperty("nodes")[0].GetProperty("properties").GetProperty("dataId").GetString());
        Assert.Equal("line1.choice0", save.Input.GetProperty("edges")[0].GetProperty("from").GetString());
        Assert.Equal("end1.exec", save.Input.GetProperty("edges")[0].GetProperty("to").GetString());

        await bridge.DialogueSave("intro2", "DialogueLines", nodes, edges);
        var saveNew = Take(requests);
        Assert.Equal("dialogue.save", saveNew.Command);
        Assert.Equal("intro2", saveNew.Input.GetProperty("name").GetString());
        Assert.False(saveNew.Input.TryGetProperty("relativePath", out _));
    }

    /// <summary>
    /// The dialogue curated specs bind the minimal hooked-surface subset
    /// (doc 22 §6 Graphs group): the list is read-only and dialogue.save is
    /// the only writing tool — the save path that bakes a line node's
    /// per-choice ports so curated graph_validate can accept choice edges.
    /// </summary>
    [Fact]
    public void DialogueTools_CuratedSpecsBindCommandsAndReadOnlyFlags()
    {
        var specs = ToolCatalog.Curated.Where(spec => spec.ToolName.StartsWith("dialogue_", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
            new[]
            {
                ("dialogue_list", "dialogue.list", true),
                ("dialogue_save", "dialogue.save", false),
            },
            specs.Select(spec => (spec.ToolName, spec.BackingCommandId!, spec.ReadOnly)).ToArray());
    }

    [Fact]
    public async Task ProjectTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var platforms = Json.SerializeToElement(new[] { "Desktop" });
        await bridge.ProjectCreate(@"D:\Projects", "MyGame", platforms);
        var create = Take(requests);
        Assert.Equal("project.create", create.Command);
        Assert.Equal(@"D:\Projects", create.Input.GetProperty("parentDirectory").GetString());
        Assert.Equal("MyGame", create.Input.GetProperty("projectName").GetString());
        Assert.Equal("Desktop", create.Input.GetProperty("targetPlatforms")[0].GetString());

        await bridge.ProjectClose(CancellationToken.None);
        Assert.Equal("project.close", Take(requests).Command);

        await bridge.ProjectManifestGet(CancellationToken.None);
        Assert.Equal("project.manifest.get", Take(requests).Command);

        var draft = Json.SerializeToElement(new { projectName = "MyGame", startupScene = "Scenes/Boot.scene" });
        await bridge.ProjectManifestSave(draft, CancellationToken.None);
        var manifestSave = Take(requests);
        Assert.Equal("project.manifest.save", manifestSave.Command);
        Assert.Equal("MyGame", manifestSave.Input.GetProperty("project").GetProperty("projectName").GetString());
        Assert.Equal("Scenes/Boot.scene", manifestSave.Input.GetProperty("project").GetProperty("startupScene").GetString());
    }

    [Fact]
    public async Task AudioTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.SongList(CancellationToken.None);
        Assert.Equal("song.list", Take(requests).Command);

        await bridge.SongCreate(CancellationToken.None);
        Assert.Equal("song.create", Take(requests).Command);

        var song = Json.SerializeToElement(new { tempoBpm = 120f, stepsPerBeat = 4, channels = new object[] { }, patterns = new object[] { } });
        await bridge.SongSave(song, path: null, name: "Theme");
        var songSave = Take(requests);
        Assert.Equal("song.save", songSave.Command);
        Assert.Equal(120f, songSave.Input.GetProperty("song").GetProperty("tempoBpm").GetSingle());
        Assert.Equal("Theme", songSave.Input.GetProperty("name").GetString());
        Assert.False(songSave.Input.TryGetProperty("path", out _));

        await bridge.SongExport(song, path: "Audio/Theme.song", name: null, channelIndex: null, loopCount: 2, sampleRate: 44100);
        var songExport = Take(requests);
        Assert.Equal("song.export", songExport.Command);
        Assert.Equal("Audio/Theme.song", songExport.Input.GetProperty("path").GetString());
        Assert.Equal(2, songExport.Input.GetProperty("loopCount").GetInt32());
        Assert.Equal(44100, songExport.Input.GetProperty("sampleRate").GetInt32());
        Assert.False(songExport.Input.TryGetProperty("channelIndex", out _));

        await bridge.MixerLoad(CancellationToken.None);
        Assert.Equal("mixer.load", Take(requests).Command);

        var mixer = Json.SerializeToElement(new { buses = new object[] { } });
        await bridge.MixerSave(mixer, path: "Audio/Default.mixer");
        var mixerSave = Take(requests);
        Assert.Equal("mixer.save", mixerSave.Command);
        Assert.Equal("Audio/Default.mixer", mixerSave.Input.GetProperty("path").GetString());
        Assert.Equal(JsonValueKind.Object, mixerSave.Input.GetProperty("mixer").ValueKind);
    }

    [Fact]
    public async Task HierarchyGet_DispatchesBackingCommandWithoutInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => """{"root":{}}""");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.HierarchyGet(CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        var request = requests.Single();
        Assert.Equal("hierarchy.refresh", request.Command);
        Assert.Equal(JsonValueKind.Object, request.Input.ValueKind);
    }

    [Fact]
    public void Build_FiltersCuratedToolsWhoseBackingCommandIsMissing()
    {
        using var client = new PipeClient(UniquePipeName());
        var withoutSpritesheet = new ToolBridge(client, Catalog("scene.list"));
        var withSpritesheet = new ToolBridge(client, Catalog("scene.list", "spritesheet.list"));

        var filtered = ToolCatalog.Build(withoutSpritesheet);
        var complete = ToolCatalog.Build(withSpritesheet);

        // Both builds share the same passthrough tools; the only difference is
        // the one curated tool backed by 'spritesheet.list'.
        Assert.Equal(filtered.Count + 1, complete.Count);
    }

    /// <summary>
    /// editor_status has no backing command filter: it must exist even when the
    /// startup catalog never loaded (that is exactly when agents need a ping).
    /// With a null catalog every backing-command-filtered curated tool drops,
    /// leaving exactly the three passthroughs plus editor_status.
    /// </summary>
    [Fact]
    public void Build_KeepsEditorStatusWithoutACatalog()
    {
        using var client = new PipeClient(UniquePipeName());
        var bridge = new ToolBridge(client, catalog: null);

        var tools = ToolCatalog.Build(bridge);

        Assert.Equal(4, tools.Count);
    }

    // ---------------------------------------------------------------------
    // Stale-catalog recovery: a server started before the editor (null or
    // stale snapshot) must re-probe lazily and recover the passthrough.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Dispatch_FromNullCatalog_ReprobesAndRecovers()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartRecording(requests, request => request.Command == "command.describe"
            ? OkLine(request, CatalogJson("scene.list", "entity.add"))
            : OkLine(request));
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);
        Assert.False(bridge.IsEditorReachable);

        var result = await bridge.Dispatch("scene.list", Json.SerializeToElement(new { }), CancellationToken.None);

        // The re-probe (command.describe) precedes the dispatch, and the cached
        // catalog now reports the command as available.
        Assert.NotEqual(true, result.IsError);
        Assert.Equal(new[] { "command.describe", "scene.list" }, requests.Select(r => r.Command).ToArray());
        Assert.True(bridge.IsCommandAvailable("scene.list"));
        Assert.True(bridge.IsEditorReachable);
    }

    [Fact]
    public async Task Dispatch_FromStaleCatalog_ReprobesAndRecovers()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartRecording(requests, request => request.Command == "command.describe"
            ? OkLine(request, CatalogJson("scene.list", "scene.save"))
            : OkLine(request));
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, Catalog("scene.list.old"));
        Assert.False(bridge.IsCommandAvailable("scene.save"));

        var result = await bridge.Dispatch("scene.save", Json.SerializeToElement(new { }), CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(new[] { "command.describe", "scene.save" }, requests.Select(r => r.Command).ToArray());
        Assert.True(bridge.IsCommandAvailable("scene.save"));
    }

    [Fact]
    public async Task Dispatch_UnknownIdAfterReprobe_FailsWithSuggestions_WithoutThrashing()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        // The editor stays up but genuinely never registers 'scene.list'.
        var (pipeName, server) = StartRecording(requests, request => request.Command == "command.describe"
            ? OkLine(request, CatalogJson("entity.add"))
            : OkLine(request));
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, Catalog("entity.list"));

        var results = new List<CallToolResult>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            results.Add(await bridge.Dispatch("scene.list", Json.SerializeToElement(new { }), CancellationToken.None));
        }

        // Every call fails, but only the first one re-probes: the cooldown
        // must keep the repeated failing calls off the pipe.
        Assert.All(results, result => Assert.True(result.IsError));
        Assert.Contains("CommandNotFound", ResultText(results[0]));
        Assert.Equal(1, requests.Count(r => r.Command == "command.describe"));
        Assert.DoesNotContain(requests, r => r.Command == "scene.list");
    }

    [Fact]
    public async Task Dispatch_EditorRejectedKnownId_RetriesOnceAfterReprobe()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var dispatches = 0;
        var (pipeName, server) = StartRecording(requests, request =>
        {
            if (request.Command != "scene.list")
            {
                return OkLine(request, CatalogJson("scene.list"));
            }

            return ++dispatches == 1
                ? ErrorLine(request, "CommandNotFound", "Unknown command id 'scene.list'.")
                : OkLine(request);
        });
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.Dispatch("scene.list", Json.SerializeToElement(new { }), CancellationToken.None);

        // With no snapshot the pre-dispatch validation re-probes first; the
        // editor's own CommandNotFound then triggers the single retry (the
        // cooldown correctly blocks a second re-probe right after the first).
        Assert.NotEqual(true, result.IsError);
        Assert.Equal(new[] { "command.describe", "scene.list", "scene.list" }, requests.Select(r => r.Command).ToArray());
        Assert.True(bridge.IsCommandAvailable("scene.list"));
    }

    [Fact]
    public async Task Batch_FromNullCatalog_ReprobesToNativeBatch()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartRecording(requests, request => request.Command == "command.describe"
            ? OkLine(request, CatalogJson("command.batch", "entity.add"))
            : OkLine(request));
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var requestsJson = Json.SerializeToElement(new object[] { new { command = "entity.add", input = new { name = "Goblin" } } });
        var result = await bridge.Batch(requestsJson, CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(new[] { "command.describe", "command.batch" }, requests.Select(r => r.Command).ToArray());
        Assert.True(bridge.IsCommandAvailable("command.batch"));
    }

    [Fact]
    public async Task CommandDescribe_RefreshesCachedCatalog()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartRecording(requests, request => OkLine(request, CatalogJson("scene.list")));
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.CommandDescribeTool(prefix: null, CancellationToken.None);

        // command_describe already reads the live catalog; it must also sync
        // the cache the curated-filter and dispatch validation read.
        Assert.NotEqual(true, result.IsError);
        Assert.True(bridge.IsCommandAvailable("scene.list"));
        Assert.True(bridge.IsEditorReachable);
        Assert.Single(requests);
    }

    [Fact]
    public async Task CuratedRun_EditorRejectedKnownId_RetriesOnceAfterReprobe()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var dispatches = 0;
        var (pipeName, server) = StartRecording(requests, request =>
        {
            if (request.Command != "simulation.play")
            {
                return OkLine(request, CatalogJson("simulation.play"));
            }

            return ++dispatches == 1
                ? ErrorLine(request, "CommandNotFound", "Unknown command id 'simulation.play'.")
                : OkLine(request, """{"state":"playing"}""");
        });
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        var result = await bridge.SimulationPlay(CancellationToken.None);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(new[] { "simulation.play", "command.describe", "simulation.play" }, requests.Select(r => r.Command).ToArray());
        Assert.True(bridge.IsCommandAvailable("simulation.play"));
    }

    /// <summary>
    /// The pixel-art curated specs bind the exact tool names / backing command
    /// ids the docs promise (doc 22 §Pixel art); list/get/info/validate are
    /// read-only — the asset-file mutations (create/save/patches/export/
    /// preview/savePalette) are not.
    /// </summary>
    [Fact]
    public void PixelArtTools_CuratedSpecsBindCommandsAndReadOnlyFlags()
    {
        var specs = ToolCatalog.Curated.Where(spec => spec.ToolName.StartsWith("pixelart_", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
            new[]
            {
                ("pixelart_list", "pixelart.list", true),
                ("pixelart_get", "pixelart.get", true),
                ("pixelart_info", "pixelart.info", true),
                ("pixelart_create", "pixelart.create", false),
                ("pixelart_save", "pixelart.save", false),
                ("pixelart_validate", "pixelart.validate", true),
                ("pixelart_patch_cell", "pixelart.patchCell", false),
                ("pixelart_patch_tile", "pixelart.patchTile", false),
                ("pixelart_patch_animation", "pixelart.patchAnimation", false),
                ("pixelart_patch_palette", "pixelart.patchPalette", false),
                ("pixelart_export_png", "pixelart.exportPng", false),
                ("pixelart_render_preview", "pixelart.renderPreview", false),
                ("pixelart_save_palette", "pixelart.savePalette", false),
            },
            specs.Select(spec => (spec.ToolName, spec.BackingCommandId!, spec.ReadOnly)).ToArray());
    }

    [Fact]
    public async Task PixelArtTools_DispatchBackingCommandsAndInput()
    {
        var requests = new ConcurrentQueue<CapturedRequest>();
        var (pipeName, server) = StartCapturing(requests, (_, _) => "{}");
        using var serverLifetime = server;
        var bridge = CreateBridge(pipeName, catalog: null);

        await bridge.PixelArtList(CancellationToken.None);
        Assert.Equal("pixelart.list", Take(requests).Command);

        await bridge.PixelArtGet("Content/Assets/PixelArt/Slime.pxgrid.yaml", CancellationToken.None);
        var get = Take(requests);
        Assert.Equal("pixelart.get", get.Command);
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", get.Input.GetProperty("relativePath").GetString());

        await bridge.PixelArtInfo("Content/Assets/PixelArt/Slime.pxgrid.yaml", CancellationToken.None);
        var info = Take(requests);
        Assert.Equal("pixelart.info", info.Command);
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", info.Input.GetProperty("relativePath").GetString());

        await bridge.PixelArtCreate("Slime", 8, 8, 4, 2, CancellationToken.None);
        var create = Take(requests);
        Assert.Equal("pixelart.create", create.Command);
        Assert.Equal("Slime", create.Input.GetProperty("name").GetString());
        Assert.Equal(8, create.Input.GetProperty("cellWidth").GetInt32());
        Assert.Equal(8, create.Input.GetProperty("cellHeight").GetInt32());
        Assert.Equal(4, create.Input.GetProperty("cols").GetInt32());
        Assert.Equal(2, create.Input.GetProperty("rows").GetInt32());

        var document = Json.SerializeToElement(new
        {
            format = "pixelgrid.v1",
            name = "Slime",
            cellSize = new[] { 8, 8 },
            palette = new { a = "#FF0000", b = (string?)null },
            cells = new[] { new { id = 0, rows = new[] { "a.", ".a" } } },
        });
        await bridge.PixelArtSave("Content/Assets/PixelArt/Slime.pxgrid.yaml", document, CancellationToken.None);
        var save = Take(requests);
        Assert.Equal("pixelart.save", save.Command);
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", save.Input.GetProperty("relativePath").GetString());
        Assert.Equal("Slime", save.Input.GetProperty("document").GetProperty("name").GetString());
        Assert.Equal("#FF0000", save.Input.GetProperty("document").GetProperty("palette").GetProperty("a").GetString());

        await bridge.PixelArtValidate(document, CancellationToken.None);
        var validate = Take(requests);
        Assert.Equal("pixelart.validate", validate.Command);
        Assert.Equal("Slime", validate.Input.GetProperty("document").GetProperty("name").GetString());

        var rows = Json.SerializeToElement(new[] { "aa", ".." });
        await bridge.PixelArtPatchCell("Content/Assets/PixelArt/Slime.pxgrid.yaml", 0, rows, createIfMissing: true, CancellationToken.None);
        var patchCell = Take(requests);
        Assert.Equal("pixelart.patchCell", patchCell.Command);
        Assert.Equal(0, patchCell.Input.GetProperty("cellId").GetInt32());
        Assert.Equal("aa", patchCell.Input.GetProperty("rows")[0].GetString());
        Assert.True(patchCell.Input.GetProperty("createIfMissing").GetBoolean());

        var size = Json.SerializeToElement(new[] { 16, 8 });
        await bridge.PixelArtPatchTile("Content/Assets/PixelArt/Slime.pxgrid.yaml", "moss_top", rows, size, createIfMissing: false, CancellationToken.None);
        var patchTile = Take(requests);
        Assert.Equal("pixelart.patchTile", patchTile.Command);
        Assert.Equal("moss_top", patchTile.Input.GetProperty("tileId").GetString());
        Assert.Equal(16, patchTile.Input.GetProperty("size")[0].GetInt32());
        Assert.False(patchTile.Input.GetProperty("createIfMissing").GetBoolean());

        var range = Json.SerializeToElement(new[] { 0, 1 });
        var frames = Json.SerializeToElement(new[] { 0, 2 });
        await bridge.PixelArtPatchAnimation("Content/Assets/PixelArt/Slime.pxgrid.yaml", "walk", range, frames, 12, null, "ping_pong", CancellationToken.None);
        var patchAnimation = Take(requests);
        Assert.Equal("pixelart.patchAnimation", patchAnimation.Command);
        Assert.Equal("walk", patchAnimation.Input.GetProperty("name").GetString());
        Assert.Equal(1, patchAnimation.Input.GetProperty("range")[1].GetInt32());
        Assert.Equal(2, patchAnimation.Input.GetProperty("frames")[1].GetInt32());
        Assert.Equal(12, patchAnimation.Input.GetProperty("fps").GetDouble());
        Assert.False(patchAnimation.Input.TryGetProperty("frameMs", out _));
        Assert.Equal("ping_pong", patchAnimation.Input.GetProperty("loop").GetString());

        await bridge.PixelArtPatchPalette("Content/Assets/PixelArt/Slime.pxgrid.yaml", addToken: "r", addHex: "#FF0000", setToken: "a", setHex: "#00FF00", removeToken: "b", CancellationToken.None);
        var patchPalette = Take(requests);
        Assert.Equal("pixelart.patchPalette", patchPalette.Command);
        Assert.Equal("r", patchPalette.Input.GetProperty("add").GetProperty("token").GetString());
        Assert.Equal("#FF0000", patchPalette.Input.GetProperty("add").GetProperty("hex").GetString());
        Assert.Equal("#00FF00", patchPalette.Input.GetProperty("set").GetProperty("hex").GetString());
        Assert.Equal("b", patchPalette.Input.GetProperty("remove").GetString());

        await bridge.PixelArtExportPng("Content/Assets/PixelArt/Slime.pxgrid.yaml", "sheet", "Content/Textures/Slime.png", cellId: null, strip: "grid", gridColumns: 4, CancellationToken.None);
        var export = Take(requests);
        Assert.Equal("pixelart.exportPng", export.Command);
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", export.Input.GetProperty("sourceRelativePath").GetString());
        Assert.Equal("sheet", export.Input.GetProperty("kind").GetString());
        Assert.Equal("Content/Textures/Slime.png", export.Input.GetProperty("targetRelativePath").GetString());
        Assert.Equal("grid", export.Input.GetProperty("strip").GetString());
        Assert.Equal(4, export.Input.GetProperty("gridColumns").GetInt32());
        Assert.False(export.Input.TryGetProperty("cellId", out _));

        var frameIndex = Json.SerializeToElement(new { name = "walk", frameIndex = 2 });
        await bridge.PixelArtRenderPreview("Content/Assets/PixelArt/Slime.pxgrid.yaml", cellId: 1, tileId: null, animationName: "walk", animationFrameIndex: 2, cancellation: CancellationToken.None);
        var preview = Take(requests);
        Assert.Equal("pixelart.renderPreview", preview.Command);
        Assert.Equal(1, preview.Input.GetProperty("cellId").GetInt32());
        Assert.Equal("walk", preview.Input.GetProperty("animation").GetProperty("name").GetString());
        Assert.Equal(2, preview.Input.GetProperty("animation").GetProperty("frameIndex").GetInt32());
        Assert.False(preview.Input.TryGetProperty("tilemap", out _));
        Assert.False(preview.Input.TryGetProperty("targetRelativePath", out _));

        await bridge.PixelArtRenderPreview("Content/Assets/PixelArt/Slime.pxgrid.yaml", cellId: null, tileId: null, animationName: null, tilemap: true, targetRelativePath: "Content/Preview/slime.png", cancellation: CancellationToken.None);
        var previewTilemap = Take(requests);
        Assert.Equal("pixelart.renderPreview", previewTilemap.Command);
        Assert.True(previewTilemap.Input.GetProperty("tilemap").GetBoolean());
        Assert.Equal("Content/Preview/slime.png", previewTilemap.Input.GetProperty("targetRelativePath").GetString());
        Assert.False(previewTilemap.Input.TryGetProperty("cellId", out _));

        var colors = Json.SerializeToElement(new[] { "#1A1C2C", "#5D275D" });
        await bridge.PixelArtSavePalette("Sunset", colors, CancellationToken.None);
        var savePalette = Take(requests);
        Assert.Equal("pixelart.savePalette", savePalette.Command);
        Assert.Equal("Sunset", savePalette.Input.GetProperty("name").GetString());
        Assert.Equal("#5D275D", savePalette.Input.GetProperty("colors")[1].GetString());
    }
}
