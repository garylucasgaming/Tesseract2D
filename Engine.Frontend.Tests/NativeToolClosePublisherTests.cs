using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

public class NativeToolClosePublisherTests
{
    [Fact]
    public void PublishIfClosedPublishesToolClosedWhenNativeCloseRemovesTheWindow()
    {
        using var harness = new Harness();
        var window = harness.Session.Open(BuiltInToolIds.Hierarchy);
        var published = new List<EditorEvent>();
        using var subscription = harness.EventBus.Subscribe(published.Add);
        var publisher = new NativeToolClosePublisher(harness.Dispatcher);

        var closed = publisher.PublishIfClosed(BuiltInToolIds.Hierarchy, window.Generation);

        Assert.True(closed);
        var toolClosed = Assert.Single(published);
        Assert.Equal(EditorEventTypes.ToolClosed, toolClosed.Type);
        Assert.Equal(BuiltInToolIds.Hierarchy, toolClosed.Payload.GetProperty("id").GetString());
        Assert.Empty(harness.Session.ListWindows());
    }

    [Fact]
    public void PublishIfClosedDoesNotCloseReopenedWindowWhenGenerationIsStale()
    {
        using var harness = new Harness();
        var first = harness.Session.Open(BuiltInToolIds.Hierarchy);
        Assert.True(harness.Session.Close(BuiltInToolIds.Hierarchy));
        var second = harness.Session.Open(BuiltInToolIds.Hierarchy);
        var published = new List<EditorEvent>();
        using var subscription = harness.EventBus.Subscribe(published.Add);
        var publisher = new NativeToolClosePublisher(harness.Dispatcher);

        var closed = publisher.PublishIfClosed(BuiltInToolIds.Hierarchy, first.Generation);

        Assert.False(closed);
        Assert.Empty(published);
        var surviving = Assert.Single(harness.Session.ListWindows());
        Assert.Equal(second.Generation, surviving.Generation);
    }

    [Fact]
    public async Task PublishIfClosedDoesNotDuplicateAnEarlierCommandClose()
    {
        using var harness = new Harness();
        var window = harness.Session.Open(BuiltInToolIds.Hierarchy);
        var published = new List<EditorEvent>();
        using var subscription = harness.EventBus.Subscribe(published.Add);

        var commandResult = await harness.Dispatcher.DispatchAsync(new CommandRequest(
            "tools.close",
            JsonSerializer.SerializeToElement(new { id = BuiltInToolIds.Hierarchy })));
        var publisher = new NativeToolClosePublisher(harness.Dispatcher);
        var closed = publisher.PublishIfClosed(BuiltInToolIds.Hierarchy, window.Generation);

        Assert.True(commandResult.Success);
        Assert.False(closed);
        Assert.Single(published);
        Assert.Equal(EditorEventTypes.ToolClosed, published[0].Type);
    }

    [Fact]
    public async Task PublishIfClosedAsyncMatchesTheSyncContractWithoutBlockingTheCaller()
    {
        using var harness = new Harness();
        var window = harness.Session.Open(BuiltInToolIds.Hierarchy);
        var published = new List<EditorEvent>();
        using var subscription = harness.EventBus.Subscribe(published.Add);
        var publisher = new NativeToolClosePublisher(harness.Dispatcher);

        var closed = await publisher.PublishIfClosedAsync(BuiltInToolIds.Hierarchy, window.Generation);

        Assert.True(closed);
        var toolClosed = Assert.Single(published);
        Assert.Equal(EditorEventTypes.ToolClosed, toolClosed.Type);
        Assert.Empty(harness.Session.ListWindows());

        // A stale generation still refuses to close a reopened window.
        var reopened = harness.Session.Open(BuiltInToolIds.Hierarchy);
        harness.Session.Close(BuiltInToolIds.Hierarchy);
        var stale = await publisher.PublishIfClosedAsync(BuiltInToolIds.Hierarchy, reopened.Generation);
        Assert.False(stale);
    }

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-native-tool-close-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            Settings = new UserSettingsService(Path.Combine(Root, "settings.json"));
            EventBus = new EventBus();
            Registry = new ToolRegistry(BuiltInToolManifests.All, new[] { Root });
            Session = new ToolSession(Registry, Settings, EventBus);
            Catalog = new CommandCatalog();
            ToolCommands.Register(Catalog, Registry, Session);
            Dispatcher = new CommandDispatcher(
                Catalog,
                EventBus,
                new DirtyState(EventBus),
                new UndoStack());
        }

        public string Root { get; }

        public EventBus EventBus { get; }

        public ToolSession Session { get; }

        public CommandDispatcher Dispatcher { get; }

        private UserSettingsService Settings { get; }

        private ToolRegistry Registry { get; }

        private CommandCatalog Catalog { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
