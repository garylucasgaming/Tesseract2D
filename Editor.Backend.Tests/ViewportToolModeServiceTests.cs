using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Viewport;
using Xunit;

namespace Editor.Backend.Tests;

public class ViewportToolModeServiceTests
{
    [Fact]
    public void DefaultModeIsTranslate()
    {
        var service = new ViewportToolModeService();

        Assert.Equal(ViewportToolModes.Translate, service.Mode);
    }

    [Fact]
    public void ValidModesAreInToolsBarOrder()
    {
        Assert.Equal(
            new[] { ViewportToolModes.Translate, ViewportToolModes.Scale, ViewportToolModes.Size, ViewportToolModes.TilePaint },
            ViewportToolModes.ValidModes);
    }

    [Fact]
    public void SetUpdatesModeAndReturnsDto()
    {
        var service = new ViewportToolModeService();

        var dto = service.Set(ViewportToolModes.TilePaint);

        Assert.Equal(ViewportToolModes.TilePaint, service.Mode);
        Assert.Equal(ViewportToolModes.TilePaint, dto.Mode);
    }

    [Fact]
    public void SetRejectsUnknownMode()
    {
        var service = new ViewportToolModeService();

        Assert.Throws<InvalidOperationException>(() => service.Set("Rotate"));
        Assert.Equal(ViewportToolModes.Translate, service.Mode);
    }

    [Fact]
    public async Task SetCommandPublishesModeDtoAndLeavesSceneClean()
    {
        var service = new ViewportToolModeService();
        var (dispatcher, dirtyState, undoStack, eventBus) = CreateDispatcher(service);
        var published = new List<EditorEvent>();
        using var subscription = eventBus.Subscribe(published.Add);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest("viewport.mode.set", JsonSerializer.SerializeToElement(new { mode = "Scale" })));

        Assert.True(result.Success);
        Assert.Equal("Scale", result.Output.GetProperty("mode").GetString());
        Assert.Equal(new[] { EditorEventTypes.ViewportModeChanged }, result.Events.Select(e => e.Type));
        Assert.Equal("Scale", result.Events[0].Payload.GetProperty("mode").GetString());
        Assert.Equal("Scale", Assert.Single(published).Payload.GetProperty("mode").GetString());
        Assert.False(dirtyState.IsDirty);
        Assert.False(undoStack.CanUndo);
    }

    [Fact]
    public async Task SetCommandMetadataUsesViewportWriteAndRequiresEditorMode()
    {
        var catalog = new CommandCatalog();
        ViewportCommands.Register(catalog, new ViewportToolModeService());

        var metadata = Assert.Single(await catalog.DescribeAsync());

        Assert.Equal("viewport.mode.set", metadata.Id);
        Assert.Equal("viewport:write", Assert.Single(metadata.Permissions));
        Assert.Equal(new[] { EditorEventTypes.ViewportModeChanged }, metadata.EmittedEvents);
        Assert.False(metadata.Undoable);
        Assert.False(metadata.MutatesScene);
        Assert.True(metadata.RequiresEditorMode);
    }

    private static (CommandDispatcher Dispatcher, DirtyState DirtyState, UndoStack UndoStack, EventBus EventBus) CreateDispatcher(
        ViewportToolModeService service)
    {
        var catalog = new CommandCatalog();
        ViewportCommands.Register(catalog, service);
        var eventBus = new EventBus();
        var dirtyState = new DirtyState(eventBus);
        var undoStack = new UndoStack();
        return (new CommandDispatcher(catalog, eventBus, dirtyState, undoStack), dirtyState, undoStack, eventBus);
    }
}
