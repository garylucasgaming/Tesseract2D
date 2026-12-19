using System.Numerics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace T2D.Tools.BakeKit;

// ---------------------------------------------------------------------------
// Software rasterizer: fixed orthographic camera, camera-relative directional
// light, z-buffer, drop shadow on the ground plane, supersampled output.
// No GPU, no native dependencies — deterministic across machines.
// ---------------------------------------------------------------------------

public sealed class Camera
{
    public Matrix4x4 View;          // world -> view (row: Transform(v, View))
    public Vector3 LightWorld;      // world-space direction towards the light (normalized)
    public float HalfWidth;         // world units visible half-width
    public float HalfHeight;        // world units visible half-height
    /// <summary>Screen offset (device px) so callers can place the world origin at an anchor point.</summary>
    public float OffsetX, OffsetY;

    public static Camera Create(float pitchDeg, float yawDeg, Vector3 target, float halfW, float halfH, Vector3 lightView)
    {
        float pitch = MathF.PI * pitchDeg / 180f;
        float yaw = MathF.PI * yawDeg / 180f;
        var dir = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        var eye = target + dir;
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);

        // world-space light = inverse view rotation applied to the view-space light
        var m = view;
        var lightWorld = Vector3.Normalize(new Vector3(
            lightView.X * m.M11 + lightView.Y * m.M21 + lightView.Z * m.M31,
            lightView.X * m.M12 + lightView.Y * m.M22 + lightView.Z * m.M32,
            lightView.X * m.M13 + lightView.Y * m.M23 + lightView.Z * m.M33));

        return new Camera { View = view, LightWorld = lightWorld, HalfWidth = halfW, HalfHeight = halfH };
    }
}

public sealed class RenderTarget
{
    public int Width, Height;
    public float[] Z = null!;
    public Rgba32[] Color = null!;

    public static RenderTarget Create(int w, int h)
    {
        return new RenderTarget
        {
            Width = w, Height = h,
            Z = new float[w * h],
            Color = new Rgba32[w * h],
        };
    }

    public void Clear()
    {
        Array.Fill(Z, float.NegativeInfinity);
        Array.Fill(Color, default);
    }
}

public static class Rasterizer
{
    /// <summary>
    /// Rasterizes tris into target. Screen mapping: world-x (camera right) ->
    /// pixel +x, world-y (camera up) -> pixel -y; depth = view z, larger = closer.
    /// </summary>
    public static void Render(RenderTarget rt, Camera cam, IReadOnlyList<Tri> tris,
                              Recipe recipe, bool shadowPass, int ss, float shadowLengthClamp)
    {
        int w = rt.Width, h = rt.Height;
        var zbuf = rt.Z;
        var col = rt.Color;

        float pxPerU = w / (2f * cam.HalfWidth);
        float centerX = w * 0.5f + cam.OffsetX * ss;
        float centerY = h * 0.5f + cam.OffsetY * ss;

        var v = new Vector3[3];
        var n = new Vector3[3];
        var t = new Vector2[3];

        var amb = recipe.Ambient;
        var dif = recipe.Diffuse;
        var light = new Vector3(recipe.LightR, recipe.LightG, recipe.LightB);
        var shadowColor = new Rgba32(0, 0, 0, (byte)(recipe.ShadowAlpha * 255));

        for (int i = 0; i < tris.Count; i++)
        {
            var tri = tris[i];
            for (int k = 0; k < 3; k++)
            {
                var p = k == 0 ? tri.A : k == 1 ? tri.B : tri.C;
                if (shadowPass)
                {
                    // project to ground plane y=0 away from the light
                    var lw = cam.LightWorld;
                    float horiz = MathF.Sqrt(lw.X * lw.X + lw.Z * lw.Z);
                    float len = MathF.Min(p.Y / MathF.Max(0.12f, lw.Y), shadowLengthClamp / MathF.Max(0.1f, horiz));
                    if (len < 0) len = 0;
                    p -= lw * len; // move away from the light down to the ground
                    p.Y = 0;
                }
                var vp = Vector3.Transform(p, cam.View);
                v[k] = vp;
                t[k] = k == 0 ? tri.TA : k == 1 ? tri.TB : tri.TC;
            }

            // flat (faceted) shading: KayKit low-poly look
            var faceNormal = Vector3.Normalize(Vector3.Cross(tri.B - tri.A, tri.C - tri.A));
            n[0] = n[1] = n[2] = faceNormal;

            // screen space (supersampled grid)
            float sx0 = centerX + v[0].X * pxPerU, sy0 = centerY - v[0].Y * pxPerU;
            float sx1 = centerX + v[1].X * pxPerU, sy1 = centerY - v[1].Y * pxPerU;
            float sx2 = centerX + v[2].X * pxPerU, sy2 = centerY - v[2].Y * pxPerU;

            float area = (sx1 - sx0) * (sy2 - sy0) - (sx2 - sx0) * (sy1 - sy0);
            if (MathF.Abs(area) < 1e-9f) continue;
            float invArea = 1f / area;

            float minX = MathF.Max(0f, MathF.Min(sx0, MathF.Min(sx1, sx2)));
            float maxX = MathF.Min(w - 0.0001f, MathF.Max(sx0, MathF.Max(sx1, sx2)) + 1f);
            float minY = MathF.Max(0f, MathF.Min(sy0, MathF.Min(sy1, sy2)));
            float maxY = MathF.Min(h - 0.0001f, MathF.Max(sy0, MathF.Max(sy1, sy2)) + 1f);
            if (minX > maxX || minY > maxY) continue;

            // flat shading: one luminance for the whole face
            var shade = new Vector3[3];
            {
                float ndl = Vector3.Dot(faceNormal, cam.LightWorld);
                ndl = Math.Clamp(ndl, 0f, 1f);
                float lum = amb + dif * ndl;
                var l = new Vector3(MathF.Min(1f, lum * light.X), MathF.Min(1f, lum * light.Y), MathF.Min(1f, lum * light.Z));
                shade[0] = shade[1] = shade[2] = l;
            }

            var tex = tri.Texture;
            var baseColor = tri.Color;

            int x0 = (int)minX, x1 = (int)maxX;
            int y0 = (int)minY, y1 = (int)maxY;

            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f;
                    float w0 = ((sx1 - px) * (sy2 - py) - (sx2 - px) * (sy1 - py)) * invArea;
                    float w1 = ((sx2 - px) * (sy0 - py) - (sx0 - px) * (sy2 - py)) * invArea;
                    float w2 = 1f - w0 - w1;
                    if (w0 < -0.0005f || w1 < -0.0005f || w2 < -0.0005f) continue;

                    float z = w0 * v[0].Z + w1 * v[1].Z + w2 * v[2].Z;
                    int idx = y * w + x;

                    if (!shadowPass)
                    {
                        float zn = zbuf[idx];
                        if (z < zn) continue;
                        zbuf[idx] = z;

                        var lum = new Vector3(
                            w0 * shade[0].X + w1 * shade[1].X + w2 * shade[2].X,
                            w0 * shade[0].Y + w1 * shade[1].Y + w2 * shade[2].Y,
                            w0 * shade[0].Z + w1 * shade[1].Z + w2 * shade[2].Z);

                        Rgba32 src;
                        if (tex != null)
                        {
                            var uv = new Vector2(
                                w0 * t[0].X + w1 * t[1].X + w2 * t[2].X,
                                w0 * t[0].Y + w1 * t[1].Y + w2 * t[2].Y);
                            var s = tex.Sample(uv);
                            float r = s.R / 255f, g = s.G / 255f, b = s.B / 255f;
                            src = new Rgba32(
                                (byte)(Math.Clamp(r * lum.X * baseColor.X, 0f, 1f) * 255),
                                (byte)(Math.Clamp(g * lum.Y * baseColor.Y, 0f, 1f) * 255),
                                (byte)(Math.Clamp(b * lum.Z * baseColor.Z, 0f, 1f) * 255),
                                (byte)(255 * Math.Clamp(baseColor.W, 0f, 1f)));
                        }
                        else
                        {
                            src = new Rgba32(
                                (byte)(Math.Clamp(baseColor.X * lum.X, 0f, 1f) * 255),
                                (byte)(Math.Clamp(baseColor.Y * lum.Y, 0f, 1f) * 255),
                                (byte)(Math.Clamp(baseColor.Z * lum.Z, 0f, 1f) * 255),
                                (byte)(255 * Math.Clamp(baseColor.W, 0f, 1f)));
                        }
                        col[idx] = src;
                    }
                    else
                    {
                        // shadow only lands on empty pixels (under the sprite)
                        if (col[idx].A != 0) continue;
                        col[idx] = shadowColor;
                    }
                }
            }
        }
    }
}
