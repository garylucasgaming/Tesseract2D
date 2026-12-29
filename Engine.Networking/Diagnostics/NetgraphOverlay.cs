using System;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Networking.Diagnostics;

/// <summary>
/// Netgraph panel (Networking plan Phase 3, item 17): draws a
/// <see cref="NetworkStatsSnapshot"/> — ping, packet loss, kbps up/down, packet rates,
/// one row per connection — with SpriteBatch over the runtime-generated
/// <see cref="NetgraphFont8x8"/> atlas. It mirrors the engine's
/// <c>DebugOverlayRenderer</c> visually but is self-contained (see below).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not the built-in debug overlay (Tool 2):</b> that path is closed —
/// <c>GameHost.DrawDebugOverlay</c> (Engine.Core) captures a fixed
/// <c>DebugOverlaySnapshot</c> and draws it only through the host's
/// <c>IFrameDebugOverlay</c> renderers, with no extension point for external
/// assemblies. Extending it would mean editing Engine.Core, so this overlay is an
/// opt-in in-game component instead: construct it with the game's
/// <see cref="GraphicsDevice"/> and call <see cref="Draw"/> from the game's render
/// path, wrapped in the SpriteBatch's own Begin/End. See docs/Networking-Plan.md for
/// the reported Engine.Core gap.
/// </para>
/// <para>
/// Not thread-safe: draw on the game's main thread, after
/// <see cref="NetworkStatsCollector.GetSnapshot"/>. Row text is built into a reused
/// <see cref="StringBuilder"/> — no per-frame allocations once the panel is warm.
/// </para>
/// </remarks>
public sealed class NetgraphOverlay : IDisposable
{
    private static readonly Color PanelColor = new(12, 16, 24, 190);
    private static readonly Color HeaderColor = new(120, 200, 255);
    private static readonly Color TextColor = Color.White;
    private static readonly Color LossColor = new(255, 170, 80);
    private static readonly Color HighLossColor = new(255, 90, 90);

    private readonly GraphicsDevice _device;
    private readonly int _scale;
    private Texture2D? _pixel;
    private Texture2D? _font;
    private readonly StringBuilder _line = new(96);

    /// <param name="device">Device the overlay textures are created on.</param>
    /// <param name="scale">Integer pixel scale for text and spacing (1 = the raw 8px glyphs).</param>
    public NetgraphOverlay(GraphicsDevice device, int scale = 1)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _scale = Math.Max(1, scale);
    }

    /// <summary>
    /// Draws one snapshot at the top-left of <paramref name="bounds"/> (usually the
    /// back buffer). The caller owns the SpriteBatch lifecycle: Begin/End around
    /// this call. An empty snapshot (no collector connections yet) still draws a
    /// header row, so the panel visibly appears the moment it is wired up.
    /// </summary>
    public void Draw(SpriteBatch spriteBatch, in NetworkStatsSnapshot snapshot, Rectangle bounds)
    {
        if(spriteBatch == null)
            throw new ArgumentNullException(nameof(spriteBatch));

        EnsureTextures();

        var step = NetgraphFont8x8.GlyphHeight * _scale;
        var padding = step / 2;
        var panelWidth = Math.Min(bounds.Width - padding, 330 * _scale);
        var rowCount = 1 + snapshot.ConnectionCount + (snapshot.ConnectionCount > 0 ? 0 : 1);
        var panelHeight = Math.Min(bounds.Height - padding, rowCount * step + 2 * padding);

        spriteBatch.Draw(_pixel, new Rectangle(bounds.X, bounds.Y, panelWidth, panelHeight), PanelColor);

        var y = bounds.Y + padding;
        var x = bounds.X + padding;
        var maxGlyphs = Math.Max(0, (panelWidth - 2 * padding) / (NetgraphFont8x8.GlyphWidth * _scale) - 1);

        AppendKbps(_line, "net", snapshot.BytesPerSecondUp, snapshot.BytesPerSecondDown);
        _line.Append("  loss ");
        AppendPercent(_line, snapshot.PacketLossPercent);
        _line.Append("  peers ").Append(snapshot.ConnectionCount);
        DrawLine(spriteBatch, x, ref y, maxGlyphs, HeaderColor);

        if(snapshot.ConnectionCount == 0)
        {
            DrawLine(spriteBatch, x, ref y, maxGlyphs, Color.Gray, "no connections");
            return;
        }

        var connections = snapshot.Connections;
        for(var i = 0; i < connections.Length; i++)
        {
            var connection = connections[i];
            _line.Clear();
            _line.Append("  #").Append(connection.ConnectionId).Append("  ping ");
            if(connection.PingMs < 0.0)
                _line.Append(" -- ");
            else
                AppendFixed(_line, connection.PingMs, 0).Append("ms");
            _line.Append("  loss ");
            AppendPercent(_line, connection.PacketLossPercent);
            AppendKbps(_line, " up", connection.BytesPerSecondUp, connection.BytesPerSecondDown);
            var color = connection.PacketLossPercent >= 10.0 ? HighLossColor
                : connection.PacketLossPercent > 0.0 ? LossColor
                : TextColor;
            DrawLine(spriteBatch, x, ref y, maxGlyphs, color);
        }
    }

    /// <summary>Creates the 1x1 fill and glyph atlas once, on first draw.</summary>
    private void EnsureTextures()
    {
        if(_pixel != null)
        {
            _font ??= NetgraphFont8x8.Atlas(_device);
            return;
        }

        _pixel = new Texture2D(_device, 1, 1);
        _pixel.SetData([Color.White]);
        _font = NetgraphFont8x8.Atlas(_device);
    }

    private void DrawLine(SpriteBatch spriteBatch, int x, ref int y, int maxGlyphs, Color color, string? text = null)
    {
        if(_font == null)
            return;

        var line = text ?? _line.ToString();
        var glyphSize = NetgraphFont8x8.GlyphWidth * _scale;
        var step = NetgraphFont8x8.GlyphHeight * _scale;

        for(var i = 0; i < line.Length && i < maxGlyphs; i++)
        {
            var character = line[i];
            if(character == ' ')
                continue;

            var index = NetgraphFont8x8.GlyphIndex(character);
            spriteBatch.Draw(
                _font,
                new Rectangle(x + i * glyphSize, y, glyphSize, step),
                new Rectangle(index * NetgraphFont8x8.GlyphWidth, 0, NetgraphFont8x8.GlyphWidth, NetgraphFont8x8.GlyphHeight),
                color);
        }

        y += step;
        _line.Clear();
    }

    /// <summary>"<paramref name="label"/> 1.2KB/s 8.4KB/s" — up first, down second.</summary>
    private StringBuilder AppendKbps(StringBuilder builder, string label, double bytesPerSecondUp, double bytesPerSecondDown)
    {
        builder.Append(label).Append(" up ");
        AppendBytesPerSecond(builder, bytesPerSecondUp);
        builder.Append(" down ");
        AppendBytesPerSecond(builder, bytesPerSecondDown);
        return builder;
    }

    /// <summary>Human byte rate: B/s up to 999, then KB/s, then MB/s (SI, one decimal).</summary>
    private static void AppendBytesPerSecond(StringBuilder builder, double bytesPerSecond)
    {
        if(bytesPerSecond >= 1000.0 * 1000.0)
        {
            AppendFixed(builder, bytesPerSecond / (1000.0 * 1000.0), 1).Append("MB/s");
        }
        else if(bytesPerSecond >= 1000.0)
        {
            AppendFixed(builder, bytesPerSecond / 1000.0, 1).Append("KB/s");
        }
        else
        {
            AppendFixed(builder, bytesPerSecond, 0).Append("B/s");
        }
    }

    private static void AppendPercent(StringBuilder builder, double percent)
    {
        AppendFixed(builder, percent, 1).Append('%');
    }

    /// <summary>
    /// Fixed-point decimal append without culture or string allocations:
    /// <c>AppendFixed(sb, 23.7, 1)</c> writes <c>23.7</c>.
    /// </summary>
    private static StringBuilder AppendFixed(StringBuilder builder, double value, int decimals)
    {
        if(value < 0 || double.IsNaN(value) || double.IsInfinity(value))
            return builder.Append(" --");

        long scale = 1;
        for(var i = 0; i < decimals; i++)
            scale *= 10;

        long scaled = (long)(value * scale + 0.5);
        builder.Append(scaled / scale).Append('.');
        long fraction = scaled % scale;
        for(var digit = scale / 10; digit > 1; digit /= 10)
        {
            builder.Append(fraction / digit % 10);
        }
        return builder.Append(fraction % 10);
    }

    public void Dispose()
    {
        _pixel?.Dispose();
        _pixel = null;
        _font?.Dispose();
        _font = null;
    }
}
