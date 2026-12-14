using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Logging;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Engine.Core.Utilities;
using Engine.Frontend.Bridge;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

[Collection("Backend bridge and host")]
public class BackendBridgeTests
{
    [Fact]
    public void ParsesWebCommandEnvelopeAndClonesInput()
    {
        const string json = """
        {"type":"command","requestId":"req-42","id":"project.open","input":{"rootPath":"C:\\Projects\\Demo"}}
        """;

        using var document = JsonDocument.Parse(json);
        Assert.True(BridgeMessages.TryParseCommand(document.RootElement, out var requestId, out var commandId, out var input));
        Assert.Equal("req-42", requestId);
        Assert.Equal("project.open", commandId);
        Assert.Equal("C:\\Projects\\Demo", input.GetProperty("rootPath").GetString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":\"event\",\"requestId\":\"r\",\"id\":\"tools.list\",\"input\":{}}")]
    [InlineData("{\"type\":\"command\",\"requestId\":\"\",\"id\":\"tools.list\",\"input\":{}}")]
    [InlineData("{\"type\":\"command\",\"requestId\":\"r\",\"id\":\"\",\"input\":{}}")]
    [InlineData("{\"type\":\"command\",\"requestId\":\"r\",\"id\":\"tools.list\"}")]
    [InlineData("{\"type\":\"command\",\"requestId\":\"r\",\"id\":\"tools.list\",\"input\":[]}")]
    [InlineData("null")]
    public void RejectsMalformedCommandEnvelopes(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(BridgeMessages.TryParseCommand(document.RootElement, out _, out _, out _));
    }

    [Fact]
    public void SerializesSuccessResultWithEchoedRequestIdAndNullError()
    {
        var result = CommandResult.FromSuccess(
            JsonSerializer.SerializeToElement(new { ok = true }),
            Array.Empty<EditorEvent>());

        using var document = JsonDocument.Parse(BridgeMessages.SerializeResult("req-8", result));
        var envelope = document.RootElement;

        Assert.Equal(JsonValueKind.Object, envelope.ValueKind);
        Assert.Equal("command-result", envelope.GetProperty("type").GetString());
        Assert.Equal("req-8", envelope.GetProperty("requestId").GetString());
        Assert.True(envelope.GetProperty("success").GetBoolean());
        Assert.True(envelope.GetProperty("output").GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, envelope.GetProperty("error").ValueKind);
    }

    [Fact]
    public void SerializesFailureResultWithErrorEnvelope()
    {
        var result = CommandResult.FromFailure("CommandNotFound", Array.Empty<EditorEvent>());

        using var document = JsonDocument.Parse(BridgeMessages.SerializeResult("req-9", result));
        var envelope = document.RootElement;

        Assert.False(envelope.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Null, envelope.GetProperty("output").ValueKind);
        var error = envelope.GetProperty("error");
        Assert.Equal("CommandNotFound", error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
    }

    [Fact]
    public void SerializesEventEnvelopeFromEditorEvent()
    {
        var editorEvent = new EditorEvent(
            "ToolOpened",
            JsonSerializer.SerializeToElement(new { id = "console" }),
            "tools.open");

        using var document = JsonDocument.Parse(BridgeMessages.SerializeEvent(editorEvent));
        var envelope = document.RootElement;

        Assert.Equal("event", envelope.GetProperty("type").GetString());
        Assert.Equal("ToolOpened", envelope.GetProperty("name").GetString());
        Assert.Equal("tools.open", envelope.GetProperty("source").GetString());
        Assert.Equal("console", envelope.GetProperty("payload").GetProperty("id").GetString());
    }

    [Fact]
    public async Task EventBusEventsAreForwardedExactlyOnceAndStopAfterDispose()
    {
        var catalog = new CommandCatalog();
        catalog.Register(
            new CommandMetadata(
                "test.tool.open",
                "Open Tool",
                JsonSerializer.SerializeToElement(new { type = "object" }),
                JsonSerializer.SerializeToElement(new { type = "object" }),
                new[] { "ToolOpened" },
                Array.Empty<string>(),
                Undoable: false,
                MutatesScene: false),
            (_, _) => JsonSerializer.SerializeToElement(new { id = "console" }));
        var eventBus = new EventBus();
        var (dispatcher, messages) = CreateDispatcher(catalog, eventBus);
        var bridge = new BackendBridge(dispatcher, eventBus, messages.Add);

        await bridge.HandleAsync("""
        {"type":"command","requestId":"req-events","id":"test.tool.open","input":{}}
        """);
        await bridge.WaitForIdleDeliveryAsync();

        var envelopes = messages.Select(message => JsonDocument.Parse(message).RootElement).ToList();
        var results = envelopes.Where(envelope => GetString(envelope, "type") == "command-result").ToList();
        var events = envelopes.Where(envelope => GetString(envelope, "type") == "event").ToList();

        Assert.Single(results);
        var toolOpened = Assert.Single(events);
        Assert.Equal("ToolOpened", GetString(toolOpened, "name"));
        Assert.Equal("test.tool.open", GetString(toolOpened, "source"));
        Assert.Equal("console", toolOpened.GetProperty("payload").GetProperty("id").GetString());

        messages.Clear();
        bridge.Dispose();
        eventBus.Publish(new EditorEvent("ToolOpened", JsonSerializer.SerializeToElement(new { id = "inspector" }), "manual"));

        Assert.Empty(messages);
    }

    [Fact]
    public async Task ResultDeliveryIsDroppedWhileTheShellWebviewGateIsClosed()
    {
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(new CommandCatalog(), eventBus);
        var gate = new ShellWebviewGate();
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add, shellGate: gate);

        gate.Close();
        await bridge.HandleAsync("{\"type\":\"command\",\"requestId\":\"req-gate\"}");
        await bridge.WaitForIdleDeliveryAsync();

        Assert.Empty(sent);

        gate.Reopen();
        await bridge.HandleAsync("{\"type\":\"command\",\"requestId\":\"req-gate-open\"}");
        await bridge.WaitForIdleDeliveryAsync();

        var envelope = Assert.Single(sent);
        using var document = JsonDocument.Parse(envelope);
        Assert.Equal("command-result", document.RootElement.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"type\":\"command\",\"id\":\"tools.list\",\"input\":{}}")]
    [InlineData("{\"type\":\"viewport-slot\",\"x\":10,\"y\":20,\"width\":30,\"height\":40}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[1,2,3]")]
    [InlineData("\"hi\"")]
    [InlineData("123")]
    [InlineData("true")]
    public async Task MalformedMessagesWithoutRequestIdAreIgnored(string message)
    {
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(new CommandCatalog(), eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add);

        await bridge.HandleAsync(message);

        Assert.Empty(sent);
    }

    [Theory]
    [InlineData("{\"type\":\"query\",\"requestId\":\"req-unknown\"}")]
    [InlineData("{\"type\":\"command\",\"requestId\":\"req-no-input\",\"id\":\"tools.list\"}")]
    [InlineData("{\"type\":\"command\",\"requestId\":\"req-no-id\",\"input\":{}}")]
    public async Task MalformedMessagesWithRequestIdProduceInvalidInputResult(string message)
    {
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(new CommandCatalog(), eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add);

        await bridge.HandleAsync(message);
        await bridge.WaitForIdleDeliveryAsync();

        var envelope = Assert.Single(sent);
        using var document = JsonDocument.Parse(envelope);
        Assert.Equal("command-result", document.RootElement.GetProperty("type").GetString());
        Assert.False(document.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("InvalidInput", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("{\"type\":\"viewport-slot\",\"x\":10,\"y\":20,\"width\":30,\"height\":40}")]
    [InlineData("{\"type\":\"viewport-slot\",\"x\":10,\"y\":20,\"width\":0,\"height\":40}")]
    public void RecognizesViewportSlotMessages(string message)
    {
        Assert.Equal(message.Contains("\"width\":30", StringComparison.Ordinal), BridgeMessages.IsViewportSlotMessage(message));
    }

    [Fact]
    public async Task ViewportSlotMessagesAreNeverDispatchedAsCommands()
    {
        var dispatched = 0;
        var catalog = new CommandCatalog();
        catalog.Register(
            new CommandMetadata(
                "test.count",
                "Count",
                JsonSerializer.SerializeToElement(new { type = "object" }),
                JsonSerializer.SerializeToElement(new { type = "object" }),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Undoable: false,
                MutatesScene: false),
            (_, _) =>
            {
                dispatched++;
                return JsonSerializer.SerializeToElement(new { });
            });
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(catalog, eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add);

        await bridge.HandleAsync("{\"type\":\"viewport-slot\",\"x\":10,\"y\":20,\"width\":30,\"height\":40}");

        Assert.Equal(0, dispatched);
        Assert.Empty(sent);
    }

    [Fact]
    public async Task BridgeDispatchesLogReplayThroughRealDispatcher()
    {
        var eventBus = new EventBus();
        using var logs = new LogBridge(eventBus);
        var catalog = new CommandCatalog();
        LogCommands.Register(catalog, logs);
        var (dispatcher, sent) = CreateDispatcher(catalog, eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add);

        Log.Info("bridge replay sentinel", source: "backend-bridge-tests", category: "Replay");
        await bridge.WaitForIdleDeliveryAsync();
        sent.Clear(); // The log entry itself is a real event; replay must add no new one.

        await bridge.HandleAsync("""
        {"type":"command","requestId":"replay-1","id":"log.replay","input":{}}
        """);
        await bridge.WaitForIdleDeliveryAsync();

        var results = sent
            .Select(message => JsonDocument.Parse(message).RootElement)
            .Where(envelope => GetString(envelope, "type") == "command-result")
            .ToList();
        var result = Assert.Single(results);
        Assert.Equal("replay-1", GetString(result, "requestId"));
        Assert.True(result.GetProperty("success").GetBoolean());

        var messages = result.GetProperty("output").EnumerateArray()
            .Select(entry => entry.GetProperty("message").GetString())
            .ToList();
        Assert.Contains("bridge replay sentinel", messages);
        Assert.DoesNotContain(sent, message => message.Contains("\"type\":\"event\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepeatedIdenticalLogEventsAreForwardedOnceToWeb()
    {
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(new CommandCatalog(), eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add);

        for (var index = 0; index < 100; index++)
        {
            eventBus.Publish(new EditorEvent(
                EditorEventTypes.LogEntryReceived,
                SerializeLog("The directory was not found.", index),
                "engine"));
        }

        eventBus.Publish(new EditorEvent(
            EditorEventTypes.LogEntryReceived,
            SerializeLog("A different failure", 100),
            "engine"));

        await bridge.WaitForIdleDeliveryAsync();

        var events = sent
            .Select(message => JsonDocument.Parse(message).RootElement)
            .Where(envelope => GetString(envelope, "type") == "event")
            .ToList();

        Assert.Equal(2, events.Count);
        Assert.Single(events, envelope => GetString(envelope.GetProperty("payload"), "message") == "The directory was not found.");

        static JsonElement SerializeLog(string message, int index) => JsonSerializer.SerializeToElement(new
        {
            timestamp = DateTimeOffset.UtcNow.AddMilliseconds(index),
            severity = "Error",
            source = "engine",
            category = "general",
            message,
            data = (object?)null,
        });
    }

    [Fact]
    public async Task ContinuousIdenticalLogEventsStayForwardedOnceAcrossManyWindows()
    {
        var time = new ManualTimeProvider();
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(new CommandCatalog(), eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add, time);

        for (var index = 0; index < 20; index++)
        {
            eventBus.Publish(CreateLogEvent("The directory was not found.", index));
            time.Advance(TimeSpan.FromMilliseconds(200));
        }

        await bridge.WaitForIdleDeliveryAsync();

        Assert.Single(ForwardedLogEvents(sent));
    }

    [Fact]
    public async Task IdenticalLogEventForwardsAgainAfterQuietGap()
    {
        var time = new ManualTimeProvider();
        var eventBus = new EventBus();
        var (dispatcher, sent) = CreateDispatcher(new CommandCatalog(), eventBus);
        using var bridge = new BackendBridge(dispatcher, eventBus, sent.Add, time);

        eventBus.Publish(CreateLogEvent("The directory was not found.", 0));
        time.Advance(TimeSpan.FromSeconds(2));
        eventBus.Publish(CreateLogEvent("The directory was not found.", 10));

        await bridge.WaitForIdleDeliveryAsync();

        Assert.Equal(2, ForwardedLogEvents(sent).Count);
    }

    [Fact]
    public async Task PublishingNeverBlocksWhileTheWebSideIsStalled()
    {
        var eventBus = new EventBus();
        var (dispatcher, _) = CreateDispatcher(new CommandCatalog(), eventBus);
        var gate = new ManualResetEventSlim(false);
        var deliveries = new List<string>();
        using var bridge = new BackendBridge(dispatcher, eventBus, message =>
        {
            deliveries.Add(message);
            // First delivery stalls like a webview busy with native UI (copy menu).
            gate.Wait(TimeSpan.FromSeconds(5));
        });

        var publisher = new Thread(() => eventBus.Publish(new EditorEvent(
            EditorEventTypes.ToolOpened,
            JsonSerializer.SerializeToElement(new { id = "console" }),
            "test")));

        publisher.Start();
        var returned = publisher.Join(TimeSpan.FromSeconds(2));
        gate.Set();

        Assert.True(returned, "The publisher thread must never wait for web delivery.");
        await bridge.WaitForIdleDeliveryAsync();
        Assert.Single(deliveries);
    }

    private static EditorEvent CreateLogEvent(string message, int index) => new(
        EditorEventTypes.LogEntryReceived,
        JsonSerializer.SerializeToElement(new
        {
            timestamp = DateTimeOffset.UtcNow.AddMilliseconds(index),
            severity = "Error",
            source = "engine",
            category = "general",
            message,
            data = (object?)null,
        }),
        "engine");

    private static List<JsonElement> ForwardedLogEvents(List<string> sent) => sent
        .Select(message => JsonDocument.Parse(message).RootElement)
        .Where(envelope => GetString(envelope, "type") == "event")
        .ToList();

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan delta) => _timestamp += delta.Ticks;
    }

    private static (CommandDispatcher Dispatcher, List<string> Sent) CreateDispatcher(
        CommandCatalog catalog,
        EventBus eventBus)
    {
        var dispatcher = new CommandDispatcher(catalog, eventBus, new DirtyState(eventBus), new UndoStack());
        return (dispatcher, new List<string>());
    }

    private static string? GetString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var property) ? property.GetString() : null;
}
