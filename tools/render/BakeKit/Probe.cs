using System.Numerics;
using SharpGLTF.Schema2;

namespace T2D.Tools.BakeKit;

public static class Probe
{
    public static void Run(string[] args)
    {
        foreach (var path in args)
        {
            Console.WriteLine($"=== {path}");
            var model = ModelRoot.Load(path);
            Console.WriteLine($"  meshes={model.LogicalMeshes.Count} skins={model.LogicalSkins.Count} anims={model.LogicalAnimations.Count} nodes={model.LogicalNodes.Count}");

            foreach (var anim in model.LogicalAnimations)
            {
                Console.WriteLine($"  anim[{anim.LogicalIndex}] '{anim.Name}' duration={anim.Duration:F3} channels={anim.Channels.Count}");
            }

            foreach (var skin in model.LogicalSkins)
            {
                Console.WriteLine($"  skin '{skin.Name}' joints={skin.Joints.Count} ibmAccessor={(skin.InverseBindMatrices != null)}");
            }

            foreach (var mesh in model.LogicalMeshes)
            {
                Console.WriteLine($"  mesh '{mesh.Name}' prims={mesh.Primitives.Count} verts={mesh.Primitives.Sum(p => p.GetVertexAccessor("POSITION").Count)}");
                foreach (var prim in mesh.Primitives)
                {
                    var attrs = string.Join(",", prim.VertexAccessors.Keys);
                    var m = prim.Material;
                    var chan = string.Join(",", m.Channels.Select(c => c.Key));
                    Console.WriteLine($"    prim attrs=[{attrs}] material='{m.Name}' channels=[{chan}]");
                }
            }

            // Dump first 40 nodes and flag skinned mesh nodes / animated nodes.
            foreach (var node in model.LogicalNodes.Take(60))
            {
                string flags = "";
                if (node.Mesh != null) flags += " mesh:" + node.Mesh.Name;
                if (node.Skin != null) flags += " skin";
                flags += $" local={Short(node.LocalMatrix)}";
                Console.WriteLine($"  node[{node.LogicalIndex}] '{node.Name}'{flags}");
            }

            // animation channel coverage summary
            foreach (var anim in model.LogicalAnimations)
            {
                var byPath = anim.Channels.GroupBy(c => c.TargetNodePath).Select(g => $"{g.Key}:{g.Count()}");
                Console.WriteLine($"  anim '{anim.Name}' channels by path: {string.Join(" ", byPath)}");
                var animNodes = anim.Channels.Select(c => c.TargetNode?.Name).Where(n => n != null).Distinct().Take(30);
                Console.WriteLine($"  anim '{anim.Name}' targets nodes: {string.Join(", ", animNodes)}");
            }

            // textures embedded?
            foreach (var mat in model.LogicalMaterials)
            {
                var parts = new List<string>();
                foreach (var ch in mat.Channels)
                {
                    if (ch.Texture == null) { parts.Add($"{ch.Key}:-"); continue; }
                    var img = ch.Texture.PrimaryImage;
                    var len = img == null ? -1 : img.Content.Content.Length;
                    parts.Add($"{ch.Key}:{len}");
                }
                Console.WriteLine($"  mat '{mat.Name}' [{string.Join(" ", parts)}]");
            }
        }
    }

    private static string Short(Matrix4x4 m)
    {
        return $"[{m.M11:0.##},{m.M12:0.##},{m.M13:0.##},{m.M14:0.##} | {m.M21:0.##},{m.M22:0.##},{m.M23:0.##} | {m.M31:0.##},{m.M32:0.##},{m.M33:0.##} | {m.M41:0.##},{m.M42:0.##},{m.M43:0.##}]";
    }
}
