using System.Numerics;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;
using SharpGLTF.Geometry.VertexTypes;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace T2D.Tools.BakeKit;

// ---------------------------------------------------------------------------
// Baked triangle + texture types shared by the loader and the rasterizer.
// ---------------------------------------------------------------------------

public sealed class Tri
{
    public Vector3 A, B, C;               // world-space positions
    public Vector3 NA, NB, NC;            // world-space normals
    public Vector2 TA, TB, TC;            // texture coords
    public Vector4 Color = Vector4.One;   // flat color when Texture == null
    public Texture? Texture;              // null => flat color

    public Tri AsTransformed(Matrix4x4 m)
    {
        return new Tri
        {
            A = Vector3.Transform(A, m),
            B = Vector3.Transform(B, m),
            C = Vector3.Transform(C, m),
            NA = Vector3.TransformNormal(NA, m),
            NB = Vector3.TransformNormal(NB, m),
            NC = Vector3.TransformNormal(NC, m),
            TA = TA, TB = TB, TC = TC,
            Color = Color,
            Texture = Texture,
        };
    }
}

public sealed class Texture
{
    public Rgba32[] Pixels = Array.Empty<Rgba32>();
    public int Width, Height;

    public Rgba32 Sample(Vector2 uv)
    {
        float u = uv.X - MathF.Floor(uv.X);
        float v = uv.Y - MathF.Floor(uv.Y);
        int x = Math.Clamp((int)(u * Width), 0, Width - 1);
        int y = Math.Clamp((int)(v * Height), 0, Height - 1); // glTF UV origin is top-left; rows go down
        return Pixels[y * Width + x];
    }
}

// ---------------------------------------------------------------------------
// Scene triangle extraction (GLB via SharpGLTF, OBJ via a minimal loader).
// ---------------------------------------------------------------------------

public sealed class ModelSource : IDisposable
{
    public ModelRoot Root = null!;
    public string Path = "";
    private readonly Dictionary<string, Texture> _texCache = new();

    public static ModelSource Load(string path)
    {
        var src = new ModelSource { Path = path };
        src.Root = ModelRoot.Load(path);
        return src;
    }

    /// <summary>Local matrices for all nodes, with animation overrides applied.</summary>
    public Matrix4x4[] SampleLocals(Animation? anim, float time)
    {
        var locals = new Matrix4x4[Root.LogicalNodes.Count];
        foreach (var node in Root.LogicalNodes)
        {
            var m = node.LocalMatrix;
            if (anim != null)
            {
                var t = anim.FindTranslationChannel(node)?.GetTranslationSampler().CreateCurveSampler().GetPoint(time);
                var r = anim.FindRotationChannel(node)?.GetRotationSampler().CreateCurveSampler().GetPoint(time);
                var s = anim.FindScaleChannel(node)?.GetScaleSampler().CreateCurveSampler().GetPoint(time);
                if (t.HasValue || r.HasValue || s.HasValue)
                {
                    m = Matrix4x4.CreateScale(s.HasValue && s.Value.LengthSquared() > 1e-9f ? s.Value : Vector3.One)
                      * Matrix4x4.CreateFromQuaternion(r ?? Quaternion.Identity)
                      * Matrix4x4.CreateTranslation(t ?? Vector3.Zero);
                }
            }
            locals[node.LogicalIndex] = m;
        }
        return locals;
    }

    /// <summary>World matrices from sampled locals, with an optional root rotation around the world origin.</summary>
    public Dictionary<int, Matrix4x4> BuildWorld(Matrix4x4[] locals, Matrix4x4? rootOverride)
    {
        var world = new Dictionary<int, Matrix4x4>();
        void Walk(Node node, Matrix4x4 parent)
        {
            var m = locals[node.LogicalIndex] * parent;
            world[node.LogicalIndex] = m;
            foreach (var child in node.VisualChildren) Walk(child, m);
        }
        foreach (var scene in Root.LogicalScenes)
        {
            foreach (var child in scene.VisualChildren) Walk(child, Matrix4x4.Identity);
        }
        if (rootOverride.HasValue)
        {
            var rot = rootOverride.Value;
            foreach (var k in world.Keys.ToArray()) world[k] = rot * world[k]; // rotate whole model around world origin
        }
        return world;
    }

    /// <summary>Collects world-space triangles using the given world matrices.</summary>
    public List<Tri> CollectTriangles(Dictionary<int, Matrix4x4> world)
    {
        var result = new List<Tri>(8192);
        foreach (var node in Root.LogicalNodes)
        {
            if (node.Mesh == null) continue;
            if (!world.TryGetValue(node.LogicalIndex, out var nodeWorld)) continue;

            var skin = node.Skin;
            IGeometryTransform xform;
            if (skin != null)
            {
                var ibm = new Matrix4x4[skin.Joints.Count];
                var jw = new Matrix4x4[skin.Joints.Count];
                for (int i = 0; i < skin.Joints.Count; i++)
                {
                    ibm[i] = skin.InverseBindMatrices[i];
                    jw[i] = world.TryGetValue(skin.Joints[i].LogicalIndex, out var m) ? m : Matrix4x4.Identity;
                }
                xform = new SkinnedTransform(ibm, jw, default(SparseWeight8), false);
            }
            else
            {
                xform = new RigidTransform(nodeWorld);
            }

            foreach (var tri in node.Mesh.EvaluateTriangles<VertexPositionNormal, VertexTexture1, VertexEmpty>(xform))
            {
                var tex = GetTexture(tri.Material);
                var factor = GetBaseColorFactor(tri.Material);
                var a = tri.A; var b = tri.B; var c = tri.C;
                result.Add(new Tri
                {
                    A = a.Geometry.Position,
                    B = b.Geometry.Position,
                    C = c.Geometry.Position,
                    NA = a.Geometry.Normal,
                    NB = b.Geometry.Normal,
                    NC = c.Geometry.Normal,
                    TA = a.Material.GetTexCoord(0),
                    TB = b.Material.GetTexCoord(0),
                    TC = c.Material.GetTexCoord(0),
                    Color = factor,
                    Texture = tex,
                });
            }
        }
        return result;
    }

    /// <summary>
    /// Builds world matrices for THIS model's hierarchy, using local poses from a
    /// rig/animation source (matched by node name). Used when character GLBs ship
    /// without clips (KayKit): the rig file provides the animation channels.
    /// </summary>
    public Dictionary<int, Matrix4x4> BuildPosedWorld(ModelSource? rigSource, Animation? anim, float time,
        Matrix4x4? rootOverride, Dictionary<string, Matrix4x4>? localOverrides = null)
    {
        var rigByName = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        if (rigSource != null && rigSource != this)
        {
            var rigLocals = rigSource.SampleLocals(anim, time);
            foreach (var n in rigSource.Root.LogicalNodes)
                rigByName[n.Name] = rigLocals[n.LogicalIndex];
        }

        var locals = new Matrix4x4[Root.LogicalNodes.Count];
        foreach (var node in Root.LogicalNodes)
        {
            Matrix4x4 m = node.LocalMatrix;
            if (localOverrides != null && node.Name != null && localOverrides.TryGetValue(node.Name, out var ov)) m = ov;
            else if (node.Name != null && rigByName.TryGetValue(node.Name, out var rl)) m = rl;
            locals[node.LogicalIndex] = m;
        }
        return BuildWorld(locals, rootOverride);
    }

    /// <summary>Convenience: sample a clip at a time and collect triangles with an optional root rotation.</summary>
    public List<Tri> CollectTriangles(string? clipName = null, float time = 0f, Matrix4x4? rootOverride = null)
    {
        var anim = FindClip(clipName);
        return CollectTriangles(BuildWorld(SampleLocals(anim, time), rootOverride));
    }

    private Animation? FindClip(string? clipName)
    {
        if (string.IsNullOrEmpty(clipName)) return null;
        var anim = Root.LogicalAnimations.FirstOrDefault(a => string.Equals(a.Name, clipName, StringComparison.OrdinalIgnoreCase));
        if (anim == null && Root.LogicalAnimations.Count > 0) anim = Root.LogicalAnimations[0];
        return anim;
    }

    private Texture? GetTexture(Material material)
    {
        var key = material.Name ?? material.LogicalIndex.ToString();
        if (_texCache.TryGetValue(key, out var cached)) return cached;

        Texture? tex = null;
        var channel = material.Channels.FirstOrDefault(c => c.Texture != null);
        var image = channel.Texture?.PrimaryImage;
        if (image != null)
        {
            var mem = image.Content.Content;
            if (!mem.IsEmpty)
            {
                using var loaded = SixLabors.ImageSharp.Image.Load<Rgba32>(mem.Span);
                var t = new Texture { Width = loaded.Width, Height = loaded.Height, Pixels = new Rgba32[loaded.Width * loaded.Height] };
                loaded.CopyPixelDataTo(t.Pixels);
                tex = t;
            }
        }
        _texCache[key] = tex;
        if (tex == null && channel != null)
        {
            var img = channel.Texture?.PrimaryImage;
            Console.WriteLine($"  [warn] material '{key}' has no usable image (primary={(img != null)}, contentBytes={(img != null ? img.Content.Content.Length : -1)})");
        }
        return tex;
    }

    private static Vector4 GetBaseColorFactor(Material material)
    {
        var ch = material.Channels.FirstOrDefault(c => c.Key == "BaseColor");
        if (ch != null)
        {
            var p = ch.Parameter;
            return new Vector4(p.X, p.Y, p.Z, p.W);
        }
        return Vector4.One;
    }

    public void Dispose() { }
}

// ---------------------------------------------------------------------------
// Minimal OBJ loader for the Medieval Builder square tiles (flat Kd colors).
// ---------------------------------------------------------------------------

public static class ObjLoader
{
    public sealed class ObjMaterial
    {
        public Vector4 Kd = Vector4.One;
        public string? MapKd;
    }

    public static List<Tri> Load(string objPath, string packsRoot)
    {
        var dir = Path.GetDirectoryName(objPath)!;
        var materials = new Dictionary<string, ObjMaterial>(StringComparer.OrdinalIgnoreCase);
        ObjMaterial? current = null;

        var lines = File.ReadAllLines(objPath);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("mtllib", StringComparison.OrdinalIgnoreCase))
            {
                var mtl = Path.Combine(dir, line.Substring(6).Trim().Replace('\\', '/'));
                if (File.Exists(mtl)) ParseMtl(mtl, materials);
            }
        }

        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<Tri>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                verts.Add(new Vector3(Num(p[1]), Num(p[2]), Num(p[3])));
            }
            else if (line.StartsWith("vt ", StringComparison.Ordinal))
            {
                var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                uvs.Add(new Vector2(Num(p[1]), Num(p[2])));
            }
            else if (line.StartsWith("usemtl", StringComparison.Ordinal))
            {
                var name = line.Substring(6).Trim();
                materials.TryGetValue(name, out current);
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var face = new List<(Vector3 pos, Vector2 uv)>();
                for (int i = 1; i < p.Length; i++)
                {
                    var parts = p[i].Split('/');
                    var vi = int.Parse(parts[0]) - 1;
                    var uv = parts.Length > 1 && parts[1].Length > 0 && int.TryParse(parts[1], out var ti)
                        ? uvs[ti - 1] : Vector2.Zero;
                    face.Add((verts[vi], uv));
                }
                for (int i = 2; i < face.Count; i++)
                {
                    tris.Add(MakeTri(face[0], face[i - 1], face[i], current));
                }
            }
        }
        return tris;

        static float Num(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        static Tri MakeTri((Vector3 pos, Vector2 uv) a, (Vector3 pos, Vector2 uv) b, (Vector3 pos, Vector2 uv) c, ObjMaterial? m)
        {
            var n = Vector3.Normalize(Vector3.Cross(b.pos - a.pos, c.pos - a.pos));
            var color = m?.Kd ?? Vector4.One;
            // OBJ Kd is often dark; lift slightly for the shared recipe lighting.
            color = new Vector4(Math.Min(1f, color.X * 1.15f), Math.Min(1f, color.Y * 1.15f), Math.Min(1f, color.Z * 1.15f), 1f);
            return new Tri
            {
                A = a.pos, B = b.pos, C = c.pos,
                NA = n, NB = n, NC = n,
                TA = a.uv, TB = b.uv, TC = c.uv,
                Color = color,
                Texture = null,
            };
        }

        static void ParseMtl(string mtlPath, Dictionary<string, ObjMaterial> outMats)
        {
            ObjMaterial? m = null;
            foreach (var raw in File.ReadAllLines(mtlPath))
            {
                var line = raw.Trim();
                if (line.StartsWith("newmtl", StringComparison.Ordinal))
                {
                    m = new ObjMaterial();
                    outMats[line.Substring(6).Trim()] = m;
                }
                else if (m != null)
                {
                    if (line.StartsWith("Kd ", StringComparison.Ordinal))
                    {
                        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        m.Kd = new Vector4(Num(p[1]), Num(p[2]), Num(p[3]), 1f);
                    }
                    else if (line.StartsWith("map_Kd", StringComparison.OrdinalIgnoreCase))
                    {
                        m.MapKd = line.Substring(6).Trim();
                    }
                }
            }
        }
    }
}
