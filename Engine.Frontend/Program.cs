using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Editor.Backend.Tools;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Frontend.Bridge;
using Engine.Frontend.Diagnostics;
using Engine.Frontend.Host;
using Engine.Frontend.Interop;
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

    private static readonly JsonSerializerOptions CamelCaseDtoOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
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

        // Crash evidence for native WebView2 fail-fasts (0xC000041D /
        // 0x80000003 inside EmbeddedBrowserWebView.dll): WER LocalDumps
        // (scripts/enable-crash-dumps.ps1) captures a full minidump of the
        // dying process. A managed vectored-exception handler was tried here
        // first (removed 2026-12-04): it must transition into managed code for
        // every exception raised on any thread, and on WebView2/Chromium
        // threads the CLR fatal-errors with "attempted to call a
        // UnmanagedCallersOnly method from managed code" — turning caught or
        // unrelated exceptions into editor-killing crashes while never
        // producing its own evidence file.
        var diagnosticsRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tesseract2D");
        using var logSink = SessionLogSink.Start(diagnosticsRoot);

        // WebView2 stability: pin one deterministic, shared user-data folder so
        // every Photino window joins a single browser process instead of racing
        // default-folder discovery, and route Chromium-side crash dumps next to
        // the session log so the real faulting component leaves evidence.
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_USER_DATA_FOLDER",
            Path.Combine(diagnosticsRoot, "WebView2"));
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            $"--crash-dumps-dir={Path.Combine(diagnosticsRoot, "WebView2CrashDumps")}");
        try
        {
            Directory.CreateDirectory(Path.Combine(diagnosticsRoot, "WebView2CrashDumps"));
        }
        catch
        {
            // A read-only profile must not block startup; dumps then land in
            // WebView2's default location.
        }

        Log.Info(
            $"[Shell] Frontend host starting (pid {Environment.ProcessId}).",
            "frontend",
            "lifecycle");

        var forwardedViewportInput = new ViewportInputForwarder();
        using var frameHub = new ViewportFrameHub();
        // Frame transport: JPEG goes over a loopback HTTP server consumed by a
        // native <img> (multipart/x-mixed-replace) instead of Photino
        // SendWebMessage, which leaks every payload buffer natively
        // (tryphotino/photino.Native #165). One small message announces the
        // port to the shell below, after the launcher window exists.
        using var frameServer = new ViewportFrameServer();
        frameServer.Start();
        frameHub.BindServer(frameServer);
        Log.Info(
            $"[Viewport] Frame hub ready (frame server port {frameServer.Port}).",
            "frontend",
            "viewport");
        var options = ShellOptions.CreateDefault(frameServer.Port);
        using var host = new EditorBackendHost(() => new EditorInputSource(forwardedViewportInput));
        // Launcher/editor folder pickers (open project, create-project parent
        // directory) go through this native dialog seam; see Shell/FolderPicker.
        host.FolderPicker = () => FolderPicker.Pick("Select Project Root Folder");
        host.InitializeAsync().GetAwaiter().GetResult();

        // The viewport paint path is not a catalog command, so the map tool
        // service receives the editor undo stack through this static route
        // (mirror of MapPaintRoute.Service). Tilemap strokes push coalesced
        // journal entries; map.undo / map.redo run the same stack.
        MapUndoRoute.UndoStack = host.Undo;

        var state = new ViewportRenderState();
        var coordinator = new ViewportWindowCoordinator(state, frameHub, forwardedViewportInput);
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
            // Click-painting no longer dispatches a catalog command ("map.tile.paint"
            // was removed in the tilemap trim); the viewport intent routes directly
            // to the internal MapToolService tool primitives. This handler mirrors
            // the old command pipeline: publish MapTileChanged with the refreshed
            // picker payload so the webview tool and paint router stay in sync, and
            // mark the scene dirty like every other map write (only when the tool
            // actually mutated the grid).
            // Failures publish MapPaintRejected so the Tilemap tool can surface the
            // reason in the UI; console logging alone left rejected clicks silent.
            void PublishPaintRejected(string message)
            {
                try
                {
                    host.EventBus.Publish(new EditorEvent(
                        EditorEventTypes.MapPaintRejected,
                        JsonSerializer.SerializeToElement(new { message }, CamelCaseDtoOptions),
                        "viewport.tilepaint"));
                }
                catch
                {
                    // Reporting must never mask the original failure.
                }
            }

            try
            {
                var service = MapPaintRoute.Service;
                if (service is null)
                {
                    Console.Error.WriteLine("[TilePaint] no tilemap backend registered; paint dropped");
                    PublishPaintRejected("No tilemap backend is registered; the paint was dropped.");
                    return;
                }

                var result = service.ApplyViewportTool(new ViewportToolIntent(
                    request.Tool,
                    request.BrushSize,
                    request.Phase,
                    request.X,
                    request.Y));
                var payload = JsonSerializer.SerializeToElement(result.Picker, CamelCaseDtoOptions);
                host.EventBus.Publish(new EditorEvent(
                    EditorEventTypes.MapTileChanged,
                    payload,
                    "viewport.tilepaint"));
                if (result.Mutated)
                {
                    host.Dirty.MarkDirty("viewport.tilepaint");
                }
            }
            catch (CommandBlockedException ex)
            {
                // Gate off (paint mode disabled, Tilemap tool closed, playing).
                Console.Error.WriteLine($"[TilePaint] blocked: {ex.Message}");
                PublishPaintRejected(ex.Message);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[WARN] Viewport paint failed: {ex.Message}");
                PublishPaintRejected($"Viewport paint failed: {ex.Message}");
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
        async Task DispatchSimulationStop()
        {
            try
            {
                // The native Ctrl+P chord fires on the viewport thread; route
                // the stop through the command dispatcher like gizmo edits do
                // so session state stays on the backend thread.
                await host.Dispatcher.DispatchAsync(new CommandRequest(
                    "simulation.stop",
                    JsonSerializer.SerializeToElement(new { }),
                    Source: "viewport.playmode"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[WARN] Viewport stop chord failed: {ex.Message}");
            }
        }

        // Shared teardown gate for the shell webview: closed while the window
        // is closing or its webview is reloading (editor activation, return
        // to launcher) so message send sites drop instead of queueing into a
        // webview whose native buffer would flush fatally inside the message
        // loop (2026-12-14 crash).
        var shellGate = new ShellWebviewGate();
        var windows = new WindowBroadcaster(shellGate);
        Thread? viewportThread = null;
        LauncherWindow? launcher = null;
        ToolWindowManager? tools = null;

        // Editor clipboard bridge: composited copy requests are forwarded to
        // the React shell via a small shell message (fulfilled with
        // navigator.clipboard.writeText / execCommand fallback); paste text
        // flows the other way through viewport-input kind "paste".
        Clipboard.Backend = new EditorClipboardBackend(
            () => coordinator.IsComposited,
            message =>
            {
                var target = launcher;
                if (target is null)
                    return false;
                target.SendMessage(message);
                return true;
            });

        void StartViewport()
        {
            if (viewportThread is not null)
                return;

            viewportThread = new Thread(() =>
            {
                // The shell window (created under Photino/WebView2's thread DPI
                // context) and the SDL viewport window must share a DPI awareness
                // mode or in-process SetParent fails with ERROR_INVALID_STATE.
                // Align the viewport thread BEFORE MonoGame creates its window.
                var shellDpiContext = coordinator.TryGetShellHandle(out var shellDpiHandle)
                    ? Win32Window.AlignThreadDpiAwarenessToWindow(shellDpiHandle)
                    : IntPtr.Zero;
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
                        shaderPreview: host.ShaderPreview,
                        tilemapOverlayState: paintRouter.OverlayState,
                        simulationStopRequest: () => _ = DispatchSimulationStop());
                    game.Run();
                }
                catch (Exception exception)
                {
                    // A dead viewport thread surfaces as a silent freeze — record
                    // why before WER sees it.
                    WriteCrashLog($"Viewport thread {Environment.CurrentManagedThreadId}", exception);
                    throw;
                }
                finally
                {
                    Win32Window.RestoreThreadDpiAwareness(shellDpiContext);
                }
            })
            {
                IsBackground = true,
                Name = "T2D.Frontend.Viewport",
            };

            viewportThread.Start();
        }

        using var bridge = new BackendBridge(host.Dispatcher, host.EventBus, windows.Broadcast, shellGate: shellGate);        var session = new EditorSessionLifetime(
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
                // A WM_CLOSE reaching the shell window quits the whole process;
                // record the intent so a future silent close can be separated
                // from a user-initiated exit in the session log.
                Log.Info(
                    "[Shell] Shell window close requested; tearing down viewport and tool windows.",
                    "frontend",
                    "lifecycle");
                try
                {
                    tools?.CloseAllForShutdown();
                }
                catch (Exception ex)
                {
                    Log.Error($"[Shell] Failed to close tool windows: {ex.Message}", "frontend", "lifecycle");
                }

                session.OnShellClosing();
            },
            onReturnToLauncher: () =>
            {
                // Tool windows are separate webviews served by the project
                // session; none may survive a return to the launcher, where no
                // project is open. CloseAll (not the shutdown variant) lets
                // each window publish its normal ToolClosed bookkeeping so the
                // next project starts with a clean tool session.
                try
                {
                    tools?.CloseAll();
                }
                catch (Exception ex)
                {
                    Log.Error(
                        $"[Shell] Failed to close tool windows on return to launcher: {ex.Message}",
                        "frontend",
                        "lifecycle");
                }
            },
            shellGate);
        windows.SetLauncher(launcher.SendMessage);
        // Announce the frame server port to the React shell (one small message,
        // far below the chunk threshold — the transport-swap design keeps all
        // high-volume JPEG traffic on the loopback HTTP server).
        if (frameServer.Port > 0)
        {
            launcher.SendMessage(
                JsonSerializer.Serialize(new { type = "viewport-frame-server", port = frameServer.Port }));
        }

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
                if (DiagnosticSwitches.ToolDiag)
                {
                    Engine.Core.Utilities.Log.Info(
                        $"[Diag] native close publisher dispatched for '{id}' (generation {generation})",
                        "frontend",
                        "diag");
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[WARN] Failed to persist tool window state for '{id}': {ex.Message}");
            }
        }, launcher.Invoke, null, () =>
            coordinator.TryGetShellHandle(out var ownerHandle) ? ownerHandle : IntPtr.Zero,
        shellGate, windows.Broadcast);
        tools = manager;
        windows.SetTools(manager.Broadcast);

        host.EditorShellRequested = _ =>
        {
            RestorePersistedTools(manager, host.ToolSession);
            launcher.ActivateEditor();
        };

        try
        {
            launcher.Run();
        }
        catch (Exception exception)
        {
            // Photino's message pump is already dead when this throws (a
            // native fault flushing queued web messages inside WaitForClose,
            // 2026-12-14). Rethrowing crashes the process before the
            // exit-time teardown below can run — session notify, viewport
            // thread join, tool shutdown, host dispose, child-process kill —
            // so log the crash and fall through to that teardown instead.
            // The exit code stays non-zero so failures remain visible.
            WriteCrashLog($"Main message pump thread {Environment.CurrentManagedThreadId}", exception);
            Environment.ExitCode = 1;
            Log.Error(
                $"[Shell] Launcher message pump crashed: {exception.GetType().Name}: {exception.Message}",
                "frontend",
                "lifecycle");
        }

        session.OnHostRunReturned();
        viewportThread?.Join(TimeSpan.FromSeconds(2));

        // Exit-time teardown, strictly ordered. The shell-close callback already
        // ran CloseAllForShutdown on the pump thread; this pass is the safety
        // net for exit paths that skipped it and does the post-pump direct
        // destroy for windows the dead Photino loop can no longer close.
        // Webviews must be gone before the process exits, spawned editor-owned
        // child processes are killed last so nothing re-enters a torn-down host.
        try
        {
            tools?.Shutdown(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Log.Error($"[Shell] Tool window shutdown failed: {ex.Message}", "frontend", "lifecycle");
        }

        try
        {
            host.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"[Shell] Backend host dispose failed: {ex.Message}", "frontend", "lifecycle");
        }

        Editor.Backend.Processes.EditorProcessRegistry.KillAllOnExit();
    }

    /// <summary>
    /// Recreates native tool windows for the tools persisted open by the
    /// previous run. ToolSession.InitializeAsync seeds the backend session from
    /// settings, but native windows are only ever created by ToolOpened events
    /// — which nothing emits at startup, so a restored tool (e.g. input-actions)
    /// reported isOpen while owning no window and clicking its chip closed
    /// instead of opened. Runs on the first editor-shell activation so the
    /// launcher stays clean and tools.open/tools.close paths behave normally.
    /// </summary>
    private static void RestorePersistedTools(ToolWindowManager manager, ToolSession toolSession)
    {
        try
        {
            var windows = toolSession.ListWindows();
            if (windows.Count == 0)
                return;

            manager.OpenAll(windows);
            Log.Info(
                $"[Shell] Restored {windows.Count} open tool window(s) from the previous session.",
                "frontend",
                "lifecycle");
        }
        catch (Exception ex)
        {
            Log.Error(
                $"[Shell] Failed to restore persisted tool windows: {ex.GetType().Name}: {ex.Message}",
                "frontend",
                "lifecycle");
        }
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
