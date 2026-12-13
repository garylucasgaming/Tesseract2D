using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Frontend.Host;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Minimal headless coverage for <c>viewport.screenshot</c>: the harness has no
/// GPU or pumping viewport, so like the other preview paths only registration,
/// the describe surface, and input validation are asserted here — no
/// pixel-accurate rendering assertions.
/// </summary>
public sealed class ViewportScreenshotCommandsTests
{
    [Fact]
    public async Task DescribeListsScreenshotCommandAsReadOnlyAndGuardFree()
    {
        var catalog = new CommandCatalog();
        var preview = new ShaderPreviewService(NewSession());
        ViewportScreenshotCommands.Register(catalog, preview);
        var dispatcher = new CommandDispatcher(catalog, new EventBus(), new DirtyState(new EventBus()), new UndoStack());

        var result = await dispatcher.DispatchAsync(new CommandRequest("command.describe", JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        var description = Assert.Single(
            result.Output.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == "viewport.screenshot");
        Assert.False(description.GetProperty("undoable").GetBoolean());
        Assert.False(description.GetProperty("mutatesScene").GetBoolean());
        Assert.False(description.GetProperty("requiresEditorMode").GetBoolean());
        Assert.Equal(
            "viewport:read",
            Assert.Single(description.GetProperty("permissions").EnumerateArray()).GetString());
        using var schema = JsonDocument.Parse(description.GetProperty("inputSchema").GetString()!);
        Assert.Equal("object", schema.RootElement.GetProperty("type").GetString());
        Assert.False(schema.RootElement.TryGetProperty("required", out _));
    }

    [Fact]
    public async Task ScreenshotRejectsNonObjectInputWithoutExecuting()
    {
        var catalog = new CommandCatalog();
        var preview = new ShaderPreviewService(NewSession());
        ViewportScreenshotCommands.Register(catalog, preview);
        var dispatcher = new CommandDispatcher(catalog, new EventBus(), new DirtyState(new EventBus()), new UndoStack());

        // A non-object input fails validation before the handler runs, so the
        // test never waits on the (absent) viewport pump.
        var result = await dispatcher.DispatchAsync(
            new CommandRequest("viewport.screenshot", JsonDocument.Parse("\"nope\"").RootElement.Clone()));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.InvalidInput, result.Error);
    }

    private static EditorSceneSession NewSession()
        => new(new UserSettingsService(Path.Combine(
            Path.GetTempPath(),
            $"t2d-screenshot-commands-{Guid.NewGuid():N}.json")));
}
