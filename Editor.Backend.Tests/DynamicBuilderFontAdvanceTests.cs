using Engine.Content.Builder;
using Microsoft.Xna.Framework.Content.Pipeline;
using MonoGame.Framework.Content.Pipeline.Builder;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Regression pin for the content-builder TrueType font rule in
/// <see cref="DynamicBuilder"/>: MonoGame's default FontImporter
/// (UseKerning = false) writes each glyph's advance as its ink bounds width,
/// discarding side bearings and whitespace advances (Kenney Future: 'A' 10px
/// instead of 13px, ' ' 1px instead of 4px at the default size). That makes
/// labels render cramped/overlapping ("ARENASHOOTER"). The builder now imports
/// TTFs with UseKerning = true so each glyph's runtime advance equals the
/// TrueType XAdvance stored in the SpriteFont's cropping width.
/// </summary>
public sealed class DynamicBuilderFontAdvanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"t2d-font-advance-{Guid.NewGuid():N}");

    [Fact]
    public void BuiltTtfSpriteFontAdvancesUseTrueTypeMetrics()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var sourceTtf = Path.Combine(repoRoot, "Templates", "Survival", "Content", "Assets", "Fonts", "Kenney Future.ttf");
        Assert.True(File.Exists(sourceTtf), $"Fixture font not found at {sourceTtf}");

        var assets = Path.Combine(_root, "Content", "Assets");
        var fontsDir = Path.Combine(assets, "Fonts");
        Directory.CreateDirectory(fontsDir);
        File.Copy(sourceTtf, Path.Combine(fontsDir, "Kenney Future.ttf"));

        var builder = new DynamicBuilder { Logger = new EngineContentLogger() };
        builder.Run(new ContentBuilderParams
        {
            Mode = ContentBuilderMode.Builder,
            WorkingDirectory = assets,
            SourceDirectory = assets,
            OutputDirectory = Path.Combine(_root, "Content", "Bin"),
            Platform = TargetPlatform.DesktopGL,
        });
        Assert.Equal(0u, builder.FailedToBuild);

        var xnb = Path.Combine(_root, "Content", "Bin", "Content", "Fonts", "Kenney Future.xnb");
        Assert.True(File.Exists(xnb), $"Built font missing at {xnb}");

        var font = ParseSpriteFontXnb(File.ReadAllBytes(xnb));

        // Advance the runtime uses is kerning.X + kerning.Y + kerning.Z
        // (LeftSideBearing + Width + RightSideBearing). The SpriteFont's
        // cropping width carries the TrueType horizontal advance (XAdvance).
        foreach (var ch in new[] { 'A', 'R', 'E', 'N', 'S', 'I', '.', ' ' })
        {
            var index = font.Characters.IndexOf(ch);
            Assert.True(index >= 0, $"glyph '{ch}' missing from built font");

            var bounds = font.GlyphBounds[index];
            var cropping = font.Cropping[index];
            var kerning = font.Kerning[index];
            var advance = kerning.X + kerning.Y + kerning.Z;

            Assert.True(cropping.Width > 0, $"glyph '{ch}' has no XAdvance");
            Assert.Equal((float)cropping.Width, advance, precision: 3);

            // The old bug: advance was the ink width only. For these glyphs the
            // true advance includes side bearings / whitespace width and must be
            // strictly larger than the ink bounds (so letters cannot touch).
            Assert.True(
                advance > bounds.Width,
                $"glyph '{ch}' advance {advance} must exceed ink width {bounds.Width}");
        }

        // Concretely pins the fixture metrics at the default 12pt (18px line height):
        // 'A' XAdvance 13 (not ink width 10), space XAdvance 4 (not 1).
        Assert.Equal(13f, AdvanceOf(font, 'A'));
        Assert.Equal(4f, AdvanceOf(font, ' '));
        Assert.Equal(18, font.LineSpacing);
        Assert.Equal(0f, font.Spacing);
    }

    private static float AdvanceOf(ParsedFont font, char ch)
    {
        var index = font.Characters.IndexOf(ch);
        Assert.True(index >= 0, $"glyph '{ch}' missing");
        var kerning = font.Kerning[index];
        return kerning.X + kerning.Y + kerning.Z;
    }

    private sealed class ParsedFont
    {
        public List<char> Characters { get; } = new();
        public List<(int X, int Y, int Width, int Height)> GlyphBounds { get; } = new();
        public List<(int X, int Y, int Width, int Height)> Cropping { get; } = new();
        public List<(float X, float Y, float Z)> Kerning { get; } = new();
        public int LineSpacing { get; set; }
        public float Spacing { get; set; }
    }

    /// <summary>
    /// Minimal reader for a MonoGame SpriteFont XNB (Texture2D + glyph bounds +
    /// cropping + char map + line spacing + spacing + kerning + default char).
    /// Avoids needing a GraphicsDevice just to inspect glyph metrics.
    /// </summary>
    private static ParsedFont ParseSpriteFontXnb(byte[] data)
    {
        using var stream = new MemoryStream(data);
        using var reader = new BinaryReader(stream);
        Assert.Equal("XNB", Encoding.ASCII.GetString(reader.ReadBytes(3)));
        stream.Position += 1 + 1 + 1 + 4; // platform, version, flags, file size

        var readerCount = Read7BitEncodedInt(reader);
        for (var i = 0; i < readerCount; i++)
        {
            var nameLength = Read7BitEncodedInt(reader);
            stream.Position += nameLength + 4; // reader type name + version
        }

        _ = Read7BitEncodedInt(reader); // shared resource count
        _ = Read7BitEncodedInt(reader); // root type id
        _ = Read7BitEncodedInt(reader); // Texture2D type id

        _ = reader.ReadInt32(); // surface format
        _ = reader.ReadInt32(); // width
        _ = reader.ReadInt32(); // height
        var mipCount = reader.ReadInt32();
        for (var mip = 0; mip < mipCount; mip++)
        {
            var dataSize = reader.ReadInt32();
            stream.Position += dataSize;
        }

        var font = new ParsedFont();
        ReadRectangles(reader, font.GlyphBounds);
        ReadRectangles(reader, font.Cropping);

        _ = Read7BitEncodedInt(reader); // char list type id
        var charCount = reader.ReadInt32();
        var rawChars = reader.ReadBytes(charCount);
        Assert.Equal(charCount, rawChars.Length);
        foreach (var b in rawChars)
            font.Characters.Add((char)b);

        font.LineSpacing = reader.ReadInt32();
        font.Spacing = reader.ReadSingle();

        _ = Read7BitEncodedInt(reader); // vector3 list type id
        var kerningCount = reader.ReadInt32();
        for (var i = 0; i < kerningCount; i++)
            font.Kerning.Add((reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));

        return font;
    }

    private static void ReadRectangles(BinaryReader reader, List<(int X, int Y, int Width, int Height)> destination)
    {
        _ = Read7BitEncodedInt(reader); // list type id
        var count = reader.ReadInt32();
        for (var i = 0; i < count; i++)
            destination.Add((reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()));
    }

    private static int Read7BitEncodedInt(BinaryReader reader)
    {
        var result = 0;
        var shift = 0;
        while (true)
        {
            var b = reader.ReadByte();
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return result;
            shift += 7;
        }
    }

    public void Dispose()
    {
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
}
