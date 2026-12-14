using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Logging;
using Editor.Backend.Session;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class LogReplayCommandTests
{
    private const string Marker = "log-replay-filter-tests";

    [Fact]
    public async Task LogReplayWithoutInputReturnsTheWholeBuffer()
    {
        var (dispatcher, logs) = CreateDispatcher();
        SeedBuffer();

        var result = await Dispatch(dispatcher, null);

        Assert.True(result.Success);
        var messages = Messages(result);
        Assert.Subset(
            messages.Where(message => message.Contains(Marker, StringComparison.Ordinal)).ToHashSet(),
            new HashSet<string> { $"{Marker} alpha info", $"{Marker} charlie error", $"{Marker} echo error" });
        Assert.Contains(messages, message => message.Contains("unrelated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LogReplayFiltersByExactSeverity()
    {
        var (dispatcher, _) = CreateDispatcher();
        SeedBuffer();

        var result = await Dispatch(dispatcher, new { severity = "error" });

        Assert.True(result.Success);
        var messages = Messages(result);
        Assert.Contains($"{Marker} charlie error", messages);
        Assert.Contains($"{Marker} echo error", messages);
        Assert.DoesNotContain(messages, message => message.Contains("info", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, message => message.Contains("warning", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LogReplayKeywordFilterIsCaseInsensitiveOnTheMessage()
    {
        var (dispatcher, _) = CreateDispatcher();
        SeedBuffer();

        var result = await Dispatch(dispatcher, new { keyword = "ALPHA" });

        Assert.True(result.Success);
        var messages = Messages(result);
        var matching = messages.Where(message => message.Contains(Marker, StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { $"{Marker} alpha info" }, matching);
    }

    [Fact]
    public async Task LogReplayLimitTakesTheLastEntriesAfterFiltering()
    {
        var (dispatcher, _) = CreateDispatcher();
        SeedBuffer();

        var result = await Dispatch(dispatcher, new { keyword = Marker, limit = 3 });

        Assert.True(result.Success);
        var messages = Messages(result);
        Assert.Equal(
            new[] { $"{Marker} charlie error", $"{Marker} delta info", $"{Marker} echo error" },
            messages);
    }

    private static (CommandDispatcher Dispatcher, LogBridge Logs) CreateDispatcher()
    {
        var eventBus = new EventBus();
        var logs = new LogBridge(eventBus);
        var catalog = new CommandCatalog();
        LogCommands.Register(catalog, logs);
        return (new CommandDispatcher(catalog, eventBus, new DirtyState(eventBus), new UndoStack()), logs);
    }

    private static void SeedBuffer()
    {
        Log.Info($"{Marker} alpha info");
        Log.Warning($"{Marker} bravo warning");
        Log.Error($"{Marker} charlie error");
        Log.Info($"{Marker} delta info");
        Log.Error($"{Marker} echo error");
        Log.Info("unrelated log replay noise");
    }

    private static async Task<CommandResult> Dispatch(CommandDispatcher dispatcher, object? input)
    {
        var element = input is null
            ? JsonSerializer.SerializeToElement(new { })
            : JsonSerializer.SerializeToElement(input);
        return await dispatcher.DispatchAsync(new CommandRequest("log.replay", element));
    }

    private static List<string> Messages(CommandResult result)
        => result.Output.EnumerateArray()
            .Select(entry => entry.GetProperty("message").GetString()!)
            .ToList();
}
