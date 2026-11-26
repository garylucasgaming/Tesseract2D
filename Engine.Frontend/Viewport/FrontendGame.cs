using Engine.Frontend.Interop;
using Engine.Frontend.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Frontend.Viewport;

public sealed class FrontendGame : Game
{
    private readonly GraphicsDeviceManager _graphics;
    private readonly ViewportRenderState _state;
    private readonly ViewportWindowCoordinator _coordinator;
    private readonly Action<IntPtr> _viewportHandleReady;
    private IntPtr _win32Handle;
    private SpriteBatch? _spriteBatch;
    private Texture2D? _pixel;

    public FrontendGame(ViewportRenderState state, ViewportWindowCoordinator coordinator, Action<IntPtr> viewportHandleReady)
    {
        _state = state;
        _coordinator = coordinator;
        _viewportHandleReady = viewportHandleReady;
        // Do not pin a back-buffer size: the shell-owned slot drives the window size.
        _graphics = new GraphicsDeviceManager(this);

        Content.RootDirectory = "Content";
        IsMouseVisible = true;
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
                _viewportHandleReady(_win32Handle);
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
    }

    protected override void UnloadContent()
    {
        _pixel?.Dispose();
        base.UnloadContent();
    }

    protected override void Update(GameTime gameTime)
    {
        if (_coordinator.ApplyPending() is { } applied)
        {
            if (_graphics.PreferredBackBufferWidth != applied.Width ||
                _graphics.PreferredBackBufferHeight != applied.Height)
            {
                _graphics.PreferredBackBufferWidth = applied.Width;
                _graphics.PreferredBackBufferHeight = applied.Height;
                _graphics.ApplyChanges();
            }

            SdlWindow.SetSize(Window.Handle, applied.Width, applied.Height);
            if (_win32Handle != IntPtr.Zero)
                Win32Window.MoveClientTo(_win32Handle, applied.X, applied.Y, applied.Width, applied.Height);
        }

        if (_state.ShutdownRequested)
        {
            Exit();
            return;
        }

        base.Update(gameTime);
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(EditorTheme.Canvas);

        if (_spriteBatch is null || _pixel is null)
        {
            base.Draw(gameTime);
            return;
        }

        var width = GraphicsDevice.Viewport.Width;
        var height = GraphicsDevice.Viewport.Height;

        _spriteBatch.Begin();

        DrawAmbientGlow(width, height);
        DrawGrid(width, height);
        DrawAxes(width, height);
        DrawSelectionBox(width, height);
        DrawCornerBrackets(width, height);
        DrawTelemetryStrip(width, height);

        _spriteBatch.End();
        base.Draw(gameTime);
    }

    private void DrawAmbientGlow(int width, int height)
    {
        FillRect(new Rectangle(0, 0, width / 2, height / 2), EditorTheme.WithAlpha(EditorTheme.AmbientGlow, 34));
        FillRect(new Rectangle(width - 180, height - 120, 180, 120), EditorTheme.WithAlpha(EditorTheme.Accent, 12));
        FillRect(new Rectangle(0, 0, width, 3), EditorTheme.WithAlpha(EditorTheme.BorderActive, 110));
    }

    private void DrawGrid(int width, int height)
    {
        const int spacing = 32;
        var gridColor = EditorTheme.WithAlpha(EditorTheme.Cyan, 24);

        for (var x = spacing; x < width; x += spacing)
            FillRect(new Rectangle(x, 0, 1, height), gridColor);

        for (var y = spacing; y < height; y += spacing)
            FillRect(new Rectangle(0, y, width, 1), gridColor);
    }

    private void DrawAxes(int width, int height)
    {
        var centerX = width / 2;
        var centerY = height / 2;

        FillRect(new Rectangle(centerX, 0, 1, height), EditorTheme.WithAlpha(EditorTheme.Violet, 72));
        FillRect(new Rectangle(0, centerY, width, 1), EditorTheme.WithAlpha(EditorTheme.Pink, 56));
        FillRect(new Rectangle(centerX - 4, centerY - 4, 8, 8), EditorTheme.Cyan);
    }

    private void DrawSelectionBox(int width, int height)
    {
        var box = new Rectangle(width / 2 - 124, height / 2 - 78, 248, 156);
        FillRect(box, EditorTheme.WithAlpha(EditorTheme.Cyan, 16));
        DrawOutline(box, EditorTheme.BorderActive, 2);

        var handleSize = 6;
        var handles = new[]
        {
            new Point(box.Left, box.Top),
            new Point(box.Right, box.Top),
            new Point(box.Left, box.Bottom),
            new Point(box.Right, box.Bottom),
        };

        foreach (var handle in handles)
            FillRect(new Rectangle(handle.X - handleSize / 2, handle.Y - handleSize / 2, handleSize, handleSize), EditorTheme.Pink);
    }

    private void DrawCornerBrackets(int width, int height)
    {
        const int length = 18;
        const int thickness = 2;
        var color = EditorTheme.WithAlpha(EditorTheme.Cyan, 150);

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
        var baseY = height - 18;
        var startX = width - 18 - bars.Length * (barWidth + gap);

        for (var index = 0; index < bars.Length; index++)
        {
            var barHeight = (int)(bars[index] * 42);
            var rect = new Rectangle(startX + index * (barWidth + gap), baseY - barHeight, barWidth, barHeight);
            FillRect(rect, EditorTheme.MeterGradient[index % EditorTheme.MeterGradient.Length]);
        }

        for (var x = 18; x < width / 2; x += 12)
            FillRect(new Rectangle(x, height - 14, 2, x % 36 == 18 ? 8 : 4), EditorTheme.WithAlpha(EditorTheme.Waveform, 120));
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
