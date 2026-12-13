using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Diagnostics;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Engine.Core.Diagnostics;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Command-bridge coverage for the runtime console (debug tools plan,
/// Tool 5). Exercises console.status / console.setEnabled / console.exec
/// through the same CommandCatalog/CommandDispatcher path as the Photino
/// host, with the session's frame seam reporting no live host (no project
/// is open here), so exec comes back as a structured failure.
/// </summary>
public sealed class RuntimeConsoleCommandsTests : IDisposable
{
    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public RuntimeConsoleCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-runtime-console-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(new UserSettingsService(Path.Combine(_root, "settings.json")));

        _catalog = new CommandCatalog();
        RuntimeConsoleCommands.Register(_catalog, _session);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        // Never leak the global runtime-console toggle into other tests.
        DebugTools.SetEnabled(DebugTool.RuntimeConsole, false);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task StatusReportsDisabledToggleAndNoLiveHostWithoutAnOpenProject()
    {
        var previous = DebugTools.IsEnabled(DebugTool.RuntimeConsole);
        DebugTools.SetEnabled(DebugTool.RuntimeConsole, false);
        try
        {
            var result = await Dispatch("console.status", new { });

            Assert.True(result.Success, result.Error ?? "command failed");
            var dto = Deserialize<RuntimeConsoleStatusDto>(result.Output);
            Assert.False(dto.Enabled);
            Assert.False(dto.HostAvailable);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.RuntimeConsole, previous);
        }
    }

    [Fact]
    public async Task SetEnabledFlipsTheEngineToggleAndStatusFollows()
    {
        var previous = DebugTools.IsEnabled(DebugTool.RuntimeConsole);
        try
        {
            var result = await Dispatch("console.setEnabled", new { enabled = true });

            Assert.True(result.Success, result.Error ?? "command failed");
            Assert.True(DebugTools.IsEnabled(DebugTool.RuntimeConsole));
            var dto = Deserialize<RuntimeConsoleStatusDto>(result.Output);
            Assert.True(dto.Enabled);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.RuntimeConsole, previous);
        }
    }

    [Fact]
    public async Task ExecIsBlockedWhileTheRuntimeConsoleToggleIsOff()
    {
        var previous = DebugTools.IsEnabled(DebugTool.RuntimeConsole);
        DebugTools.SetEnabled(DebugTool.RuntimeConsole, false);
        try
        {
            var result = await Dispatch("console.exec", new { command = "scene.reload" });

            Assert.False(result.Success);
            // CommandResult carries the machine code in Error and the human-readable
            // text (which mentions the env toggle) in Message.
            Assert.Contains("TESSERACT2D_TOOL_RUNTIME_CONSOLE", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.RuntimeConsole, previous);
        }
    }

    [Fact]
    public async Task ExecWithNoLiveHostReturnsAStructuredFailureResult()
    {
        var previous = DebugTools.IsEnabled(DebugTool.RuntimeConsole);
        DebugTools.SetEnabled(DebugTool.RuntimeConsole, true);
        try
        {
            // No project is open, so the session's frame seam resolves no
            // host; exec degrades to a structured failure, not an exception.
            var result = await Dispatch("console.exec", new { command = "scene.reload" });

            Assert.True(result.Success, result.Error ?? "command failed");
            var dto = Deserialize<RuntimeConsoleExecDto>(result.Output);
            Assert.False(dto.Ok);
            Assert.Equal("scene.reload", dto.Command);
            Assert.Contains("No live runtime host", dto.Output, StringComparison.Ordinal);
        }
        finally
        {
            DebugTools.SetEnabled(DebugTool.RuntimeConsole, previous);
        }
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException("Command output was empty.");

    // Mirror of the backend's camelCase output shapes (see RuntimeConsoleCommands).
    private sealed record RuntimeConsoleStatusDto(bool Enabled, bool HostAvailable);

    private sealed record RuntimeConsoleExecDto(bool Ok, string Command, string Output);
}
