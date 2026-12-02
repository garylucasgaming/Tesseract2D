using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Tools;
using Engine.Core.Runtime;
using Engine.Frontend.Bridge;
using Engine.Frontend.Host;
using Engine.Frontend.Shell;
using Engine.Frontend.Theme;
using Engine.Frontend.Viewport;

namespace Engine.Frontend;

internal static class Program
{
    private static readonly JsonSerializerOptions DtoOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    [STAThread]
    private static void Main()
    {
        // Crash evidence: WER had no record of the 2026-11-30 Play→Stop→close
        // crash, so every escaping exception now leaves a timestamped stack on
        // disk next to the settings file before the process goes down.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
                WriteCrashLog(
                    $"Unhandled{(args.IsTerminating ? " (terminating)" : string.Empty)} on {Environment.CurrentManagedThreadId}",
                    exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog("UnobservedTask", args.Exception);
            args.SetObserved();
        };

        var options = ShellOptions.CreateDefault();
        using var host = new EditorBackendHost(() => new MonoGameInputSource());
        host.InitializeAsync().GetAwaiter().GetResult();

        var state = new ViewportRenderState();
        var coordinator = new ViewportWindowCoordinator(state);
        var simulationState = ViewportSimulationState.Shared;
        using var simulationStateBridge = new SimulationStateBridge(host.EventBus, simulationState);
        var viewportToolModeState = ViewportToolModeState.Shared;
        using var viewportToolModeBridge = new ViewportToolModeBridge(host.EventBus, viewportToolModeState);
        var initialSettings = host.Settings.LoadAsync().GetAwaiter().GetResult();
        var themeState = new FrontendThemeState(initialSettings);
        using var themeSubscription = host.EventBus.Subscribe(editorEvent =>
        {
            try
            {
                if (editorEvent.Type == EditorEventTypes.SettingsChanged)
                {
                    themeState.Apply(host.Settings.LoadAsync().GetAwaiter().GetResult());
                }
                else if (editorEvent.Type == EditorEventTypes.ThemePreviewChanged)
                {
                    themeState.ApplyPreview(editorEvent.Payload);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[WARN] Failed to refresh frontend theme: {ex.Message}");
            }
        });
        using var paintRouter = new ViewportTilePaintRouter(host.EventBus, async request =>
        {
            try
            {
                var result = await host.Dispatcher.DispatchAsync(new CommandRequest(
                    request.CommandId,
                    JsonSerializer.SerializeToElement(new { x = request.X, y = request.Y })));
                if (!result.Success)
                {
                    // Backend rejections (gate off, no row selected, out of range)
                    // used to vanish silently; surface the CommandFailed message.
                    var message = result.Events
                        .Where(editorEvent => editorEvent.Type == EditorEventTypes.CommandFailed)
                        .Select(editorEvent => editorEvent.Payload.TryGetProperty("message", out var messageProperty)
                            ? messageProperty.GetString()
                            : null)
                        .FirstOrDefault(messageText => !string.IsNullOrWhiteSpace(messageText));
                    Console.Error.WriteLine($"[TilePaint] dispatch rejected ({result.Error}): {message ?? "no detail"}");
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[WARN] Viewport paint failed: {ex.Message}");
            }
        });

        async Task DispatchGizmoRequest(ViewportGizmoEditRequest request)
        {
            try
            {
                // transform.translate/transform.scale/transform.size carry final absolute values.
                // The gizmo dispatches under the "viewport.gizmo" source so the
                // Inspector can live-refresh on TransformChanged without filtering
                // its own property edits (A32).
                await host.Dispatcher.DispatchAsync(new CommandRequest(
                    request.CommandId,
                    JsonSerializer.SerializeToElement(new { entityId = request.EntityId, x = request.X, y = request.Y }),
                    Source: "viewport.gizmo"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[WARN] Viewport gizmo failed: {ex.Message}");
            }
        }
        var windows = new WindowBroadcaster();
        Thread? viewportThread = null;
        LauncherWindow? launcher = null;
        ToolWindowManager? tools = null;

        void StartViewport()
        {
            if (viewportThread is not null)
                return;

            void RaiseToolsAboveViewport()
            {
                try
                {
                    // Only the viewport moves: it is re-inserted below the
                    // bottom-most tool so the tool windows are never buried.
                    tools?.KeepBelow(
                        coordinator.TryGetViewportHandle(out var viewportHandle)
                            ? viewportHandle
                            : IntPtr.Zero);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[WARN] Tool-window z-order refresh failed: {ex.Message}");
                }
            }

            viewportThread = new Thread(() =>
            {
                try
                {
                    var game = new FrontendGame(
                        host.ViewportFrames,
                        state,
                        coordinator,
                        coordinator.SetViewportHandle,
                        simulationState,
                        paintRouter.Controller,
                        themeState,
                        cameraInput: null,
                        viewportToolModeState: viewportToolModeState,
                        gizmoDispatcher: request => _ = DispatchGizmoRequest(request),
                        viewportActivated: RaiseToolsAboveViewport);
                    game.Run();
                }
                catch (Exception exception)
                {
                    // A dead viewport thread surfaces as a silent freeze — record
                    // why before WER sees it.
                    WriteCrashLog($"Viewport thread {Environment.CurrentManagedThreadId}", exception);
                    throw;
                }
            })
            {
                IsBackground = true,
                Name = "T2D.Frontend.Viewport",
            };

            viewportThread.Start();
        }

        using var bridge = new BackendBridge(host.Dispatcher, host.EventBus, windows.Broadcast);        var session = new EditorSessionLifetime(
            state.RequestShutdown,
            () =>
            {
                try
                {
                    tools?.CloseAllForShutdown();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[WARN] Failed to close tool windows: {ex.Message}");
                }
            });

        using var toolOpenedSubscription = host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.ToolOpened && TryReadWindow(editorEvent.Payload, out var window))
                tools?.Open(window);
        });

        using var toolClosedSubscription = host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.ToolClosed && TryReadId(editorEvent.Payload, out var id))
                tools?.Close(id);
        });

        launcher = new LauncherWindow(
            options,
            bridge,
            coordinator,
            StartViewport,
            () =>
            {
                tools?.CloseAllForShutdown();
                session.OnShellClosing();
            });
        windows.SetLauncher(launcher.SendMessage);

        var nativeToolClosePublisher = new NativeToolClosePublisher(host.Dispatcher);
        var manager = new ToolWindowManager(options, bridge, (id, generation, geometry) =>
        {
            try
            {
                if (geometry is not null)
                    host.ToolSession.UpdateGeometry(id, geometry, generation);

                // Never sync-block the native window-teardown thread on the
                // dispatcher: the ToolClosed fan-out closes webviews reentrantly.
                _ = nativeToolClosePublisher.PublishIfClosedAsync(id, generation);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[WARN] Failed to persist tool window state for '{id}': {ex.Message}");
            }
        }, launcher.Invoke, null, () =>
            coordinator.TryGetShellHandle(out var ownerHandle) ? ownerHandle : IntPtr.Zero);
        tools = manager;
        windows.SetTools(manager.Broadcast);

        host.EditorShellRequested = _ => launcher.ActivateEditor();

        try
        {
            launcher.Run();
        }
        catch (Exception exception)
        {
            WriteCrashLog($"Main message pump thread {Environment.CurrentManagedThreadId}", exception);
            throw;
        }

        session.OnHostRunReturned();
        viewportThread?.Join(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// Writes one timestamped crash record (kind + full stack) beside the user
    /// settings and mirrors it to stderr. Never throws.
    /// </summary>
    private static void WriteCrashLog(string kind, Exception exception)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tesseract2D");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.WriteAllText(
                path,
                $"[{kind}] {DateTimeOffset.Now:O}\r\n{exception}");
            Console.Error.WriteLine($"[CRASH] {kind}: {exception}");
        }
        catch
        {
            // Crash reporting must never become the crash.
        }
    }

    private static bool TryReadWindow(JsonElement payload, out ToolWindowDto window)
    {
        window = null!;
        try
        {
            var candidate = payload.Deserialize<ToolWindowDto>(DtoOptions);
            if (candidate is null || string.IsNullOrWhiteSpace(candidate.Id))
                return false;

            window = candidate;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadId(JsonElement payload, out string id)
    {
        id = string.Empty;
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("id", out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        id = property.GetString() ?? string.Empty;
        return id.Length > 0;
    }
}
