using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Logging;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

public class LogBridgeTests
{
    [Fact]
    public void LogBridgeEmitsOneLogEntryReceivedEventPerLogEntry()
    {
        var eventBus = new EventBus();
        using var bridge = new LogBridge(eventBus);
        var events = new List<EditorEvent>();
        using var subscription = bridge.Subscribe(e => events.Add(e));

        Log.Info("first");
        Log.Warning("second");
        Log.Error("third");
        Log.Print("fourth");

        Assert.Equal(4, events.Count);
        Assert.All(events, e => Assert.Equal(EditorEventTypes.LogEntryReceived, e.Type));
        Assert.Equal("engine", events[0].Source);
        Assert.Equal("engine", events[3].Source);
    }

    [Fact]
    public void LogBridgeSerializesSeveritySourceCategoryAndDataIntoLogEntryReceivedPayload()
    {
        var eventBus = new EventBus();
        using var bridge = new LogBridge(eventBus);
        var events = new List<EditorEvent>();
        using var subscription = bridge.Subscribe(e => events.Add(e));

        var data = new Dictionary<string, object?> { ["count"] = 42 };
        Log.Info("hello bridge", source: "tests.source", category: "tests.category", data: data);

        Assert.Single(events);
        var entryEvent = events[0];
        Assert.Equal(EditorEventTypes.LogEntryReceived, entryEvent.Type);
        Assert.Equal("tests.source", entryEvent.Source);

        using var document = JsonDocument.Parse(entryEvent.Payload.GetRawText());
        var root = document.RootElement;
        Assert.True(root.TryGetProperty("source", out var source));
        Assert.Equal("tests.source", source.GetString());
        Assert.True(root.TryGetProperty("severity", out var severity));
        Assert.Equal("Info", severity.GetString());
        Assert.True(root.TryGetProperty("category", out var category));
        Assert.Equal("tests.category", category.GetString());
        Assert.True(root.TryGetProperty("message", out var message));
        Assert.Equal("hello bridge", message.GetString());
        Assert.True(root.TryGetProperty("data", out var dataElement));
        Assert.True(dataElement.TryGetProperty("count", out var count));
        Assert.Equal(42, count.GetInt32());
    }

    [Fact]
    public void LateSubscriberWithReplayBufferedReceivesOnlyBoundedBuffer()
    {
        var eventBus = new EventBus();
        using var bridge = new LogBridge(eventBus, capacity: 2);

        Log.Info("first");
        Log.Warning("second");
        Log.Error("third");

        var events = new List<EditorEvent>();
        using var subscription = bridge.Subscribe(e => events.Add(e), replayBuffered: true);

        // Capacity of two evicts the oldest buffered entry ("first") before the late subscriber subscribes.
        Assert.Equal(2, events.Count);
        Assert.Equal(2, bridge.Snapshot().Count);

        Log.Info("fourth");
        Assert.Equal(3, events.Count);
    }

    [Fact]
    public void LogBridgeDoesNotCaptureOrRedirectConsoleOutput()
    {
        var outWriter = new StringWriter();
        var errorWriter = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            Console.SetOut(outWriter);
            Console.SetError(errorWriter);
            using var bridge = new LogBridge(new EventBus());
            Log.Info("console info");
            Log.Error("console error");
            Assert.Empty(outWriter.ToString());
            Assert.Empty(errorWriter.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public void NegativeCapacityThrowsArgumentOutOfRangeException()
    {
        var eventBus = new EventBus();
        Assert.Throws<ArgumentOutOfRangeException>(() => new LogBridge(eventBus, capacity: -1));
    }
}
