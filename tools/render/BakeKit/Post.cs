using System.Numerics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace T2D.Tools.BakeKit;

// ---------------------------------------------------------------------------
// Post-processing: supersample downscale (box AA), outline, palette
// quantization, trim. All steps operate on transparent-background RGBA.
// ---------------------------------------------------------------------------

public static class Post
{
    public static Image<Rgba32> Downscale(RenderTarget rt, int factor)
    {
        int w = rt.Width / factor, h = rt.Height / factor;
        var img = new Image<Rgba32>(w, h);
        float inv = 1f / factor;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int dy = 0; dy < factor; dy++)
                for (int dx = 0; dx < factor; dx++)
                {
                    var c = rt.Color[(y * factor + dy) * rt.Width + (x * factor + dx)];
                    float af = c.A / 255f;
                    r += c.R * af; g += c.G * af; b += c.B * af; a += af;
                }
                if (a > 0.001f)
                {
                    img[x, y] = new Rgba32(
                        (byte)Math.Clamp(r / a, 0, 255),
                        (byte)Math.Clamp(g / a, 0, 255),
                        (byte)Math.Clamp(b / a, 0, 255),
                        (byte)Math.Clamp(a * inv * 255, 0, 255));
                }
                else img[x, y] = default;
            }
        }
        return img;
    }

    /// <summary>Subtle dark outline: a 1px ring outside the silhouette.</summary>
    public static void Outline(Image<Rgba32> img, string outlineColor, int width)
    {
        var oc = ParseColor(outlineColor);
        int w = img.Width, h = img.Height;
        var mask = new bool[w * h];
        for (int i = 0; i < mask.Length; i++) mask[i] = img[i % w, i / w].A > 0;

        for (int it = 0; it < width; it++)
        {
            var add = new List<int>();
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (mask[i]) continue;
                bool edge =
                    (x > 0 && mask[i - 1]) || (x < w - 1 && mask[i + 1]) ||
                    (y > 0 && mask[i - w]) || (y < h - 1 && mask[i + w]);
                if (edge) add.Add(i);
            }
            foreach (var i in add)
            {
                img[i % w, i / w] = oc;
                mask[i] = true;
            }
            if (add.Count == 0) break;
        }
    }

    /// <summary>Posterize RGB to a fixed number of levels per channel (keeps the
    /// raycast/tactics look cohesive across packs).</summary>
    public static void Posterize(Image<Rgba32> img, int levels)
    {
        if (levels <= 1) return;
        float n = levels - 1;
        for (int y = 0; y < img.Height; y++)
        for (int x = 0; x < img.Width; x++)
        {
            var c = img[x, y];
            if (c.A == 0) continue;
            img[x, y] = new Rgba32(
                (byte)Math.Clamp(MathF.Round(c.R / 255f * n) / n * 255f, 0, 255),
                (byte)Math.Clamp(MathF.Round(c.G / 255f * n) / n * 255f, 0, 255),
                (byte)Math.Clamp(MathF.Round(c.B / 255f * n) / n * 255f, 0, 255),
                c.A);
        }
    }

    public static void Quantize(Image<Rgba32> img, int maxColors)
    {
        if (maxColors <= 0) return;
        img.Mutate(ctx => ctx.Quantize(new WuQuantizer(new QuantizerOptions { MaxColors = maxColors, Dither = null })));
    }

    /// <summary>Optional hue rotation (degrees, 0 disables) applied before the
    /// outline. Used for faction/resource recolor proofs.</summary>
    public static void HueShift(Image<Rgba32> img, float degrees)
    {
        if (degrees == 0f) return;
        img.Mutate(ctx => ctx.Hue(degrees));
    }

    /// <summary>Crop to content bbox + padding. Returns (image, offsetX, offsetY) where
    /// offsets are the content origin inside the old canvas.</summary>
    public static (Image<Rgba32>, int, int) Trim(Image<Rgba32> img, int pad)
    {
        int w = img.Width, h = img.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (img[x, y].A > 0)
            {
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < 0) return (img.Clone(), 0, 0);
        minX = Math.Max(0, minX - pad); minY = Math.Max(0, minY - pad);
        maxX = Math.Min(w - 1, maxX + pad); maxY = Math.Min(h - 1, maxY + pad);
        var rect = new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        return (img.Clone(ctx => ctx.Crop(rect)), minX, minY);
    }

    public static Rgba32 ParseColor(string hex)
    {
        hex = hex.TrimStart('#');
        return new Rgba32(
            Convert.ToByte(hex[..2], 16),
            Convert.ToByte(hex[2..4], 16),
            Convert.ToByte(hex[4..6], 16),
            (byte)(hex.Length >= 8 ? Convert.ToByte(hex[6..8], 16) : 255));
    }
}
