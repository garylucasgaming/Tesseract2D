using System;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Core.Diagnostics;

/// <summary>
/// Draws a <see cref="DebugOverlaySnapshot"/> with SpriteBatch: a translucent
/// panel in the top-left of the given bounds with the FPS, frame-time
/// aggregates and graph, entity count, active scene, GC memory, and (when the
/// profiler tool is on) the top profiler sections.
///
/// Text comes from the runtime-generated <see cref="OverlayFont8x8"/> atlas and
/// solid fills from a 1x1 white texture; the overlay owns both. Readout-path
/// allocations (row strings, sprite records) are the overlay's own and only
/// happen while the DebugOverlay tool is enabled. Not thread-safe: draw on
/// the frame thread.
/// </summary>
public sealed class DebugOverlayRenderer : IDisposable
{
    private static readonly Color PanelColor = new(16, 16, 20, 190);
    private static readonly Color TextColor = new(230, 230, 230);
    private static readonly Color HeaderColor = new(120, 200, 255);
    private static readonly Color BarColor = new(90, 200, 110);
    private static readonly Color BarSlowColor = new(220, 90, 70);

    private readonly GraphicsDevice _device;
    private readonly int _scale;

    private Texture2D? _pixel;
    private Texture2D? _font;

    /// <param name="device">Device the overlay textures are created on.</param>
    /// <param name="scale">Integer pixel scale for text and spacing (1 = the raw 8px glyphs).</param>
    public DebugOverlayRenderer(GraphicsDevice device, int scale = 1)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _scale = Math.Max(1, scale);
    }

    /// <summary>
    /// Draws one snapshot inside <paramref name="bounds"/> (usually the back
    /// buffer). The caller owns the SpriteBatch lifecycle: Begin/End around
    /// this call.
    /// </summary>
    public void Draw(SpriteBatch spriteBatch, DebugOverlaySnapshot snapshot, Rectangle bounds)
    {
        if(spriteBatch == null)
            throw new ArgumentNullException(nameof(spriteBatch));

        EnsureTextures();

        var step = OverlayFont8x8.GlyphHeight * _scale;
        var padding = step / 2;
        var origin = new Point(bounds.X + padding, bounds.Y + padding);
        var panelWidth = Math.Min(bounds.Width - padding, 380 * _scale);
        var profilerActive = snapshot.ProfilerActive && snapshot.ProfilerSections.Count > 0;

        // Panel height: fixed rows + one profiler section row each + graph.
        var rowCount = 6 + (profilerActive ? 1 + snapshot.ProfilerSections.Count : 0);
        var panelHeight = (rowCount - 1) * step + 2 * padding + 3 * step; // rows + padding + graph band
        panelHeight = Math.Min(panelHeight, bounds.Height - padding);

        spriteBatch.Draw(_pixel, new Rectangle(bounds.X, bounds.Y, panelWidth, panelHeight), PanelColor);

        var y = origin.Y;
        DrawRow(spriteBatch, $"FPS {snapshot.Fps:F1}  {snapshot.FrameMs.Average:F2}ms avg", origin.X, ref y, panelWidth, HeaderColor);
        DrawRow(spriteBatch, $"frame ms: {snapshot.FrameMs.Minimum:F1}/{snapshot.FrameMs.Average:F1}/{snapshot.FrameMs.Maximum:F1}/{snapshot.FrameMs.P95:F1}", origin.X, ref y, panelWidth, TextColor);
        y += step; // graph band
        DrawFrameGraph(spriteBatch, snapshot, origin.X, ref y, panelWidth - 2 * padding);
        DrawRow(spriteBatch, $"ents {snapshot.EntityCount}  scene {Truncate(snapshot.SceneName, 20)}", origin.X, ref y, panelWidth, TextColor);
        DrawRow(spriteBatch, $"mem {snapshot.ManagedMemoryBytes / (1024.0 * 1024.0):F0}MB  gc {snapshot.Gen0Collections}/{snapshot.Gen1Collections}/{snapshot.Gen2Collections}", origin.X, ref y, panelWidth, TextColor);

        if(profilerActive)
        {
            y += step / 2;
            DrawRow(spriteBatch, "profiler top (avg/max/p95 ms, n)", origin.X, ref y, panelWidth, HeaderColor);
            foreach(var section in snapshot.ProfilerSections)
            {
                var row = $"{Truncate(section.Name, 18)} {section.AverageMs:F1}/{section.MaxMs:F1}/{section.P95Ms:F1} {section.Samples}";
                DrawRow(spriteBatch, row, origin.X, ref y, panelWidth, TextColor);
            }
        }
        else
        {
            DrawRow(spriteBatch, "profiler off - top sections hidden", origin.X, ref y, panelWidth, Color.Gray);
        }
    }

    /// <summary>Creates the 1x1 fill and glyph atlas once, on first draw.</summary>
    private void EnsureTextures()
    {
        if(_pixel != null)
        {
            _font ??= OverlayFont8x8.Atlas(_device);
            return;
        }

        _pixel = new Texture2D(_device, 1, 1);
        _pixel.SetData([Color.White]);
        _font = OverlayFont8x8.Atlas(_device);
    }

    /// <summary>Vertical bar per recent frame time; > 16.7ms frames render red.</summary>
    private void DrawFrameGraph(SpriteBatch spriteBatch, DebugOverlaySnapshot snapshot, int x, ref int y, int maxWidth)
    {
        var graph = snapshot.GraphFrameMs;
        if(graph.Count == 0)
            return;

        var barWidth = Math.Max(1, _scale);
        var step = Math.Max(barWidth, maxWidth / graph.Count);
        var bandHeight = 3 * OverlayFont8x8.GlyphHeight * _scale / 2;

        var maxMs = 0.0;
        foreach(var value in graph)
            maxMs = Math.Max(maxMs, value);

        maxMs = Math.Max(maxMs, 20.0); // 60 FPS floor for the scale

        for(var i = 0; i < graph.Count; i++)
        {
            var height = (int)Math.Round(graph[i] / maxMs * bandHeight);
            if(height <= 0)
                continue;

            height = Math.Min(height, bandHeight);
            var color = graph[i] > 1000.0 / 60.0 ? BarSlowColor : BarColor;
            spriteBatch.Draw(_pixel, new Rectangle(x + i * step, y + bandHeight - height, barWidth, height), color);
        }

        y += bandHeight;
    }

    /// <summary>One row of monospaced text, clipped to the panel width.</summary>
    private void DrawRow(SpriteBatch spriteBatch, string text, int x, ref int y, int panelWidth, Color color)
    {
        var font = OverlayFont8x8.Atlas(_device);
        var glyphSize = OverlayFont8x8.GlyphWidth * _scale;
        var step = OverlayFont8x8.GlyphHeight * _scale;
        var maxGlyphs = Math.Max(0, (panelWidth - 2 * (step / 2)) / glyphSize - 1);

        for(var i = 0; i < text.Length && i < maxGlyphs; i++)
        {
            var character = text[i];
            if(character == ' ')
                continue;

            var index = OverlayFont8x8.GlyphIndex(character);
            spriteBatch.Draw(
                font,
                new Rectangle(x + i * glyphSize, y, glyphSize, step),
                new Rectangle(index * OverlayFont8x8.GlyphWidth, 0, OverlayFont8x8.GlyphWidth, OverlayFont8x8.GlyphHeight),
                color);
        }

        y += step;
    }

    private static string Truncate(string value, int maxLength)
    {
        if(string.IsNullOrEmpty(value))
            return "(none)";

        if(value.Length <= maxLength)
            return value;

        var builder = new StringBuilder(maxLength);
        builder.Append(value, 0, Math.Max(0, maxLength - 3));
        builder.Append("...");
        return builder.ToString();
    }

    public void Dispose()
    {
        _pixel?.Dispose();
        _pixel = null;
        _font?.Dispose();
        _font = null;
    }
}
