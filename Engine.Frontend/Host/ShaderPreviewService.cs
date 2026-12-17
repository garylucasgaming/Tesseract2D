using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using Editor.Backend.Scenes;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Frontend.Host;

/// <summary>Input of <c>shader.preview.render</c>. <see cref="EffectKey"/> is required; the texture input and parameters are optional (Color defaults to white, Strength to 1).</summary>
public sealed record ShaderPreviewRenderRequest(
    string EffectKey,
    string? InputTextureKey,
    float[]? Color,
    float? Strength);

/// <summary>
/// Result of <c>shader.preview.render</c>: PNG dimensions and a CSP-safe data
/// URL of the rendered frame, mirroring the spritesheet preview DTO. Non-empty
/// <see cref="Issue"/> with empty dimensions means the frame could not be
/// rendered (no project open, missing compiled effect, viewport not pumping).
/// </summary>
public sealed record ShaderPreviewRenderDto(
    string EffectKey,
    int Width,
    int Height,
    string DataUrl,
    string? Issue);

/// <summary>
/// Input of the compiled-effect preview path (<c>juicefx.preview</c>): the
/// bytes come from an in-memory temp compile, never from project content.
/// <see cref="Textures"/> optionally binds asset textures to named texture
/// parameters (unset texture params keep the 1x1 white fallback).
/// </summary>
public sealed record ShaderPreviewCompiledRenderRequest(
    string EffectKey,
    byte[] CompiledEffect,
    string? InputTextureKey,
    IReadOnlyDictionary<string, string>? Textures);

/// <summary>
/// Result of a scene-view screenshot request: the PNG bytes and the captured
/// backbuffer dimensions. Non-empty <see cref="Issue"/> with empty bytes means
/// the frame could not be captured (viewport not pumping, capture readback
/// failed). Bytes never leave the process in the command response — the
/// <c>viewport.screenshot</c> command writes them to a scratch file.
/// </summary>
public sealed record ViewportScreenshotDto(
    int Width,
    int Height,
    byte[] PngBytes,
    string? Issue);

/// <summary>
/// Renders the shader-preview tool's frames: a fullscreen SpriteBatch quad
/// running the selected compiled effect over a procedural checker (or an
/// optional project texture), captured through
/// <see cref="RenderTarget2D.SaveAsPng"/> and returned as a data URL — the same
/// imagery-to-React mechanism <c>spritesheet.previewTexture</c> established.
///
/// MonoGame's GL context is thread-affine and owned by the Game lifecycle, so
/// the service never creates a device of its own: command threads enqueue
/// requests and wait, and <see cref="FrontendGame"/> drains the queue once per
/// frame through <see cref="PumpPending"/> on the viewport thread, next to the
/// paint/simulation state it already polls. Effects load through a one-shot
/// ContentManager with the game's root (fresh instance every render, so a
/// rebuilt .mgfx is always picked up).
/// </summary>
public sealed class ShaderPreviewService : IDisposable
{
    private const string PngDataUrlPrefix = "data:image/png;base64,";
    private const string PreviewCommandSource = "shader.preview.render";

    private readonly record struct RenderJob(
        ShaderPreviewRenderRequest Request,
        TaskCompletionSource<ShaderPreviewRenderDto> Completion);

    private readonly record struct CompiledRenderJob(
        ShaderPreviewCompiledRenderRequest Request,
        TaskCompletionSource<ShaderPreviewRenderDto> Completion);

    /// <summary>
    /// One queued scene-view capture. <c>WaitForFirstFrame</c> parks the job
    /// (see <see cref="TryDrainScreenshotJobs"/>) until a frame drawn in play
    /// mode releases it, so the capture shows the first playing frame instead
    /// of the last editor frame still on the backbuffer. <c>FirstFrameTimeoutTick</c>
    /// stamps the caller's bounded-wait deadline (<see cref="Environment.TickCount64"/>
    /// based) so a parked job whose caller has timed out is swept instead of
    /// leaking; <see cref="long.MaxValue"/> (the default) never expires.
    /// </summary>
    internal readonly record struct ScreenshotJob(
        TaskCompletionSource<ViewportScreenshotDto> Completion,
        bool WaitForFirstFrame = false,
        long FirstFrameTimeoutTick = long.MaxValue);

    private const string FirstFrameTimeoutIssue = "first-frame-timeout";

    private static ViewportScreenshotDto FirstFrameTimeout()
        => new(0, 0, Array.Empty<byte>(), FirstFrameTimeoutIssue);

    private readonly EditorSceneSession _session;
    private readonly ConcurrentQueue<RenderJob> _queue = new();
    private readonly ConcurrentQueue<CompiledRenderJob> _compiledQueue = new();
    private readonly ConcurrentQueue<ScreenshotJob> _screenshotQueue = new();

    // Screenshot jobs parked until a frame is drawn in play mode (viewport
    // screenshot waitForFirstFrame). The GL-owner thread drains, sweeps and
    // parks them inside PumpScreenshotCapture, but Dispose may sweep abandoned
    // jobs from a teardown thread, so every access takes
    // _heldFirstFrameJobsGate. Command threads only enqueue into
    // _screenshotQueue, which stays lock-free.
    private readonly List<ScreenshotJob> _heldFirstFrameJobs = new();
    private readonly object _heldFirstFrameJobsGate = new();
    private readonly Dictionary<string, Texture2D> _inputTextures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _inputTextureOrder = new();

    private GraphicsDevice? _device;
    private SpriteBatch? _spriteBatch;
    private Texture2D? _checker;
    private Effect? _lastEffect;
    private bool _disposed;

    // EngineTime built-in: the preview has no SpriteRenderSystem.Update tick,
    // so it uses a monotonic stopwatch started with the service.
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public ShaderPreviewService(EditorSceneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>
    /// Enqueues one render and waits for the viewport thread to pump it. The
    /// bounded wait guarantees a stopped viewport cannot hang a command thread
    /// forever; tests pump manually instead of relying on the game loop.
    /// </summary>
    public ShaderPreviewRenderDto Render(ShaderPreviewRenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var completion = new TaskCompletionSource<ShaderPreviewRenderDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(new RenderJob(request, completion));

        if (!completion.Task.Wait(TimeSpan.FromSeconds(15)))
        {
            return Fail(request, "preview-timeout");
        }

        return completion.Task.Result;
    }

    /// <summary>
    /// Enqueues one render of an in-memory compiled effect (the JuiceFX
    /// preview path: emitter output temp-compiled off the GL thread) and waits
    /// for the viewport thread to pump it, exactly like <see cref="Render"/>.
    /// </summary>
    public ShaderPreviewRenderDto RenderCompiled(ShaderPreviewCompiledRenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.CompiledEffect);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var completion = new TaskCompletionSource<ShaderPreviewRenderDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _compiledQueue.Enqueue(new CompiledRenderJob(request, completion));

        if (!completion.Task.Wait(TimeSpan.FromSeconds(15)))
        {
            return Fail(request.EffectKey, "preview-timeout");
        }

        return completion.Task.Result;
    }

    /// <summary>
    /// Executes every queued render on the viewport thread. Called by
    /// <see cref="FrontendGame"/> once per Update, next to the paint controller;
    /// returns true when at least one job ran. The service provider is the
    /// game's <c>Game.Services</c> (stable) — the game ContentManager itself is
    /// transient during device resets, so it must not be captured here.
    /// </summary>
    public bool PumpPending(GraphicsDevice device, SpriteBatch spriteBatch, IServiceProvider services)
    {
        if (device is null)
        {
            return false;
        }

        ArgumentNullException.ThrowIfNull(spriteBatch);
        ArgumentNullException.ThrowIfNull(services);
        if (_device is null)
        {
            _device = device;
            _spriteBatch = spriteBatch;
            _checker = CreateCheckerTexture(device);
        }

        var pumped = false;
        while (_queue.TryDequeue(out var job))
        {
            pumped = true;
            ShaderPreviewRenderDto result;
            try
            {
                result = _disposed ? Fail(job.Request, "preview-shutdown") : RenderCore(job.Request, services);
            }
            catch (Exception exception)
            {
                Log.Error(
                    $"[ShaderPreview] Render failed: {exception.Message}",
                    source: PreviewCommandSource,
                    category: "Content");
                result = Fail(job.Request, exception.Message);
            }

            job.Completion.TrySetResult(result);
        }

        while (_compiledQueue.TryDequeue(out var compiledJob))
        {
            pumped = true;
            ShaderPreviewRenderDto result;
            try
            {
                result = _disposed
                    ? Fail(compiledJob.Request.EffectKey, "preview-shutdown")
                    : RenderCompiledCore(compiledJob.Request);
            }
            catch (Exception exception)
            {
                Log.Error(
                    $"[ShaderPreview] Compiled render failed: {exception.Message}",
                    source: PreviewCommandSource,
                    category: "Content");
                result = Fail(compiledJob.Request.EffectKey, exception.Message);
            }

            compiledJob.Completion.TrySetResult(result);
        }

        if (_disposed && _checker is not null)
        {
            ReleaseGpuResources();
        }

        return pumped;
    }

    private ShaderPreviewRenderDto RenderCore(ShaderPreviewRenderRequest request, IServiceProvider services)
    {
        var contentRoot = ComputeContentRoot();
        if (contentRoot.Length == 0)
        {
            return Fail(request, "no-project");
        }

        var effect = LoadEffect(contentRoot, request.EffectKey, services);
        if (effect is null)
        {
            return Fail(request, "effect-load-failed");
        }

        try
        {
            return RenderFrame(
                effect,
                request.EffectKey,
                request.InputTextureKey,
                paramTextures: null,
                legacyColor: request.Color is { Length: 4 } legacyColor
                    ? new Vector4(legacyColor[0], legacyColor[1], legacyColor[2], legacyColor[3])
                    : null,
                legacyStrength: request.Strength,
                issue => Fail(request, issue));
        }
        finally
        {
            SwapEffect(effect);
        }
    }

    /// <summary>
    /// Compiled-bytes path for the JuiceFX preview: the temp-compile output is
    /// wrapped in a fresh <see cref="Effect"/> on the viewport device — no
    /// ContentManager, no project content, nothing written to disk.
    /// </summary>
    private ShaderPreviewRenderDto RenderCompiledCore(ShaderPreviewCompiledRenderRequest request)
    {
        var effect = new Effect(_device!, request.CompiledEffect);
        try
        {
            return RenderFrame(
                effect,
                request.EffectKey,
                request.InputTextureKey,
                paramTextures: request.Textures,
                legacyColor: null,
                legacyStrength: null,
                issue => Fail(request.EffectKey, issue));
        }
        finally
        {
            SwapEffect(effect);
        }
    }

    /// <summary>
    /// The shared fullscreen-quad frame: checker (or the input texture) drawn
    /// through the effect with <see cref="ShaderParameterBinder"/> supplying
    /// built-ins, legacy fields, and the white fallback for unset texture
    /// parameters, then captured as a PNG data URL.
    /// </summary>
    private ShaderPreviewRenderDto RenderFrame(
        Effect effect,
        string effectKey,
        string? inputTextureKey,
        IReadOnlyDictionary<string, string>? paramTextures,
        Vector4? legacyColor,
        float? legacyStrength,
        Func<string, ShaderPreviewRenderDto> fail)
    {
        Texture2D? inputTexture = null;
        Texture2D drawn;
        try
        {
            if (!string.IsNullOrWhiteSpace(inputTextureKey))
            {
                inputTexture = LoadInputTexture(inputTextureKey!);
                if (inputTexture is null)
                {
                    return fail("texture-missing");
                }

                drawn = inputTexture;
            }
            else
            {
                drawn = _checker!;
            }

            // Fit the preview height to the input's aspect; the checker stays square.
            var width = 512;
            var height = inputTexture is not null
                ? Math.Clamp((int)MathF.Round(width * (float)inputTexture.Height / inputTexture.Width), 64, 1024)
                : 512;

            using var target = new RenderTarget2D(_device!, width, height);
            _device!.SetRenderTarget(target);
            _device.Clear(Color.Transparent);

            _spriteBatch!.Begin(effect: effect);
            try
            {
                // Hand-written effects may declare MatrixTransform (MonoGame
                // never sets it on custom effects); the preview renders a
                // fullscreen quad with no camera, so the batch transform is
                // identity — matching the engine for the default case.
                ApplyMatrixTransform(effect);

                ShaderParameterBinder.Apply(
                    effect,
                    parameters: null,
                    textures: null,
                    builtIns: new ShaderBuiltIns
                    {
                        Time = (float)_clock.Elapsed.TotalSeconds,
                        ScreenSize = new Vector2(width, height),
                        // Render-target bound: no viewport offset for the
                        // gl_FragCoord-derived screen UVs (runtime binds the
                        // device viewport's bottom-up window origin instead).
                        ViewportOrigin = Vector2.Zero,
                        // No lighting scene here: the binder keeps the white
                        // fallback (fully lit) unless the tool's debug binding
                        // below supplies a texture — locked decision 16.
                        LightMap = null
                    },
                    legacyColor: legacyColor,
                    legacyStrength: legacyStrength,
                    fallbackTexture: GetWhiteFallbackTexture(_device!));

                // Preview-time texture parameters: asset keys chosen in the
                // tool's parameter panel are bound by name before the draw;
                // missing textures keep the white fallback. An EngineLightMap
                // debug binding applied after the binder wins over the engine
                // bind (locked decision 16).
                if (paramTextures is not null)
                {
                    foreach (var pair in paramTextures)
                    {
                        if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                        {
                            continue;
                        }

                        var parameter = effect.Parameters[pair.Key];
                        if (parameter is null)
                        {
                            continue;
                        }

                        var texture = LoadInputTexture(pair.Value);
                        if (texture is not null)
                        {
                            parameter.SetValue(texture);
                        }
                    }
                }

                _spriteBatch.Draw(drawn, new Rectangle(0, 0, width, height), Color.White);
            }
            finally
            {
                _spriteBatch.End();
            }

            _device.SetRenderTarget(null);

            using var png = new MemoryStream();
            target.SaveAsPng(png, width, height);
            return new ShaderPreviewRenderDto(
                effectKey,
                width,
                height,
                PngDataUrlPrefix + Convert.ToBase64String(png.ToArray()),
                null);
        }
        finally
        {
            if (inputTexture is not null)
            {
                CacheInputTexture(inputTextureKey!, inputTexture);
            }
        }
    }

    /// <summary>
    /// The same compiled-content root the live viewport frame hands to the
    /// game's ContentManager; empty when no project is open.
    /// </summary>
    private string ComputeContentRoot()
    {
        try
        {
            var rootPath = _session.RequireProjectRootPath();
            var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(rootPath));
            return ProjectPaths.GetContentRuntimeRoot(rootPath, manifest);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Loads the compiled effect through a one-shot ContentManager that shares
    /// the game's service provider (therefore the game device) and content
    /// root, so key resolution matches the live scene exactly and every render
    /// sees the newest build instead of a cached stale instance.
    /// </summary>
    private Effect? LoadEffect(string contentRoot, string effectKey, IServiceProvider services)
    {
        try
        {
            var content = new ContentManager(services, contentRoot);
            var relativePath = AssetManager.GetContentRelativePath(effectKey, AssetType.Effect);
            return content.Load<Effect>(relativePath);
        }
        catch (Exception exception)
        {
            Log.Error(
                $"[ShaderPreview] Failed to load effect '{effectKey}': {exception.Message}",
                source: PreviewCommandSource,
                category: "Content");
            return null;
        }
    }

    /// <summary>
    /// Reads one source texture from the project's Textures folder; keys follow the spritesheet-preview form.
    /// Loads via <see cref="Texture2D.FromStream"/>, which reads raw pixels
    /// without the content pipeline's premultiply/color handling — actually
    /// better for normal maps than ContentManager loading, but preview and
    /// scene can legitimately differ for alpha-heavy textures until B5 fixes
    /// import settings.
    /// </summary>
    private Texture2D? LoadInputTexture(string textureKey)
    {
        if (_inputTextures.TryGetValue(textureKey, out var cached))
        {
            return cached;
        }

        try
        {
            var assetsRoot = _session.RequireAssetsRootPath();
            var cleanKey = textureKey.Replace('\\', '/').Trim().TrimStart('/');
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg" })
            {
                var candidate = Path.Combine(assetsRoot, "Textures", cleanKey.Replace('/', Path.DirectorySeparatorChar) + extension);
                if (!File.Exists(candidate))
                {
                    continue;
                }

                using var stream = File.OpenRead(candidate);
                return Texture2D.FromStream(_device!, stream);
            }

            return null;
        }
        catch (Exception exception)
        {
            Log.Error(
                $"[ShaderPreview] Failed to load input texture '{textureKey}': {exception.Message}",
                source: PreviewCommandSource,
                category: "Content");
            return null;
        }
    }

    private void CacheInputTexture(string key, Texture2D texture)
    {
        if (_inputTextures.TryGetValue(key, out var existing))
        {
            // The texture passed through the render from the cache itself.
            // Disposing it here would leave a dead GL handle under the cache
            // key, and the next cache-hit render would sample it black.
            if (!ReferenceEquals(existing, texture))
            {
                texture.Dispose();
            }

            return;
        }

        _inputTextures[key] = texture;
        _inputTextureOrder.Enqueue(key);
        if (_inputTextures.Count <= 8)
        {
            return;
        }

        var oldest = _inputTextureOrder.Dequeue();
        if (_inputTextures.TryGetValue(oldest, out var evicted) && !ReferenceEquals(evicted, texture))
        {
            _inputTextures.Remove(oldest);
            evicted.Dispose();
        }
    }

    private void SwapEffect(Effect effect)
    {
        _lastEffect?.Dispose();
        _lastEffect = effect;
    }

    /// <summary>Sets MatrixTransform (when declared) from an identity batch transform.</summary>
    private void ApplyMatrixTransform(Effect effect)
    {
        var transform = effect.Parameters["MatrixTransform"];
        if (transform is null)
        {
            return;
        }

        var vp = _device!.Viewport;
        Matrix.CreateOrthographicOffCenter(0, vp.Width, vp.Height, 0, 0, -1, out var projection);
        transform.SetValue(Matrix.Identity * projection);
    }

    // Shared 1x1 white fallback for unset texture parameters (including
    // EngineLightMap before B5): black would punch holes in mask-style graphs.
    private static Texture2D? _whiteFallback;
    private static GraphicsDevice? _whiteFallbackDevice;

    private static Texture2D GetWhiteFallbackTexture(GraphicsDevice device)
    {
        if (_whiteFallback is null || _whiteFallbackDevice != device || _whiteFallback.IsDisposed)
        {
            _whiteFallback = new Texture2D(device, 1, 1);
            _whiteFallback.SetData(new[] { Color.White });
            _whiteFallbackDevice = device;
        }

        return _whiteFallback;
    }

    private static Texture2D CreateCheckerTexture(GraphicsDevice device)
    {
        const int size = 128;
        const int cell = 16;
        var data = new Color[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var light = ((x / cell) + (y / cell)) % 2 == 0;
                data[(y * size) + x] = light
                    ? new Color(200, 200, 200)
                    : new Color(120, 120, 120);
            }
        }

        var texture = new Texture2D(device, size, size);
        texture.SetData(data);
        return texture;
    }

    private static ShaderPreviewRenderDto Fail(ShaderPreviewRenderRequest request, string issue)
        => new(request.EffectKey, 0, 0, string.Empty, issue);

    private static ShaderPreviewRenderDto Fail(string effectKey, string issue)
        => new(effectKey, 0, 0, string.Empty, issue);

    /// <summary>
    /// Enqueues one scene-view screenshot and waits for the viewport thread to
    /// capture the backbuffer in <see cref="PumpScreenshotCapture"/>. Same
    /// bounded-wait contract as <see cref="Render"/>: a stopped viewport
    /// cannot hang a command thread forever.
    /// </summary>
    public ViewportScreenshotDto CaptureSceneView(bool waitForFirstFrame = false)
        => CaptureSceneView(TimeSpan.FromSeconds(15), waitForFirstFrame);

    /// <summary>
    /// Test/internal overload with an explicit wait bound. With
    /// <paramref name="waitForFirstFrame"/> the job is held until the viewport
    /// draws a frame in play mode; if that never happens within the bound the
    /// wait expires with a dedicated <see cref="FirstFrameTimeoutIssue"/>
    /// issue — either here or, later, when the pump sweeps the parked job.
    /// </summary>
    internal ViewportScreenshotDto CaptureSceneView(TimeSpan wait, bool waitForFirstFrame = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var completion = new TaskCompletionSource<ViewportScreenshotDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _screenshotQueue.Enqueue(new ScreenshotJob(
            completion,
            waitForFirstFrame,
            Environment.TickCount64 + (long)wait.TotalMilliseconds));

        if (!completion.Task.Wait(wait))
        {
            return new ViewportScreenshotDto(
                0, 0, Array.Empty<byte>(), waitForFirstFrame ? FirstFrameTimeoutIssue : "preview-timeout");
        }

        return completion.Task.Result;
    }

    /// <summary>
    /// Drains pending screenshot jobs on the viewport thread. Must be called
    /// from <c>FrontendGame.Draw</c> after the scene render and before the
    /// frame is presented, so the readback sees the frame that was just drawn
    /// instead of an undefined post-present buffer. <paramref
    /// name="playingFrame"/> is the caller's pre-render snapshot of whether
    /// this frame was drawn with the session in play mode (the frame's
    /// PlayModeActive flag): because it was taken before the render, a mode
    /// flip landing mid-render can never make a playing capture pick up
    /// editor content. No-op with nothing to do.
    /// </summary>
    internal void PumpScreenshotCapture(GraphicsDevice device, bool playingFrame)
    {
        List<ScreenshotJob>? ready;
        lock (_heldFirstFrameJobsGate)
        {
            if (!TryDrainScreenshotJobs(_screenshotQueue, _heldFirstFrameJobs, playingFrame, out ready))
            {
                return;
            }
        }

        // One readback serves every job released this frame: they all capture
        // the same just-drawn frame.
        var dto = CaptureBackBuffer(device);
        foreach (var job in ready!)
        {
            job.Completion.TrySetResult(dto);
        }
    }

    /// <summary>
    /// Queue discipline behind <see cref="PumpScreenshotCapture"/>, split out
    /// so tests can drive it without a GL device. Drains <paramref
    /// name="queue"/> for one drawn frame; jobs flagged waitForFirstFrame park
    /// in <paramref name="held"/> until a playing frame (<paramref
    /// name="playingFrame"/>) releases them together with anything else queued
    /// by then. Parked jobs whose caller's bounded wait has expired are swept:
    /// completed with the timeout issue and dropped, so a timed-out caller
    /// neither hangs nor leaks into <paramref name="held"/> while the session
    /// sits in edit mode. Returns false (with <paramref name="ready"/> null)
    /// when nothing is ready to capture this frame. In production both
    /// collections are guarded by <see cref="_heldFirstFrameJobsGate"/>; tests
    /// own their instances and need no lock.
    /// </summary>
    internal static bool TryDrainScreenshotJobs(
        ConcurrentQueue<ScreenshotJob> queue,
        List<ScreenshotJob> held,
        bool playingFrame,
        out List<ScreenshotJob>? ready)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(held);

        ready = null;

        if (queue.IsEmpty && held.Count == 0)
        {
            // Steady state of the per-frame pump: nothing parked, nothing
            // queued — return before allocating anything.
            return false;
        }

        var now = Environment.TickCount64;
        for (var i = held.Count - 1; i >= 0; i--)
        {
            if (held[i].FirstFrameTimeoutTick > now)
            {
                continue;
            }

            held[i].Completion.TrySetResult(FirstFrameTimeout());
            held.RemoveAt(i);
        }

        if (playingFrame && held.Count > 0)
        {
            // The first frame drawn in play mode releases every parked job.
            ready = new List<ScreenshotJob>(held);
            held.Clear();
        }

        while (queue.TryDequeue(out var job))
        {
            if (job.WaitForFirstFrame && !playingFrame)
            {
                held.Add(job);
                continue;
            }

            (ready ??= new List<ScreenshotJob>()).Add(job);
        }

        return ready is not null;
    }

    /// <summary>
    /// Reads the backbuffer the viewport just drew (GetBackBufferData →
    /// GL.ReadPixels on DesktopGL, already Y-flipped into top-left XNA order)
    /// into a Texture2D and encodes it as PNG — the same SaveAsPng path the
    /// effect previews use. Honest limitation: this captures the whole
    /// presented scene view including editor overlays; it is not a
    /// projection of the active scene alone.
    /// </summary>
    private ViewportScreenshotDto CaptureBackBuffer(GraphicsDevice device)
    {
        try
        {
            var width = device.PresentationParameters.BackBufferWidth;
            var height = device.PresentationParameters.BackBufferHeight;
            if (width <= 0 || height <= 0)
            {
                return new ViewportScreenshotDto(0, 0, Array.Empty<byte>(), "viewport-empty");
            }

            var pixels = new Color[width * height];
            device.GetBackBufferData(pixels);
            using var texture = new Texture2D(device, width, height, false, SurfaceFormat.Color);
            texture.SetData(pixels);

            using var png = new MemoryStream();
            texture.SaveAsPng(png, width, height);
            return new ViewportScreenshotDto(width, height, png.ToArray(), null);
        }
        catch (Exception captureException)
        {
            return new ViewportScreenshotDto(0, 0, Array.Empty<byte>(), $"capture-failed: {captureException.Message}");
        }
    }

    /// <summary>
    /// GPU resources stay owned by the viewport device; they are released on
    /// the next pump after disposal (no-op when the viewport is already gone —
    /// process teardown reclaims them). Disposal flags the queue and sweeps
    /// any still-parked first-frame jobs, completing them with the timeout
    /// issue so no caller is left waiting on a dead service.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;

        // Parked first-frame jobs must never hang their callers or outlive the
        // service: complete them with the timeout issue and drop them. The
        // gate serializes this against the viewport pump, which may still run
        // once more after disposal to release GPU resources.
        List<ScreenshotJob> abandoned;
        lock (_heldFirstFrameJobsGate)
        {
            abandoned = new List<ScreenshotJob>(_heldFirstFrameJobs);
            _heldFirstFrameJobs.Clear();
        }

        foreach (var job in abandoned)
        {
            job.Completion.TrySetResult(FirstFrameTimeout());
        }
    }

    private void ReleaseGpuResources()
    {
        _checker?.Dispose();
        _checker = null;
        _lastEffect?.Dispose();
        _lastEffect = null;
        foreach (var texture in _inputTextures.Values)
        {
            texture.Dispose();
        }

        _inputTextures.Clear();
        _inputTextureOrder.Clear();
        _spriteBatch = null;
        _device = null;
    }
}
