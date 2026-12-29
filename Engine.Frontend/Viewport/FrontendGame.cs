using Editor.Backend.Maps;
using Editor.Backend.Scenes;
using Editor.Backend.Viewport;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Frontend.Interop;
using Engine.Frontend.Host;
using Engine.Frontend.Shell;
using Engine.Frontend.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XnaViewport = Microsoft.Xna.Framework.Graphics.Viewport;

namespace Engine.Frontend.Viewport;

public sealed class FrontendGame : Game
{
    private const float TargetTickTime = 1f / 60f;

    private readonly GraphicsDeviceManager _graphics;
    private readonly IEditorViewportFrameSource _frameSource;
    private readonly ViewportRenderState _state;
    private readonly ViewportWindowCoordinator _coordinator;
    private readonly Action<IntPtr> _viewportHandleReady;
    private readonly ViewportSimulationState _simulationState;
    private readonly ViewportTilePaintController? _paintController;
    private readonly ViewportToolModeState _viewportToolModeState;
    private readonly Action<ViewportGizmoEditRequest>? _gizmoDispatcher;
    private readonly FrontendThemeState _theme;
    private readonly ShaderPreviewService? _shaderPreview;
    private IntPtr _win32Handle;
    private SpriteBatch? _spriteBatch;
    private Texture2D? _pixel;
    private FrontendViewportRenderer? _renderer;
    private ViewportCameraController _cameraController;
    private ViewportGizmoController _gizmoController = new();
    private readonly TilemapOverlayState? _tilemapOverlayState;
    private readonly Action? _simulationStopRequest;
    private InputManager? _activeInput;
    private float _physicsAccumulator;
    private (int X, int Y)? _lastPaintedCell;
    // Slot rectangle relative to the shell client origin. Keeping it relative
    // means a shell move needs no viewport work: Windows moves the child window
    // with its parent, and the target rectangle follows the current shell origin.
    private ViewportPlacement? _desiredPlacement;
    private ViewportPlacement? _desiredRelativePlacement;
    private ViewportPlacement? _lastAppliedPlacement;
    private ViewportPlacement? _lastClampedPlacement;
    private int _geometryRetryFrames;
    private bool _win32HandleResolved;
    private IntPtr _attachedShellHandle;
    private IntPtr _attachFailureLoggedShell;
    private long _lastCompositorFrameTick;
    private bool _compositorErrorLogged;
    private MouseState _lastMouseState;
    private bool _lastCtrlPDown;
    private readonly Action _beforeSceneUpdate;
    private EditorViewportFrame _currentFrame;
    private GameHost _host = null!;
    private float _currentDeltaTime;

    public FrontendGame(
        IEditorViewportFrameSource frameSource,
        ViewportRenderState state,
        ViewportWindowCoordinator coordinator,
        Action<IntPtr> viewportHandleReady,
        ViewportSimulationState? simulationState = null,
        ViewportTilePaintController? paintController = null,
        FrontendThemeState? theme = null,
        IViewportCameraInput? cameraInput = null,
        ViewportToolModeState? viewportToolModeState = null,
        Action<ViewportGizmoEditRequest>? gizmoDispatcher = null,
        ShaderPreviewService? shaderPreview = null,
        TilemapOverlayState? tilemapOverlayState = null,
        Action? simulationStopRequest = null)
    {
        _frameSource = frameSource ?? throw new ArgumentNullException(nameof(frameSource));
        _state = state;
        _coordinator = coordinator;
        _viewportHandleReady = viewportHandleReady;
        _simulationState = simulationState ?? ViewportSimulationState.Shared;
        _paintController = paintController;
        _viewportToolModeState = viewportToolModeState ?? ViewportToolModeState.Shared;
        _gizmoDispatcher = gizmoDispatcher;
        _theme = theme ?? new FrontendThemeState();
        _shaderPreview = shaderPreview;
        _tilemapOverlayState = tilemapOverlayState;
        _simulationStopRequest = simulationStopRequest;
        // Do not pin a back-buffer size: the shell-owned slot drives the window size.
        _graphics = new GraphicsDeviceManager(this);
        // DesktopGL wipes the default framebuffer the moment any render target
        // is bound: the back buffer's default RenderTargetUsage is Discard and
        // the GL path actually invalidates it on target switches, while DirectX
        // hosts keep the contents. The editor frame interleaves render-target
        // passes with back-buffer draws (the lighting pass binds its lightmap
        // right after the world flush; tilemap chunk bakes bind mid-batch), so
        // the back buffer must be preserved or everything drawn before the
        // switch is lost — the "tilemap renders black" bug.
        _graphics.PreparingDeviceSettings += (_, args) =>
            args.GraphicsDeviceInformation.PresentationParameters.RenderTargetUsage =
                RenderTargetUsage.PreserveContents;

        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        _cameraController = new ViewportCameraController(cameraInput ?? new SessionViewportCameraInput(() => _activeInput));
        _beforeSceneUpdate = BeforeSceneUpdate;
    }

    private void BeforeSceneUpdate()
    {
        var frame = _currentFrame;
        var deltaTime = _currentDeltaTime;
        frame.Session.SetViewport(GraphicsDevice.Viewport);
        frame.Scene?.Systems.GetSystem<UIInputSystem>()?.SetViewport(GraphicsDevice.Viewport);
        var suppressCamera = _gizmoController.ShouldSuppressEditorInput;
        _cameraController.Update(frame.Session.EditorCamera, deltaTime, _simulationState.PlayModeActive || suppressCamera);

        while (frame.PlayModeActive && _physicsAccumulator >= TargetTickTime)
        {
            _host.TickUpdate(TargetTickTime);
            _physicsAccumulator -= TargetTickTime;
        }

        // Profiler tool: feed the spiral-of-death signal per frame.
        _host.ReportFixedStepAccumulator(_physicsAccumulator * 1000.0);
    }

    protected override void Initialize()
    {
        base.Initialize();

        Window.Title = "Tesseract2D — Scene Viewport";

        try
        {
            // The shell reserves an exact rectangle; a border would push the GL
            // client area out of alignment with that rectangle.
            SdlWindow.SetBordered(Window.Handle, false);

            _win32Handle = SdlWindow.GetWin32Handle(Window.Handle);
            if (_win32Handle == IntPtr.Zero)
                Console.WriteLine("[Frontend] Could not resolve a Win32 handle for the MonoGame viewport.");
            else
            {
                _viewportHandleReady(_win32Handle);
                EnsureViewportAttached();
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.WriteLine($"[Frontend] SDL interop unavailable: {exception.Message}");
        }
    }

    protected override void LoadContent()
    {
        _spriteBatch = new SpriteBatch(GraphicsDevice);
        _pixel = new Texture2D(GraphicsDevice, 1, 1);
        _pixel.SetData([Color.White]);
        _renderer = new FrontendViewportRenderer(GraphicsDevice, _spriteBatch, Content, _simulationState, _theme);
        _frameSource.SetRenderer((scene, session) =>
        {
            if (_frameSource.TryGetFrame(out var frame))
                _renderer.Render(scene, session, frame);
            else
                _renderer.Render(scene, session);
        });
    }

    protected override void UnloadContent()
    {
        _renderer?.Dispose();
        _pixel?.Dispose();
        base.UnloadContent();
    }

    protected override void Update(GameTime gameTime)
    {
        EnsureViewportAttached();

        if (_coordinator.ApplyPending() is { } applied)
        {
            _desiredPlacement = applied;
            _desiredRelativePlacement = ToShellClientPlacement(applied);
        }

        // The slot report is relative to the shell client area; the viewport is
        // a child window, so Windows moves it with the shell during drags. Only
        // slot changes (layout/resize) need placement work; keep the placement
        // clamped to the shell client rectangle so a stale slot report can never
        // paint outside the editor.
        if (_desiredPlacement is not null && _desiredRelativePlacement is { } desired)
            EnsureViewportGeometry(desired);

        // SDL/MonoGame can show its window again during device/resize changes;
        // re-assert the shell's requested visibility (hidden while composited or
        // occluded) every frame so a re-show cannot cover the DOM viewport.
        var viewportHandle = ResolveViewportHandle();
        if (viewportHandle != IntPtr.Zero)
        {
            var targetHidden = _coordinator.TargetHidden;
            var visible = Win32Window.IsVisible(viewportHandle);
            if (targetHidden && visible)
                Win32Window.Hide(viewportHandle);
            else if (!targetHidden && !visible)
                Win32Window.Show(viewportHandle);
        }

        // A click in the native viewport child does not activate the top-level
        // shell, so focus the SDL window explicitly for keyboard input.
        var mouseState = Mouse.GetState();
        var pressed = mouseState.LeftButton == ButtonState.Pressed ||
            mouseState.RightButton == ButtonState.Pressed ||
            mouseState.MiddleButton == ButtonState.Pressed;
        var wasPressed = _lastMouseState.LeftButton == ButtonState.Pressed ||
            _lastMouseState.RightButton == ButtonState.Pressed ||
            _lastMouseState.MiddleButton == ButtonState.Pressed;
        if (pressed && !wasPressed && Win32Window.IsCursorOverWindow(ResolveViewportHandle()))
            Win32Window.Focus(ResolveViewportHandle());
        _lastMouseState = mouseState;

        // Unity-style Ctrl+P stop chord for the native viewport fallback: while
        // the viewport owns keyboard focus there is no React key stream to
        // intercept it, so detect the edge here and route the stop through the
        // command dispatcher. Gated on native view because in composited mode
        // React intercepts Ctrl+P (double-stop guard).
        var keyboardState = Keyboard.GetState();
        var ctrlP = _simulationState.PlayModeActive &&
            keyboardState.IsKeyDown(Keys.P) &&
            (keyboardState.IsKeyDown(Keys.LeftControl) || keyboardState.IsKeyDown(Keys.RightControl));
        if (ctrlP && !_lastCtrlPDown && !_coordinator.IsComposited)
            _simulationStopRequest?.Invoke();
        _lastCtrlPDown = ctrlP;

        if (_state.ShutdownRequested)
        {
            Exit();
            return;
        }

        try
        {
            if (!_frameSource.TryGetFrame(out var frame))
            {
                _gizmoController.Clear();
                _activeInput = null;
                base.Update(gameTime);
                return;
            }

            // One capture per host frame. Gizmos, paint, the editor camera and the
            // engine all read this snapshot instead of querying devices separately.
            frame.Session.UpdateInput();
            _activeInput = frame.Session.InputManager;

            // Project-resolution letterbox: the GPU viewport points at the game area
            // for the rest of the frame. Camera2D applies the origin offset when
            // converting raw device pixels, and GPU frustum clipping keeps scene
            // content out of the letterbox bars.
            var gameViewport = ComputeGameViewport(frame);
            GraphicsDevice.Viewport = gameViewport;

            var paintSuppressedByGizmo = HandleGizmoInput(frame);
            HandlePaintInput(frame, paintSuppressedByGizmo, gameViewport, gameTime.TotalGameTime.TotalSeconds);

            if (!string.Equals(Content.RootDirectory, frame.ContentRoot, StringComparison.Ordinal))
                Content.RootDirectory = frame.ContentRoot;

            // Shader preview renders run on this thread (the process's only GL
            // context owner), like the paint controller's per-frame work; jobs
            // are queued by the command bridge and awaited there. Services (not
            // Content) is handed over because the game ContentManager is
            // transient during device resets.
            if (_shaderPreview is not null && _spriteBatch is not null)
            {
                try
                {
                    _shaderPreview.PumpPending(GraphicsDevice, _spriteBatch, Services);
                }
                catch (Exception pumpException)
                {
                    Log.Error(
                        $"[Viewport] Shader preview pump failed: {pumpException.Message}",
                        source: "FrontendGame",
                        category: "Content");
                }
            }

            frame.Host.Context.PlayState = frame.PlayModeActive;
            var deltaTime = Math.Min((float)gameTime.ElapsedGameTime.TotalSeconds, 0.25f);
            if (frame.PlayModeActive)
                _physicsAccumulator += deltaTime;
            else
                _physicsAccumulator = 0f;

            // Snapshot the resolved host so a mid-frame replacement cannot change the
            // target of the fixed ticks scheduled in the callback. Update invokes the
            // callback synchronously, so these per-frame fields are stable during it.
            _currentFrame = frame;
            _host = frame.Host;
            _currentDeltaTime = deltaTime;
            frame.Host.Update(deltaTime, _beforeSceneUpdate, captureInput: false);
        }
        catch (Exception exception)
        {
            // A play-mode frame that throws once will rethrow every frame (the
            // loop keeps rendering a live-but-dead simulation), so the log entry
            // must carry enough detail to name the failing site without a
            // debugger attached.
            Log.Error(
                $"[Viewport] Live update failed: {exception.Message}",
                source: "FrontendGame",
                category: "Viewport",
                data: new Dictionary<string, object?>
                {
                    ["exceptionType"] = exception.GetType().FullName,
                    ["stackTrace"] = exception.StackTrace,
                    ["innerException"] = exception.InnerException?.Message,
                });
        }

        base.Update(gameTime);
    }

    /// <summary>
    /// Converts a screen-space placement from the shell slot report into a slot
    /// rectangle relative to the shell client origin.
    /// </summary>
    private ViewportPlacement ToShellClientPlacement(ViewportPlacement placement)
    {
        if (_coordinator.TryGetShellHandle(out var shellHandle) &&
            Win32Window.TryGetClientRect(shellHandle, out var shellX, out var shellY, out _, out _))
        {
            return new ViewportPlacement(
                placement.X - shellX,
                placement.Y - shellY,
                placement.Width,
                placement.Height);
        }

        return placement;
    }

    /// <summary>
    /// Reparents the viewport window under the shell window once both handles
    /// exist. The shell handle can arrive after the viewport starts, so this is
    /// retried from Update until it succeeds.
    /// </summary>
    private void EnsureViewportAttached()
    {
        var viewportHandle = ResolveViewportHandle();
        if (viewportHandle == IntPtr.Zero ||
            !_coordinator.TryGetShellHandle(out var shellHandle))
        {
            return;
        }

        if (_attachedShellHandle == shellHandle &&
            Win32Window.GetParentWindow(viewportHandle) == shellHandle)
        {
            return;
        }

        if (_attachedShellHandle == shellHandle)
            _attachedShellHandle = IntPtr.Zero;

        if (!Win32Window.TryAttachAsChild(viewportHandle, shellHandle, out var failure))
        {
            if (_attachFailureLoggedShell != shellHandle)
            {
                _attachFailureLoggedShell = shellHandle;
                Log.Warning(
                    $"[Viewport] Could not attach the viewport as a shell child "
                    + $"(viewport=0x{viewportHandle.ToInt64():X}, shell=0x{shellHandle.ToInt64():X}): {failure}. "
                    + "Falling back to tracking the slot from the game loop.",
                    source: "ViewportResize",
                    category: "Viewport");
            }

            return;
        }

        _attachedShellHandle = shellHandle;
        Log.Info(
            "[Viewport] Attached the native viewport window as a shell child window.",
            source: "ViewportResize",
            category: "Viewport");
    }

    /// <summary>
    /// Keeps the native viewport window on the shell-owned slot. When the child
    /// attach succeeded, Windows moves and clips it with the editor and this
    /// only applies slot changes. If attaching failed, it falls back to the old
    /// top-level tracking path so the viewport still follows (with drag lag).
    /// </summary>
    private void EnsureViewportGeometry(ViewportPlacement desiredSlot)
    {
        var viewportHandle = ResolveViewportHandle();
        if (viewportHandle == IntPtr.Zero)
            return;

        if (!_coordinator.TryGetShellHandle(out var shellHandle) ||
            !Win32Window.TryGetClientRect(shellHandle, out var shellX, out var shellY, out var shellWidth, out var shellHeight))
        {
            return;
        }

        var isChild = _attachedShellHandle == shellHandle &&
            Win32Window.GetParentWindow(viewportHandle) == shellHandle;
        var desired = isChild
            ? new ViewportPlacement(
                shellX + desiredSlot.X,
                shellY + desiredSlot.Y,
                desiredSlot.Width,
                desiredSlot.Height)
            : _desiredPlacement ?? new ViewportPlacement(
                shellX + desiredSlot.X,
                shellY + desiredSlot.Y,
                desiredSlot.Width,
                desiredSlot.Height);
        var shell = new System.Drawing.Rectangle(shellX, shellY, shellWidth, shellHeight);
        var target = desired.ClampTo(shell);
        if (target != desired && target != _lastClampedPlacement)
        {
            _lastClampedPlacement = target;
            Log.Info(
                $"[ViewportResize] clamped slot {desired.Width}x{desired.Height} at {desired.X},{desired.Y} "
                + $"to the shell client {shellWidth}x{shellHeight} at {shellX},{shellY} "
                + $"(now {target.Width}x{target.Height} at {target.X},{target.Y})",
                source: "ViewportResize",
                category: "Viewport",
                data: new Dictionary<string, object?>
                {
                    ["desiredWidth"] = desired.Width,
                    ["desiredHeight"] = desired.Height,
                    ["shellWidth"] = shellWidth,
                    ["shellHeight"] = shellHeight,
                    ["appliedWidth"] = target.Width,
                    ["appliedHeight"] = target.Height,
                });
        }

        var clientMatches = Win32Window.TryGetClientRect(viewportHandle, out var actualX, out var actualY, out var actualWidth, out var actualHeight) &&
            actualX == target.X && actualY == target.Y &&
            actualWidth == target.Width && actualHeight == target.Height;
        var backBufferMatches =
            _graphics.PreferredBackBufferWidth == target.Width &&
            _graphics.PreferredBackBufferHeight == target.Height;
        if (clientMatches && backBufferMatches)
            return;

        // Retry at most twice a second when the window refuses a target: avoid
        // hammering SetWindowPos/ApplyChanges from the game loop.
        if (_lastAppliedPlacement == target && ++_geometryRetryFrames < 30)
            return;

        _geometryRetryFrames = 0;

        if (!backBufferMatches)
        {
            _graphics.PreferredBackBufferWidth = target.Width;
            _graphics.PreferredBackBufferHeight = target.Height;
            _graphics.ApplyChanges();
        }

        if (!clientMatches)
        {
            SdlWindow.SetSize(Window.Handle, target.Width, target.Height);
            if (isChild)
            {
                Win32Window.MoveChildClientTo(
                    viewportHandle,
                    target.X - shellX,
                    target.Y - shellY,
                    target.Width,
                    target.Height);
            }
            else
            {
                Win32Window.MoveClientTo(viewportHandle, target.X, target.Y, target.Width, target.Height);
            }
        }

        if (_lastAppliedPlacement == target)
            return;

        // Applied placement is not logged: the target is in shell client space
        // and can change every frame while the editor is being resized.
        _lastAppliedPlacement = target;
    }

    /// <summary>
    /// Re-resolves the MonoGame Win32 handle when the cached one is gone (for
    /// example after a device/window reset) and re-registers it with the
    /// coordinator so viewport tooling and the shell keep their target.
    /// </summary>
    private IntPtr ResolveViewportHandle()
    {
        if (_win32Handle != IntPtr.Zero && Win32Window.IsWindow(_win32Handle))
            return _win32Handle;

        if (_win32HandleResolved && _win32Handle == IntPtr.Zero)
            return IntPtr.Zero;

        _win32HandleResolved = true;
        var resolved = SdlWindow.GetWin32Handle(Window.Handle);
        if (resolved == IntPtr.Zero)
            return IntPtr.Zero;

        _win32Handle = resolved;
        _viewportHandleReady(resolved);
        _coordinator.SetViewportHandle(resolved);
        return resolved;
    }

    private bool HandleGizmoInput(EditorViewportFrame frame)
    {
        if (_simulationState.PlayModeActive)
        {
            _gizmoController.Clear();
            return false;
        }

        var mode = _viewportToolModeState.Mode;
        if (string.Equals(mode, ViewportToolModes.TilePaint, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(frame.SelectedId))
        {
            _gizmoController.Clear();
            return false;
        }

        var selected = frame.Scene.Entities.GetSerializableEntities()
            .FirstOrDefault(candidate => candidate is not null &&
                string.Equals(candidate.Id.ToString("D"), frame.SelectedId, StringComparison.OrdinalIgnoreCase));
        var transform = selected?.GetComponent<TransformComponent>();
        if (transform is null)
        {
            _gizmoController.Clear();
            return false;
        }

        var input = frame.Session.InputManager;
        var snapshot = new ViewportGizmoInputSnapshot(
            input.IsLeftButtonDown,
            input.MousePosition,
            input.PreviousMousePosition,
            frame.Session.EditorCamera,
            GraphicsDevice.Viewport,
            new ViewportGizmoTarget(
                transform.WorldPosition.X,
                transform.WorldPosition.Y,
                transform.Size.X,
                transform.Size.Y,
                transform.Scale.X,
                transform.Scale.Y,
                transform.RenderTopLeft.X,
                transform.RenderTopLeft.Y),
            mode,
            Enabled: true,
            PreviousLeftDown: input.PreviousLeftButtonDown);

        var request = _gizmoController.Update(snapshot, frame.SelectedId!);
        if (request is not null)
            _gizmoDispatcher?.Invoke(request);

        return _gizmoController.ShouldSuppressEditorInput;
    }

    /// <summary>
    /// Resolves the letterboxed game rectangle for this frame from the project's
    /// authored target resolution (<c>ProjectManifest.Rendering.TargetWidth/Height</c>).
    /// A manifest without a positive target keeps the full-window free aspect.
    /// </summary>
    private XnaViewport ComputeGameViewport(EditorViewportFrame frame)
    {
        var (targetWidth, targetHeight) = ViewportLayout.GetTargetResolution(
            frame.Host.Context.CurrentProjectManifest);
        // A36: the camera FOV gizmo describes the authored game view, which is
        // defined by the project target resolution — not by the editor window.
        if (_renderer is not null)
            _renderer.TargetResolution = (targetWidth, targetHeight);
        var backBuffer = GraphicsDevice.PresentationParameters;
        var fit = ViewportLayout.Fit(
            backBuffer.BackBufferWidth,
            backBuffer.BackBufferHeight,
            targetWidth,
            targetHeight);

        return new XnaViewport(fit.X, fit.Y, Math.Max(1, fit.Width), Math.Max(1, fit.Height));
    }

    /// <summary>
    /// Forwards tool intents per left-button press/drag/release while in editor
    /// mode. The cell-to-command mapping itself lives in the injectable
    /// controller so no MonoGame loop is needed to test it. Simulation gating
    /// from Task 3 is preserved. Paint samples are game-area local: the
    /// letterbox origin is subtracted first. Also tracks the cursor's world
    /// position every frame for the Phase 3a overlay brush, and feeds the
    /// painted-cell flash on a successful footprint paint.
    /// </summary>
    private void HandlePaintInput(EditorViewportFrame frame, bool suppressedByGizmo, XnaViewport gameViewport, double nowSeconds)
    {
        var input = frame.Session.InputManager;
        var buttonHeld = input.IsLeftButtonDown;
        var clickStarted = buttonHeld && !input.PreviousLeftButtonDown;
        var clickEnded = !buttonHeld && input.PreviousLeftButtonDown;

        if (_paintController is null || _simulationState.PlayModeActive || suppressedByGizmo)
        {
            // No paint path this frame: the hover ghost must never go stale.
            _paintController?.ClearHover();
            if (clickStarted)
            {
                // These early gates previously dropped clicks silently; say why.
                Log.Info(
                    $"[TilePaint] click dropped: playing={_simulationState.PlayModeActive} "
                    + $"gizmoSuppressed={suppressedByGizmo} controller={(_paintController is null ? "missing" : "ready")}",
                    source: "TilePaint",
                    category: "Viewport");
            }

            // The stroke stays open on the backend; the next press commits it
            // before opening a new one (no edits are ever dropped).
            return;
        }

        if (!string.Equals(_viewportToolModeState.Mode, ViewportToolModes.TilePaint, StringComparison.Ordinal))
        {
            // Not the paint tool: hover tracking is meaningless.
            _paintController.ClearHover();
            return;
        }

        // Click → world via the origin-aware editor camera: pan, zoom, and the
        // letterbox offset are all honored (ScreenToWorld subtracts the game
        // viewport origin itself). The controller then maps world → cell.
        // Hover is updated whether or not the button is held so the overlay
        // brush follows the cursor.
        var world = frame.Session.EditorCamera.ScreenToWorld(input.MousePosition, gameViewport);
        _paintController.SetHover(world.X, world.Y);

        // Button release completes shape tools (rect/line fill, marquee) and
        // commits the backend's coalesced undo entry.
        if (clickEnded)
        {
            _paintController.TryPaint(world.X, world.Y, MapStrokePhase.Release);
            _lastPaintedCell = null;
            return;
        }

        if (!buttonHeld)
        {
            _lastPaintedCell = null;
            return;
        }

        var cellUnits = Math.Max(1, _paintController.CellPixels);
        var cell = (
            (int)Math.Floor(world.X / cellUnits),
            (int)Math.Floor(world.Y / cellUnits));

        // WinForms parity: paint on click and continuously while held, one
        // command per cell change rather than one per frame. The controller
        // picks the stroke phase (press/drag) and dedupes drag samples.
        var dispatched = false;
        if (clickStarted || _lastPaintedCell is null || _lastPaintedCell.Value != cell)
        {
            dispatched = _paintController.TryPaint(
                world.X,
                world.Y,
                clickStarted ? MapStrokePhase.Press : MapStrokePhase.Drag);
            if (dispatched && _paintController.LastPaintedCell is { } paintedCell)
            {
                // Brief highlight of the cell the paint just landed in.
                _tilemapOverlayState?.NotePaintedCell(paintedCell.X, paintedCell.Y, nowSeconds);
            }
        }

        if (clickStarted || (dispatched && _lastPaintedCell != cell))
        {
            Log.Info(
                $"[TilePaint] {(clickStarted ? "click" : "drag")} "
                + $"mouse=({input.MousePosition.X:0},{input.MousePosition.Y:0}) "
                + $"world=({world.X:0.##},{world.Y:0.##}) cell=({cell.Item1},{cell.Item2}) "
                + $"dispatched={dispatched} paintMode={_paintController.Enabled} cellUnits={cellUnits}",
                source: "TilePaint",
                category: "Viewport");
        }

        _lastPaintedCell = cell;
    }

    protected override void Draw(GameTime gameTime)
    {
        // Pre-render snapshot of whether this frame plays: PumpScreenshotCapture
        // uses it below so waitForFirstFrame captures can never pick up a mode
        // flip that landed mid-render.
        var playingFrame = false;
        try
        {
            if (!_frameSource.TryGetFrame(out var frame))
            {
                DrawPlaceholder(gameTime);
                return;
            }

            playingFrame = frame.PlayModeActive;

            if (_renderer is not null)
            {
                // Phase 3a: compose the tilemap overlay snapshot once per frame;
                // the renderer only gates and draws it.
                _renderer.TilemapOverlayFrame = BuildTilemapOverlayFrame(gameTime.TotalGameTime.TotalSeconds);
                _renderer.Render(frame.Scene, frame.Session, frame);
            }
            else
                frame.Host.Render();
        }
        catch (Exception exception)
        {
            Log.Error(
                $"[Viewport] Live render failed: {exception.Message}",
                source: "FrontendGame",
                category: "Viewport");
            DrawPlaceholder(gameTime);
            return;
        }

        // Scene-view screenshots for the AI bridge are captured here: after the
        // scene render and before the frame is presented, so the backbuffer
        // readback sees exactly the frame just drawn (like the shader-preview
        // pump, queued by command threads and drained on this GL-owner thread).
        if (_shaderPreview is not null)
        {
            try
            {
                _shaderPreview.PumpScreenshotCapture(GraphicsDevice, playingFrame);
            }
            catch (Exception captureException)
            {
                Log.Error(
                    $"[Viewport] Screenshot capture failed: {captureException.Message}",
                    source: "FrontendGame",
                    category: "Viewport");
            }
        }

        PublishCompositorFrame();

        base.Draw(gameTime);
    }

    /// <summary>
    /// Feeds the WebView frame hub (MJPEG compositor stream and occlusion
    /// snapshots) with the back buffer just rendered. Frames are only encoded
    /// while a stream/snapshot consumer is waiting, throttled to ~25 fps for the
    /// stream; snapshot requests bypass the throttle.
    /// </summary>
    private void PublishCompositorFrame()
    {
        var hub = _coordinator.FrameHub;
        if (hub is null)
            return;

        var wantsSnapshot = hub.WantsFrame(out var snapshot);
        if (!wantsSnapshot)
            return;

        var now = Environment.TickCount64;
        if (!snapshot && now - _lastCompositorFrameTick < 40)
            return;

        try
        {
            var jpeg = ViewportFrameHub.CaptureBackBufferJpeg(GraphicsDevice);
            if (jpeg is { Length: > 0 })
            {
                hub.Publish(jpeg, snapshot);
                _lastCompositorFrameTick = now;
            }
        }
        catch (Exception exception)
        {
            if (!_compositorErrorLogged)
            {
                _compositorErrorLogged = true;
                Log.Warning(
                    $"[Viewport] Frame hub capture failed: {exception.Message}",
                    source: "FrontendGame",
                    category: "Viewport");
            }
        }
    }

    /// <summary>
    /// Composes the Phase 3a overlay input from the paint controller (geometry +
    /// hover), the router's event-derived snapshot (maps, selection, ghost data)
    /// and the flash registry. Null when paint mode is off or no grid is
    /// configured — the renderer then draws no tilemap overlay at all.
    /// </summary>
    private TilemapOverlayFrame? BuildTilemapOverlayFrame(double nowSeconds)
    {
        if (_paintController is null || _tilemapOverlayState is null)
            return null;

        var controller = _paintController;
        if (!controller.Enabled || controller.Columns <= 0 || controller.Rows <= 0 || controller.TileSize <= 0)
            return null;

        var snapshot = _tilemapOverlayState.Snapshot;
        // The tilesheet is sliced in authored tile-size squares (same convention
        // as the runtime renderer and the webview preview).
        var sheetColumns = snapshot.TextureWidth > 0
            ? Math.Max(1, snapshot.TextureWidth / controller.TileSize)
            : 0;

        MapCell? flashCell = null;
        var flashAge = 0f;
        if (_tilemapOverlayState.TryGetFlash(nowSeconds, out var flash, out flashAge))
            flashCell = flash;

        return new TilemapOverlayFrame(
            PaintMode: true,
            snapshot.EraseActive,
            controller.GridType,
            controller.Columns,
            controller.Rows,
            controller.TileSize,
            controller.OriginX,
            controller.OriginY,
            snapshot.SelectedTileIndex,
            // The paint primitive writes GetCustomValueForTile(selected), which
            // falls back to the sheet tile index when no custom value is bound.
            snapshot.SelectedTileValue ?? snapshot.SelectedTileIndex,
            snapshot.TileSetPath,
            sheetColumns,
            snapshot.GridValues,
            snapshot.Maps,
            new Vector2(controller.HoverWorldX, controller.HoverWorldY),
            controller.HasHover,
            flashCell,
            flashAge,
            // Phase 3b: tool state and shape-tool previews ride the frame; the
            // overlay only reads.
            Tool: controller.Tool,
            BrushSize: controller.BrushSize,
            PreviewRect: controller.PreviewRect,
            PreviewCells: controller.PreviewCells,
            // Bound spritesheet metrics (picker spr* fields): the ghost slices
            // the sheet by its cell grid instead of uniform TileSize squares.
            SprSheet: snapshot.SprSheet);
    }

    private void DrawPlaceholder(GameTime gameTime)
    {
        GraphicsDevice.Clear(_theme.Current.Colors["canvas"]);

        if (_spriteBatch is null || _pixel is null)
        {
            base.Draw(gameTime);
            return;
        }

        var width = GraphicsDevice.Viewport.Width;
        var height = GraphicsDevice.Viewport.Height;

        _spriteBatch.Begin();

        DrawAmbientGlow(width, height);
        DrawModeStrip(width);

        // The native viewport is still an Experimental placeholder, but the mode
        // receiver is live: editor overlays disappear only while actually playing.
        if (!_simulationState.PlayModeActive)
        {
            DrawGrid(width, height);
            DrawAxes(width, height);
            DrawSelectionBox(width, height);
            DrawCornerBrackets(width, height);
            DrawTelemetryStrip(width, height);
        }

        _spriteBatch.End();
        base.Draw(gameTime);
    }

    private void DrawModeStrip(int width)
    {
        var color = _simulationState.Mode switch
        {
            SimulationModes.Playing => _theme.Current.Colors["pink"],
            SimulationModes.Paused => _theme.Current.Colors["violet"],
            _ => _theme.Current.Colors["borderActive"],
        };
        FillRect(new Rectangle(0, 0, width, 3), EditorTheme.WithAlpha(color, 180));
    }

    private void DrawAmbientGlow(int width, int height)
    {
        // The viewport ambient glow is a global effect toggle; the React-side
        // glow/bloom tokens are disabled separately via --t2d-glow-*/--t2d-bloom-*.
        if (!_theme.Current.Fx.TryGetValue("viewportAmbientGlow", out var ambientGlow) || !ambientGlow)
        {
            return;
        }

        FillRect(new Rectangle(0, 0, width / 2, height / 2), EditorTheme.WithAlpha(_theme.Current.Colors["ambientGlow"], 34));
        FillRect(new Rectangle(width - 180, height - 120, 180, 120), EditorTheme.WithAlpha(_theme.Current.Colors["accent"], 12));
        FillRect(new Rectangle(0, 0, width, 3), EditorTheme.WithAlpha(_theme.Current.Colors["borderActive"], 110));
    }

    private void DrawGrid(int width, int height)
    {
        const int spacing = 32;
        const int majorSpacing = spacing * 4;
        var minorColor = _theme.Current.Colors["gridMinor"];
        var majorColor = _theme.Current.Colors["gridMajor"];

        for (var x = spacing; x < width; x += spacing)
            FillRect(new Rectangle(x, 0, 1, height), x % majorSpacing == 0 ? majorColor : minorColor);

        for (var y = spacing; y < height; y += spacing)
            FillRect(new Rectangle(0, y, width, 1), y % majorSpacing == 0 ? majorColor : minorColor);
    }

    private void DrawAxes(int width, int height)
    {
        var centerX = width / 2;
        var centerY = height / 2;

        FillRect(new Rectangle(centerX, 0, 1, height), _theme.Current.Colors["axisX"]);
        FillRect(new Rectangle(0, centerY, width, 1), _theme.Current.Colors["axisY"]);
        FillRect(new Rectangle(centerX - 4, centerY - 4, 8, 8), _theme.Current.Colors["cyan"]);
    }

    private void DrawSelectionBox(int width, int height)
    {
        var box = new Rectangle(width / 2 - 124, height / 2 - 78, 248, 156);
        FillRect(box, EditorTheme.WithAlpha(_theme.Current.Colors["cyan"], 16));
        DrawOutline(box, _theme.Current.Colors["borderActive"], 2);

        var handleSize = 6;
        var handles = new[]
        {
            new Point(box.Left, box.Top),
            new Point(box.Right, box.Top),
            new Point(box.Left, box.Bottom),
            new Point(box.Right, box.Bottom),
        };

        foreach (var handle in handles)
            FillRect(new Rectangle(handle.X - handleSize / 2, handle.Y - handleSize / 2, handleSize, handleSize), _theme.Current.Colors["pink"]);
    }

    private void DrawCornerBrackets(int width, int height)
    {
        const int length = 18;
        const int thickness = 2;
        var color = EditorTheme.WithAlpha(_theme.Current.Colors["cyan"], 150);

        FillRect(new Rectangle(8, 8, length, thickness), color);
        FillRect(new Rectangle(8, 8, thickness, length), color);
        FillRect(new Rectangle(width - 8 - length, 8, length, thickness), color);
        FillRect(new Rectangle(width - 10, 8, thickness, length), color);
        FillRect(new Rectangle(8, height - 10, length, thickness), color);
        FillRect(new Rectangle(8, height - 8 - length, thickness, length), color);
        FillRect(new Rectangle(width - 8 - length, height - 10, length, thickness), color);
        FillRect(new Rectangle(width - 10, height - 8 - length, thickness, length), color);
    }

    private void DrawTelemetryStrip(int width, int height)
    {
        const int barWidth = 5;
        const int gap = 6;
        var bars = new[] { 0.32f, 0.58f, 0.81f, 0.47f, 0.92f, 0.64f, 0.38f, 0.74f, 0.51f, 0.86f };
        var meterColors = new[]
        {
            _theme.Current.Colors["meterPurple"],
            _theme.Current.Colors["meterMagenta"],
            _theme.Current.Colors["meterRed"],
            _theme.Current.Colors["meterHot"],
        };
        var baseY = height - 18;
        var startX = width - 18 - bars.Length * (barWidth + gap);

        for (var index = 0; index < bars.Length; index++)
        {
            var barHeight = (int)(bars[index] * 42);
            var rect = new Rectangle(startX + index * (barWidth + gap), baseY - barHeight, barWidth, barHeight);
            FillRect(rect, meterColors[index % meterColors.Length]);
        }

        for (var x = 18; x < width / 2; x += 12)
            FillRect(new Rectangle(x, height - 14, 2, x % 36 == 18 ? 8 : 4), EditorTheme.WithAlpha(_theme.Current.Colors["waveform"], 120));
    }

    private void DrawOutline(Rectangle rectangle, Color color, int thickness)
    {
        FillRect(new Rectangle(rectangle.Left, rectangle.Top, rectangle.Width, thickness), color);
        FillRect(new Rectangle(rectangle.Left, rectangle.Bottom - thickness, rectangle.Width, thickness), color);
        FillRect(new Rectangle(rectangle.Left, rectangle.Top, thickness, rectangle.Height), color);
        FillRect(new Rectangle(rectangle.Right - thickness, rectangle.Top, thickness, rectangle.Height), color);
    }

    private void FillRect(Rectangle rectangle, Color color)
    {
        if (rectangle.Width <= 0 || rectangle.Height <= 0)
            return;

        _spriteBatch!.Draw(_pixel!, rectangle, color);
    }
}
