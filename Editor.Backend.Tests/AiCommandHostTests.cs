using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Editor.Backend.Ai;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// End-to-end AI command bridge coverage (A31): real named-pipe transport, real
/// dispatcher dispatch (guards, events, errors), JSON-lines framing, and the
/// honest trust-boundary opt-out.
/// </summary>
public sealed class AiCommandHostTests : IDisposable
{
    private readonly string _pipeName = $"t2d-ai-test-{Guid.NewGuid():N}";
    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandDispatcher _dispatcher;
    private readonly AiCommandHost _host;

    public AiCommandHostTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-ai-bridge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _catalog = new CommandCatalog();
        LifecycleCommands.Register(_catalog, _session);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
        _host = new AiCommandHost(_dispatcher, _pipeName);
        _host.Start();
    }

    private readonly CommandCatalog _catalog;

    public void Dispose()
    {
        _host.Dispose();
        _session.Clear();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task<JsonElement> RoundTripAsync(int id, string command, object? input)
    {
        await using var client = new NamedPipeClientStream(
            ".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);

        using var reader = new StreamReader(client, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        await using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
        };

        var request = JsonSerializer.Serialize(new
        {
            id,
            command,
            input = input ?? (object)new { },
        });
        await writer.WriteLineAsync(request);

        var line = await reader.ReadLineAsync();
        Assert.False(line is null, "The bridge closed the connection without a response.");
        return JsonDocument.Parse(line!).RootElement.Clone();
    }

    [Fact]
    public async Task BridgeDispatchesThroughTheRealCatalogAndReturnsOutput()
    {
        var response = await RoundTripAsync(1, "lifecycle.list", new { });

        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.Equal(1, response.GetProperty("id").GetInt32());
        var output = response.GetProperty("output");
        Assert.Equal("No scene open", output.GetProperty("status").GetString());
        Assert.Empty(output.GetProperty("systems").EnumerateArray());
    }

    [Fact]
    public async Task BridgeServesCommandDiscoveryThroughCommandDescribe()
    {
        var response = await RoundTripAsync(2, "command.describe", new { });

        Assert.True(response.GetProperty("ok").GetBoolean());
        var descriptions = response.GetProperty("output");
        Assert.Equal(JsonValueKind.Array, descriptions.ValueKind);
        Assert.Contains(
            descriptions.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == "lifecycle.list");
    }

    [Fact]
    public async Task BridgeReportsUnknownCommandsAsErrors()
    {
        var response = await RoundTripAsync(3, "no.such.command", new { });

        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("CommandNotFound", response.GetProperty("error").GetString());
        Assert.Equal(
            "Unknown command id 'no.such.command'.",
            response.GetProperty("message").GetString());
    }

    [Fact]
    public async Task BridgeRejectsMalformedJsonWithoutCrashing()
    {
        await using var client = new NamedPipeClientStream(
            ".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        using var reader = new StreamReader(client, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        await using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
        };

        await writer.WriteLineAsync("{ this is not json");
        var failureLine = await reader.ReadLineAsync();
        Assert.NotNull(failureLine);
        var failure = JsonDocument.Parse(failureLine!).RootElement;
        Assert.False(failure.GetProperty("ok").GetBoolean());
        Assert.Equal("InvalidRequest", failure.GetProperty("error").GetString());

        // The connection survives and the next valid request still dispatches.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { id = 9, command = "lifecycle.list", input = new { } }));
        var recovery = await reader.ReadLineAsync();
        Assert.NotNull(recovery);
        Assert.True(JsonDocument.Parse(recovery!).RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task DisabledByEnvironmentVariableStartsNoListener()
    {
        try
        {
            Environment.SetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE", "1");
            using var disabled = new AiCommandHost(_dispatcher, $"t2d-ai-disabled-{Guid.NewGuid():N}");
            disabled.Start();
            // Clear immediately: Start() already consumed the flag, so the
            // process-global window stays as small as possible.
            Environment.SetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE", null);

            await using var client = new NamedPipeClientStream(
                ".", disabled.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            var connectTask = client.ConnectAsync(500);

            // No listener exists: the connect must fault (timeout) quickly rather
            // than succeed against a live server.
            var completed = await Task.WhenAny(connectTask, Task.Delay(2000));
            Assert.Same(connectTask, completed);
            Assert.True(
                connectTask.IsFaulted || connectTask.IsCanceled,
                "Connect succeeded although the disabled bridge must not listen.");
        }
        catch
        {
            Environment.SetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE", null);
            throw;
        }
    }
}
