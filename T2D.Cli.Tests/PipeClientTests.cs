using System.Text.Json;
using Xunit;

namespace T2D.Cli.Tests;

/// <summary>
/// Protocol round-trip tests for <see cref="PipeClient"/> against an in-proc
/// fake bridge server that mirrors the editor's framing
/// (Editor.Backend/Ai/AiCommandHost.cs: line-in → line-out, UTF-8).
/// </summary>
public sealed class PipeClientTests
{
    private static string UniquePipeName() => $"t2d-test-{Guid.NewGuid():N}";

    private static string RequestEcho(string requestLine)
    {
        using var document = JsonDocument.Parse(requestLine);
        var root = document.RootElement;
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = root.GetProperty("id").GetInt32(),
            ["ok"] = true,
            ["output"] = JsonSerializer.SerializeToElement(new { echoedCommand = root.GetProperty("command").GetString() }),
        });
    }

    private static string RequestId(string requestLine)
    {
        using var document = JsonDocument.Parse(requestLine);
        return document.RootElement.GetProperty("id").GetInt32().ToString();
    }

    [Fact]
    public async Task RoundTrip_CorrelatesIds_AndParsesOkOutput()
    {
        var pipeName = UniquePipeName();
        using var server = FakeBridgeServer.Start(pipeName, RequestEcho);
        using var client = new PipeClient(pipeName);

        var first = await client.RequestAsync("scene.list", "{}");
        Assert.True(first.Ok);
        Assert.Equal(1, first.Id);
        Assert.Null(first.Error);
        Assert.NotNull(first.Output);
        Assert.Equal("scene.list", first.Output!.Value.GetProperty("echoedCommand").GetString());

        var second = await client.RequestAsync("entity.add", """{"name":"Goblin"}""");
        Assert.True(second.Ok);
        Assert.Equal(2, second.Id);
        Assert.Equal("entity.add", second.Output!.Value.GetProperty("echoedCommand").GetString());
    }

    [Fact]
    public async Task ErrorResponse_ParsesErrorCodeAndMessage()
    {
        var pipeName = UniquePipeName();
        using var server = FakeBridgeServer.Start(pipeName, requestLine =>
        {
            var id = RequestId(requestLine);
            return $$"""{"id":{{id}},"ok":false,"error":"CommandNotFound","message":"Unknown command id 'nope.nothing'."}""";
        });
        using var client = new PipeClient(pipeName);

        var response = await client.RequestAsync("nope.nothing", "{}");

        Assert.False(response.Ok);
        Assert.Null(response.Output);
        Assert.Equal("CommandNotFound", response.Error);
        Assert.Equal("Unknown command id 'nope.nothing'.", response.Message);
    }

    [Fact]
    public async Task MismatchedResponseId_ThrowsProtocolViolation()
    {
        var pipeName = UniquePipeName();
        using var server = FakeBridgeServer.Start(pipeName, _ => """{"id":999,"ok":true,"output":{}}""");
        using var client = new PipeClient(pipeName);

        var exception = await Assert.ThrowsAsync<BridgeProtocolException>(() => client.RequestAsync("scene.list", "{}"));

        Assert.Contains("response id 999", exception.Message);
    }

    [Fact]
    public async Task OversizedRequest_IsRejectedBeforeSending()
    {
        // No server: the client must reject the oversized line before connecting.
        using var client = new PipeClient(UniquePipeName());
        var oversized = Json.SerializeToElement(new { data = new string('x', PipeClient.MaxLineBytes) });

        var exception = await Assert.ThrowsAsync<BridgeProtocolException>(() => client.RequestAsync("entity.add", oversized));

        Assert.Contains("byte cap", exception.Message);
    }

    [Fact]
    public async Task OversizedResponse_ThrowsProtocolViolation()
    {
        var pipeName = UniquePipeName();
        using var server = FakeBridgeServer.Start(pipeName, _ => JsonSerializer.Serialize(new { ok = true, blob = new string('x', PipeClient.MaxLineBytes + 100_000) }));
        using var client = new PipeClient(pipeName);

        var exception = await Assert.ThrowsAsync<BridgeProtocolException>(() => client.RequestAsync("scene.list", "{}"));

        Assert.Contains("byte cap", exception.Message);
    }

    [Fact]
    public async Task MissingPipe_ThrowsEditorNotRunning()
    {
        using var client = new PipeClient(UniquePipeName(), connectTimeoutMs: 500);

        var exception = await Assert.ThrowsAsync<EditorNotRunningException>(() => client.RequestAsync("scene.list", "{}"));

        Assert.Contains("Start Tesseract2D", exception.Message);
    }

    /// <summary>
    /// Editor-restart recovery (ISS-008): within one client session, a broken
    /// (stale) pipe must surface as "editor not running", the failed attempt
    /// must NOT be cached, and the next request must lazily reconnect to the
    /// restarted editor and work again.
    /// </summary>
    [Fact]
    public async Task ReconnectsAfterTheEditorDiedAndRestarted()
    {
        var pipeName = UniquePipeName();
        using var client = new PipeClient(pipeName, connectTimeoutMs: 2000);

        using (var editor = FakeBridgeServer.Start(pipeName, RequestEcho))
        {
            var first = await client.RequestAsync("scene.list", "{}");
            Assert.True(first.Ok);
        }

        // The editor "died": the held pipe is stale. The same session must get
        // a clear EditorNotRunningException (not a hang or opaque IO error).
        await Assert.ThrowsAsync<EditorNotRunningException>(() => client.RequestAsync("scene.list", "{}"));

        // The editor "restarts" on the same pipe name: the next request
        // reconnects lazily and succeeds again.
        using var restarted = FakeBridgeServer.Start(pipeName, RequestEcho);
        var second = await client.RequestAsync("entity.add", """{"name":"Goblin"}""");
        Assert.True(second.Ok);
        Assert.Equal("entity.add", second.Output!.Value.GetProperty("echoedCommand").GetString());
    }

    /// <summary>
    /// Editor dies mid-request (ISS-008 crash class: the editor process exits
    /// while a request is in flight): the pending read must fail with a clean
    /// <see cref="EditorNotRunningException"/> — never an opaque IO error or an
    /// unhandled "Pipe is broken." — and the next request must lazily
    /// reconnect once the editor is back.
    /// </summary>
    [Fact]
    public async Task ServerDiesMidRequest_CleanErrorAndReconnect()
    {
        var pipeName = UniquePipeName();
        using var client = new PipeClient(pipeName, connectTimeoutMs: 2000);
        var killNextConnection = false;

        var server = FakeBridgeServer.Start(pipeName, requestLine =>
        {
            if (killNextConnection)
            {
                return null; // editor dies instead of answering.
            }

            return RequestEcho(requestLine);
        });

        var first = await client.RequestAsync("scene.list", "{}");
        Assert.True(first.Ok);

        killNextConnection = true;
        var midRequest = await Assert.ThrowsAnyAsync<BridgeException>(() => client.RequestAsync("entity.add", """{"name":"Goblin"}"""));
        Assert.IsType<EditorNotRunningException>(midRequest);
        Assert.Contains("Start Tesseract2D", midRequest.Message);

        // The editor "restarts": the next request reconnects and works, so no
        // half-disposed reader/writer state survived the failed request.
        server.Dispose();
        using var restarted = FakeBridgeServer.Start(pipeName, RequestEcho);
        var second = await client.RequestAsync("entity.add", """{"name":"Goblin"}""");
        Assert.True(second.Ok);
        Assert.Equal("entity.add", second.Output!.Value.GetProperty("echoedCommand").GetString());
    }

    [Fact]
    public void DisabledBridgeEnvironment_IsDetectedAndExplained()
    {
        var previous = Environment.GetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE");
        try
        {
            Environment.SetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE", "1");
            Assert.True(BridgeConnect.IsDisabledByEnvironment);
            Assert.Contains("T2D_DISABLE_AI_BRIDGE", BridgeConnect.UnreachableMessage);
            Assert.Contains("disabled", BridgeConnect.UnreachableMessage);
        }
        finally
        {
            Environment.SetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE", previous);
        }
    }

    [Fact]
    public void PipeNameEnvironmentVariable_Unset_FallsBackToDefault()
    {
        var previous = Environment.GetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable, null);

            Assert.Equal(PipeClient.DefaultPipeName, PipeClient.ResolvePipeName());
            using var client = new PipeClient();
            Assert.Equal(PipeClient.DefaultPipeName, client.PipeName);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void PipeNameEnvironmentVariable_Set_IsUsedByDefaultConstructor()
    {
        var previous = Environment.GetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable);
        var overrideName = $"t2d-ai-pipe-{Guid.NewGuid():N}";
        try
        {
            Environment.SetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable, overrideName);

            Assert.Equal(overrideName, PipeClient.ResolvePipeName());
            using var client = new PipeClient();
            Assert.Equal(overrideName, client.PipeName);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void PipeNameEnvironmentVariable_Whitespace_FallsBackToDefault()
    {
        var previous = Environment.GetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable, "   ");

            Assert.Equal(PipeClient.DefaultPipeName, PipeClient.ResolvePipeName());
            using var client = new PipeClient();
            Assert.Equal(PipeClient.DefaultPipeName, client.PipeName);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PipeClient.PipeNameEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResponseParse_MalformedLine_ThrowsProtocolViolation()
    {
        Assert.Throws<BridgeProtocolException>(() => PipeResponse.Parse("not-json-at-all"));
        Assert.Throws<BridgeProtocolException>(() => PipeResponse.Parse("""{"id":1}"""));
    }

    [Fact]
    public void CatalogParse_ReadsDescribeEntries_AndFiltersUsable()
    {
        var catalog = CommandCatalogSnapshot.Parse(Json.SerializeToElement(new object?[]
        {
            new { id = "scene.list", title = "List Scenes", mutatesScene = false, undoable = false, requiresEditorMode = false, available = true, inputSchema = """{"type":"object"}""" },
            new { id = "tier3.thing", title = "Tier 3 Thing", mutatesScene = false, undoable = false, requiresEditorMode = false, available = false, inputSchema = """{"type":"object"}""" },
        }));

        Assert.Equal(2, catalog.Commands.Count);
        Assert.True(catalog.IsAvailable("scene.list"));
        Assert.False(catalog.IsAvailable("tier3.thing"));
        Assert.True(catalog.IsAvailable("scene.list"));
    }

    [Fact]
    public void CatalogParse_SuggestsCloseMatches()
    {
        var catalog = CommandCatalogSnapshot.Parse(Json.SerializeToElement(new object?[]
        {
            new { id = "scene.list", title = "List Scenes", mutatesScene = false, undoable = false, requiresEditorMode = false, available = true, inputSchema = "{}" },
            new { id = "scene.activate", title = "Activate Scene", mutatesScene = false, undoable = false, requiresEditorMode = false, available = true, inputSchema = "{}" },
            new { id = "map.list", title = "List Maps", mutatesScene = false, undoable = false, requiresEditorMode = false, available = true, inputSchema = "{}" },
        }));

        var matches = catalog.FindCloseMatches("scene.lst");
        Assert.Contains("scene.list", matches);
    }
}
