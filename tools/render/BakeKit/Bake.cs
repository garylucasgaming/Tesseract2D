using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.PixelFormats;
using GameImage = SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>;

namespace T2D.Tools.BakeKit;

// ---------------------------------------------------------------------------
// Bake pipeline. One path for all templates: units (8 directions × frames),
// props, square iso tiles and portraits -> PNG + manifest.json.
// ---------------------------------------------------------------------------

public sealed class Bake
{
    private Recipe _r = new();
    private int _ss = 2;
    private readonly Dictionary<string, ModelSource> _models = new();
    private readonly List<ManifestEntry> _manifest = new();

    private Vector3 LightVec() => new(_r.LightView[0], _r.LightView[1], _r.LightView[2]);

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("bake <recipe.json>");
            return ExitCodes.BadArguments;
        }

        var sw = Stopwatch.StartNew();
        var baker = new Bake();
        try
        {
            baker.Execute(args[0]);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FATAL: " + ex);
            return ExitCodes.Error;
        }
        sw.Stop();
        Console.WriteLine($"bake done in {sw.Elapsed.TotalSeconds:F1}s — {baker._manifest.Count} sprites");
        return ExitCodes.Success;
    }

    private void Execute(string recipePath)
    {
        _r = Recipe.Load(recipePath);
        _ss = Math.Max(1, _r.SuperSample);
        Console.WriteLine("recipe defaults:\n" + _r.ToJson());

        var outRoot = _r.OutputDir;
        Directory.CreateDirectory(outRoot);
        Directory.CreateDirectory(Path.Combine(outRoot, "units"));
        Directory.CreateDirectory(Path.Combine(outRoot, "props"));
        Directory.CreateDirectory(Path.Combine(outRoot, "tiles"));
        Directory.CreateDirectory(Path.Combine(outRoot, "portraits"));

        foreach (var unit in _r.Units ?? new()) BakeUnit(unit);
        foreach (var prop in _r.Props ?? new()) BakeProp(prop);
        foreach (var tile in _r.Tiles ?? new()) BakeTile(tile);
        foreach (var portrait in _r.Portraits ?? new()) BakePortrait(portrait);

        WriteManifest(recipePath);
        WritePreview();

        // per-recipe provenance note (URLs/hashes are filled in the repo Licenses note)
        var prov = new BakeProvenance
        {
            packsRoot = _r.PacksRoot,
            recipe = _r.ToJson(),
            sprites = _manifest,
        };
        File.WriteAllText(Path.Combine(outRoot, "bake-provenance.json"),
            JsonSerializer.Serialize(prov, new JsonSerializerOptions { WriteIndented = true }));
    }

    // -- units ---------------------------------------------------------------

    private void BakeUnit(UnitBake unit)
    {
        var model = GetModel(unit.Model);
        var animModel = string.IsNullOrEmpty(unit.AnimationModel) ? model : GetModel(unit.AnimationModel);
        var anim = animModel.Root.LogicalAnimations.FirstOrDefault(
            a => string.Equals(a.Name, unit.IdleClip, StringComparison.OrdinalIgnoreCase))
            ?? animModel.Root.LogicalAnimations.FirstOrDefault();
        if (anim == null) throw new Exception($"no animation clip for unit '{unit.Name}'");
        Console.WriteLine($"unit '{unit.Name}': clip '{anim.Name}' ({anim.Duration:F2}s) from {animModel.Path}");

        var axis = new Vector3(unit.AttackAxis[0], unit.AttackAxis[1], unit.AttackAxis[2]);
        if (axis.LengthSquared() < 1e-6f) axis = Vector3.UnitX;
        var armName = unit.AttackArm;
        var baseTime = Math.Min(unit.IdleTimes.FirstOrDefault(), anim.Duration);
        var baseLocals = animModel.SampleLocals(anim, baseTime);
        var armNode = FindNode(animModel.Root, armName);

        // optional real attack clip (e.g. KayKit Character Animations pack);
        // when set, attack frames are sampled from it instead of the procedural swing
        Animation? attackAnim = null;
        var attackSource = animModel;
        if (!string.IsNullOrEmpty(unit.AttackClip))
        {
            attackSource = string.IsNullOrEmpty(unit.AttackAnimationModel) ? animModel : GetModel(unit.AttackAnimationModel);
            attackAnim = attackSource.Root.LogicalAnimations.FirstOrDefault(
                a => string.Equals(a.Name, unit.AttackClip, StringComparison.OrdinalIgnoreCase))
                ?? throw new Exception($"attack clip '{unit.AttackClip}' not found in {attackSource.Path}");
        }

        // per-unit scale: measure the actual posed content height (idle + attack
        // frames) so every unit fills its cell like the existing template art
        var probePoses = new List<(ModelSource src, Animation clip, float time, Dictionary<string, Matrix4x4>?)> { (animModel, anim, baseTime, null) };
        if (attackAnim != null)
        {
            foreach (var t in unit.AttackTimes) probePoses.Add((attackSource, attackAnim, Math.Min(t, attackAnim.Duration), null));
        }
        else
        {
            for (int p = 0; p < unit.AttackPhases.Length; p++)
            {
                Dictionary<string, Matrix4x4>? ov = null;
                if (armNode != null)
                {
                    var deg = unit.AttackPhases[p] * MathF.PI / 180f;
                    ov = new Dictionary<string, Matrix4x4> { [armName] = Matrix4x4.CreateFromAxisAngle(axis, deg) * baseLocals[armNode.LogicalIndex] };
                }
                probePoses.Add((animModel, anim, baseTime, ov));
            }
        }
        float contentTop = 0f;
        var rotProbe = Matrix4x4.CreateRotationY(_r.DirectionYawOffset * MathF.PI / 180f);
        foreach (var (pSrc, pClip, pTime, pOv) in probePoses)
        {
            var probeTris = model.CollectTriangles(model.BuildPosedWorld(pSrc, pClip, pTime, rotProbe, pOv));
            foreach (var w in unit.Weapons ?? new())
            {
                var slotNode = FindNode(model.Root, string.IsNullOrEmpty(w.SlotNode) ? "handslot.r" : w.SlotNode);
                if (slotNode == null) continue;
                var wtris = GetModel(w.Model).CollectTriangles();
                var world = model.BuildPosedWorld(pSrc, pClip, pTime, rotProbe, pOv);
                if (!world.TryGetValue(slotNode.LogicalIndex, out var slotWorld)) continue;
                var attach = AttachMatrix(w);
                foreach (var t in wtris) probeTris.Add(t.AsTransformed(slotWorld * attach));
            }
            foreach (var t in probeTris)
            {
                contentTop = MathF.Max(contentTop, t.A.Y);
                contentTop = MathF.Max(contentTop, t.B.Y);
                contentTop = MathF.Max(contentTop, t.C.Y);
            }
        }
        float pxPerU = 158f / MathF.Max(0.4f, contentTop + 0.05f);
        float halfW = 64f / pxPerU;    // 128px cell
        float halfH = 88f / pxPerU;    // 176px cell

        var frames = new List<(string id, ModelSource src, Animation clip, float time, Dictionary<string, Matrix4x4>? overrides)>();
        for (int i = 0; i < unit.IdleTimes.Length; i++)
        {
            var t = Math.Min(unit.IdleTimes[i], anim.Duration);
            frames.Add((FrameId("idle", i), animModel, anim, t, null));
        }
        if (attackAnim != null)
        {
            for (int p = 0; p < unit.AttackTimes.Length; p++)
                frames.Add((FrameId("attack", p), attackSource, attackAnim, Math.Min(unit.AttackTimes[p], attackAnim.Duration), null));
        }
        else
        {
            for (int p = 0; p < unit.AttackPhases.Length; p++)
            {
                Dictionary<string, Matrix4x4>? overrides = null;
                if (armNode != null)
                {
                    var deg = unit.AttackPhases[p] * MathF.PI / 180f;
                    var swing = Matrix4x4.CreateFromAxisAngle(axis, deg);
                    overrides = new Dictionary<string, Matrix4x4> { [armName] = swing * baseLocals[armNode.LogicalIndex] };
                }
                frames.Add((FrameId("attack", p), animModel, anim, baseTime, overrides));
            }
        }

        // per-frame rendered bbox for consistent vertical placement
        var camBase = Camera.Create(_r.PitchDegrees, _r.CameraYawDegrees, new Vector3(0, 0, 0), halfW, halfH, LightVec());
        float originY = 168f; // feet/ground line inside the 176px cell (8px pad for the shadow tail)
        float hue = unit.HueShift != 0f ? unit.HueShift : _r.HueShiftDegrees;

        foreach (var (id, frameSrc, frameClip, time, overrides) in frames)
        {
            foreach (var (dirName, dirIndex) in _r.Directions.Select((n, i) => (n, i)))
            {
                float yaw = (_r.DirectionYawOffset + 45f * (1 - dirIndex)) * MathF.PI / 180f;
                var rot = Matrix4x4.CreateRotationY(yaw);
                var world = model.BuildPosedWorld(frameSrc, frameClip, time, rot, overrides);

                var tris = new List<Tri>(16384);
                tris.AddRange(model.CollectTriangles(world));
                foreach (var w in unit.Weapons ?? new())
                {
                    var wmodel = GetModel(w.Model);
                    var slotName = string.IsNullOrEmpty(w.SlotNode) ? "handslot.r" : w.SlotNode;
                    var slotNode = FindNode(model.Root, slotName);
                    var slotIdx = slotNode?.LogicalIndex ?? -1;
                    if (slotIdx < 0 || !world.TryGetValue(slotIdx, out var slotWorld)) continue;
                    var attach = AttachMatrix(w);
                    var wtris = wmodel.CollectTriangles();
                    foreach (var t in wtris) tris.Add(t.AsTransformed(slotWorld * attach));
                }

                BakeSprite(tris, camBase, 128, 176, 64, originY, pxPerU,
                    Path.Combine("units", $"{unit.Name}__{id}__{dirName}.png"),
                    entry =>
                    {
                        entry.Kind = "unit"; entry.Unit = unit.Name; entry.Frame = id; entry.Direction = dirName;
                        entry.DirectionIndex = dirIndex;
                        entry.Source = new SourceRef { Model = unit.Model, Pack = PackOf(unit.Model), Clip = anim.Name };
                        entry.Derivation = $"posed via '{(id.StartsWith("attack") && attackAnim != null ? unit.AttackClip : anim.Name)}'" +
                            (id.StartsWith("attack") && attackAnim == null ? " + procedural arm swing" : "") +
                            $"; weapons: {string.Join(", ", (unit.Weapons ?? new()).Select(w => w.Model))}" +
                            (hue != 0f ? $"; hue shift {hue}°" : "");
                        entry.Pivot = new Pivot { X = 64, Y = (int)originY, NormalizedX = 0.5f, NormalizedY = originY / 176f };
                    }, hueShift: hue);
            }
        }
    }

    // -- props -----------------------------------------------------------------

    private void BakeProp(PropBake prop)
    {
        List<Tri> tris;
        if (prop.Model.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
        {
            tris = ObjLoader.Load(FullPath(prop.Model), _r.PacksRoot);
        }
        else
        {
            var model = GetModel(prop.Model);
            tris = model.CollectTriangles();
        }
        if (prop.Scale != 1f)
        {
            var m = Matrix4x4.CreateScale(prop.Scale);
            for (int i = 0; i < tris.Count; i++) tris[i] = tris[i].AsTransformed(m);
        }
        if (prop.YawDegrees != 0f)
        {
            var m = Matrix4x4.CreateRotationY(prop.YawDegrees * MathF.PI / 180f);
            for (int i = 0; i < tris.Count; i++) tris[i] = tris[i].AsTransformed(m);
        }
        if (prop.PitchDegrees != 0f)
        {
            var m = Matrix4x4.CreateRotationX(prop.PitchDegrees * MathF.PI / 180f);
            for (int i = 0; i < tris.Count; i++) tris[i] = tris[i].AsTransformed(m);
        }
        if (tris.Count == 0) throw new Exception($"prop '{prop.Name}' produced no triangles");

        var cam = Camera.Create(_r.PitchDegrees, _r.CameraYawDegrees, Vector3.Zero, 2f, 2f, LightVec());
        Recipe? shadowRecipe = null;
        if (prop.ShadowAlpha >= 0f && MathF.Abs(prop.ShadowAlpha - _r.ShadowAlpha) > 1e-4f)
        {
            shadowRecipe = new Recipe
            {
                PacksRoot = _r.PacksRoot, Ambient = _r.Ambient, Diffuse = _r.Diffuse,
                LightR = _r.LightR, LightG = _r.LightG, LightB = _r.LightB,
                ShadowAlpha = Math.Clamp(prop.ShadowAlpha, 0f, 1f),
                ShadowMaxDistance = _r.ShadowMaxDistance,
            };
        }
        BakeSprite(tris, cam, 320, 320, 160, 300, 88f,
            Path.Combine("props", $"{prop.Name}.png"),
            entry =>
            {
                entry.Kind = "prop"; entry.Unit = prop.Name;
                entry.Source = new SourceRef { Model = prop.Model, Pack = PackOf(prop.Model) };
                entry.Derivation = prop.HueShift != 0f || _r.HueShiftDegrees != 0f
                    ? $"hue shift {(prop.HueShift != 0f ? prop.HueShift : _r.HueShiftDegrees)}°"
                    : null;
                entry.Pivot = new Pivot { X = 160, Y = 300, NormalizedX = 0.5f, NormalizedY = 300 / 320f };
            }, shadowRecipe: shadowRecipe, hueShift: prop.HueShift != 0f ? prop.HueShift : _r.HueShiftDegrees);
    }

    // -- tiles -------------------------------------------------------------------

    private void BakeTile(TileBake tile)
    {
        List<Tri> tris;
        if (!string.IsNullOrEmpty(tile.Model))
        {
            var model = GetModel(tile.Model);
            tris = model.CollectTriangles();
            if (tile.Scale != 1f)
            {
                var m = Matrix4x4.CreateScale(tile.Scale);
                for (int i = 0; i < tris.Count; i++) tris[i] = tris[i].AsTransformed(m);
            }
            if (tile.YawDegrees != 0f)
            {
                var m = Matrix4x4.CreateRotationY(tile.YawDegrees * MathF.PI / 180f);
                for (int i = 0; i < tris.Count; i++) tris[i] = tris[i].AsTransformed(m);
            }
        }
        else
        {
            tris = ObjLoader.Load(FullPath(tile.Obj), _r.PacksRoot);
            if (tile.ScaleY != 1f && tile.ScaleY > 0f)
            {
                var sy = Matrix4x4.CreateScale(1f, tile.ScaleY, 1f);
                for (int i = 0; i < tris.Count; i++) tris[i] = tris[i].AsTransformed(sy);
            }
        }
        if (tris.Count == 0) throw new Exception($"tile '{tile.Name}' produced no triangles");

        var pitch = tile.PitchDegrees != 0f ? tile.PitchDegrees : _r.PitchDegrees;
        var cam = Camera.Create(pitch, _r.CameraYawDegrees, Vector3.Zero, 2f, 2f, LightVec());

        // square-cell tiles frame a cellSize x cellSize cell; the legacy path keeps 128x96
        var cellW = tile.CellSize > 0 ? tile.CellSize : 128;
        var cellH = tile.CellSize > 0 ? tile.CellSize : 96;

        // measure projected ground-plane width -> scale so the diamond is exactly cellW px wide
        var (minV, maxV) = MeasureViewBounds(tris, cam);
        float projW = maxV.X - minV.X;
        if (projW < 1e-4f) throw new Exception($"tile '{tile.Name}' has no horizontal extent");
        float pxPerU = cellW / projW;
        float halfW = cellW / (2f * pxPerU);
        float halfH = cellH / (2f * pxPerU);
        cam.HalfWidth = halfW;
        cam.HalfHeight = halfH;

        var noShadow = new Recipe
        {
            PacksRoot = _r.PacksRoot, Ambient = _r.Ambient, Diffuse = _r.Diffuse,
            LightR = _r.LightR, LightG = _r.LightG, LightB = _r.LightB, ShadowAlpha = 0f,
        };

        var hue = tile.HueShift != 0f ? tile.HueShift : _r.HueShiftDegrees;
        var source = !string.IsNullOrEmpty(tile.Model) ? tile.Model : tile.Obj;

        // center content in the cell (pxPerU chosen so the diamond is exactly cellW px wide)
        BakeSprite(tris, cam, cellW, cellH, cellW / 2f, cellH / 2f, pxPerU,
            Path.Combine("tiles", $"{tile.Name}.png"),
            entry =>
            {
                entry.Kind = "tile"; entry.Unit = tile.Name;
                entry.Source = new SourceRef { Model = source, Pack = PackOf(source) };
                entry.Derivation = hue != 0f ? $"hue shift {hue}°" : null;
                entry.Pivot = new Pivot { X = cellW / 2, Y = cellH / 2, NormalizedX = 0.5f, NormalizedY = 0.5f };
            }, shadowRecipe: noShadow, centerContent: true, drawShadow: false, hueShift: hue);
    }

    // -- portraits -----------------------------------------------------------------

    private void BakePortrait(PortraitBake p)
    {
        var model = GetModel(p.Model);
        var animModel = string.IsNullOrEmpty(p.AnimationModel) ? model : GetModel(p.AnimationModel);
        var anim = animModel.Root.LogicalAnimations.FirstOrDefault(
            a => string.Equals(a.Name, p.IdleClip, StringComparison.OrdinalIgnoreCase))
            ?? animModel.Root.LogicalAnimations.FirstOrDefault();
        if (anim == null) throw new Exception($"no animation clip for portrait '{p.Name}'");

        var world = model.BuildPosedWorld(animModel, anim, Math.Min(p.IdleTime, anim.Duration), null, null);
        var tris = model.CollectTriangles(world);

        // anchor on the actual rendered content top (the pose scales the rig, so
        // node/bone heights are not reliable); x/z from the top-region centroid
        var ys = new List<float>(tris.Count * 3);
        foreach (var t in tris) { ys.Add(t.A.Y); ys.Add(t.B.Y); ys.Add(t.C.Y); }
        ys.Sort();
        ys.Reverse();
        float topY = ys[0];
        float sx = 0, sz = 0; int sn = 0;
        foreach (var t in tris)
        {
            foreach (var pt in new[] { t.A, t.B, t.C })
            {
                if (pt.Y > topY - 0.5f) { sx += pt.X; sz += pt.Z; sn++; }
            }
        }
        if (sn > 0) { sx /= sn; sz /= sn; }
        var headPos = new Vector3(sx, topY - p.HeadCenterBelowTop, sz);

        if (Environment.GetEnvironmentVariable("BAKEKIT_DEBUG") == "1")
        {
            Console.WriteLine($"  [dbg] portrait '{p.Name}': headTarget={headPos} topY={topY:F2}");
        }

        float pxPerU = 96f / (2f * p.HeadHalfHeight);
        var cam = Camera.Create(0f, 0f, headPos, 48f / pxPerU, 48f / pxPerU, LightVec());

        BakeSprite(tris, cam, 96, 96, 48, 48, pxPerU,
            Path.Combine("portraits", $"{p.Name}.png"),
            entry =>
            {
                entry.Kind = "portrait"; entry.Unit = p.Name;
                entry.Source = new SourceRef { Model = p.Model, Pack = PackOf(p.Model), Clip = anim.Name };
                entry.Derivation = "front-facing (yaw 0, pitch 0) head crop";
                entry.Pivot = new Pivot { X = 48, Y = 48, NormalizedX = 0.5f, NormalizedY = 0.5f };
            }, drawShadow: false, anchorWorldOrigin: false);
    }

    // -- shared sprite path ------------------------------------------------------

    private void BakeSprite(List<Tri> tris, Camera camBase, int w, int h, float originX, float originY, float pxPerU,
        string relPath, Action<ManifestEntry> describe,
        Recipe? shadowRecipe = null, bool centerContent = false, bool drawShadow = true, bool anchorWorldOrigin = true,
        float hueShift = 0f)
    {
        camBase.HalfWidth = w * 0.5f / pxPerU;
        camBase.HalfHeight = h * 0.5f / pxPerU;

        // shift so the requested world origin lands on the requested screen point
        float offX = 0, offY = 0;
        if (anchorWorldOrigin)
        {
            var originView = Vector3.Transform(Vector3.Zero, camBase.View);
            offX = originX - (w * 0.5f + originView.X * pxPerU);
            offY = originY - (h * 0.5f - originView.Y * pxPerU);
        }
        if (centerContent)
        {
            var (minV, maxV) = MeasureViewBounds(tris, camBase);
            var cx = (minV.X + maxV.X) / 2f;
            var cy = (minV.Y + maxV.Y) / 2f;
            offX += -cx * pxPerU;
            offY += cy * pxPerU;
        }
        camBase.OffsetX = offX;
        camBase.OffsetY = offY;

        int sw = w * _ss, sh = h * _ss;
        var rt = RenderTarget.Create(sw, sh);
        rt.Clear();

        float shadowClamp = _r.ShadowMaxDistance;
        if (drawShadow)
        {
            Rasterizer.Render(rt, camBase, tris, shadowRecipe ?? _r, shadowPass: true, ss: _ss, shadowLengthClamp: shadowClamp);
        }
        Rasterizer.Render(rt, camBase, tris, _r, shadowPass: false, ss: _ss, shadowLengthClamp: shadowClamp);

        var img = Post.Downscale(rt, _ss);
        Post.HueShift(img, hueShift);
        Post.Outline(img, _r.OutlineColor, _r.OutlineWidth);
        Post.Posterize(img, _r.PosterizeLevels);
        Post.Quantize(img, _r.PaletteColors);

        bool fixedCell = relPath.Contains("__") || relPath.Contains("tiles") || relPath.Contains("portraits");
        string finalPath = Path.Combine(_r.OutputDir, relPath);
        int pivotX, pivotY;
        if (!fixedCell)
        {
            var (trimmed, dx, dy) = Post.Trim(img, 2);
            pivotX = (int)originX - dx;
            pivotY = (int)originY - dy;
            img.Dispose();
            img = trimmed;
        }
        else
        {
            pivotX = (int)originX;
            pivotY = (int)originY;
        }
        img.SaveAsPng(finalPath);

        var entry = new ManifestEntry
        {
            Name = Path.GetFileNameWithoutExtension(relPath),
            File = relPath.Replace('\\', '/'),
            Width = img.Width, Height = img.Height,
            PixelsPerUnit = MathF.Round(pxPerU * 100) / 100,
            Camera = new CameraInfo { PitchDegrees = _r.PitchDegrees, YawDegrees = _r.CameraYawDegrees, Orthographic = true },
            LitFromViewSpace = new[] { _r.LightView[0], _r.LightView[1], _r.LightView[2] },
        };
        describe(entry);
        entry.Pivot.X = pivotX;
        entry.Pivot.Y = pivotY;
        _manifest.Add(entry);
    }

    // -- helpers -----------------------------------------------------------------

    private static (Vector3 min, Vector3 max) MeasureViewBounds(List<Tri> tris, Camera cam)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var t in tris)
        {
            foreach (var p in new[] { t.A, t.B, t.C })
            {
                var v = Vector3.Transform(p, cam.View);
                min = Vector3.Min(min, v); max = Vector3.Max(max, v);
            }
        }
        return (min, max);
    }

    private static Matrix4x4 AttachMatrix(WeaponAttach w)
    {
        var m = Matrix4x4.Identity;
        if (w.RotationDegrees is { Length: 3 } rot)
        {
            m *= Matrix4x4.CreateRotationX(rot[0] * MathF.PI / 180f);
            m *= Matrix4x4.CreateRotationY(rot[1] * MathF.PI / 180f);
            m *= Matrix4x4.CreateRotationZ(rot[2] * MathF.PI / 180f);
        }
        if (w.Offset is { Length: 3 } off) m *= Matrix4x4.CreateTranslation(off[0], off[1], off[2]);
        return m;
    }

    private static string FrameId(string prefix, int index) => prefix + "_" + (char)('a' + index);

    private static Node? FindNode(ModelRoot root, string name)
        => root.LogicalNodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));

    private ModelSource GetModel(string relPath)
    {
        if (_models.TryGetValue(relPath, out var m)) return m;
        var src = ModelSource.Load(FullPath(relPath));
        _models[relPath] = src;
        return src;
    }

    private string FullPath(string relPath) => Path.Combine(_r.PacksRoot, relPath.Replace('/', Path.DirectorySeparatorChar));

    private string PackOf(string relPath)
    {
        var seg = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (seg.Length > 1 && string.Equals(seg[0], "extracted", StringComparison.OrdinalIgnoreCase)) return seg[1];
        return seg.Length > 0 ? seg[0] : "";
    }

    // -- output -------------------------------------------------------------------

    private void WriteManifest(string recipePath)
    {
        var manifest = new Manifest
        {
            RecipeFile = Path.GetFileName(recipePath),
            Recipe = _r.ToJson(),
            Sprites = _manifest,
        };
        File.WriteAllText(Path.Combine(_r.OutputDir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOpts));
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Contact sheet: one row per unit (8 directions, idle_a frame), then props/tiles/portraits.</summary>
    private void WritePreview()
    {
        int cellW = 128, cellH = 176;
        var unitEntries = _manifest.Where(e => e.Kind == "unit" && e.Frame == "idle_a").ToList();
        var rows = unitEntries.Select(e => e.Unit).Distinct().Count() + 4;
        var img = new GameImage(cellW * 8, cellH * rows, new Rgba32(56, 52, 66, 255));

        int y = 0;
        foreach (var u in unitEntries.GroupBy(e => e.Unit))
        {
            foreach (var e in u)
            {
                var path = Path.Combine(_r.OutputDir, e.File.Replace('/', Path.DirectorySeparatorChar));
                using var sprite = GameImage.Load<Rgba32>(path);
                img.Mutate(ctx => ctx.DrawImage(sprite, new Point(e.DirectionIndex * cellW, y), 1f));
            }
            y += cellH;
        }

        // props/tiles/portraits block
        int cursorX = 0, cursorY = y, rowMaxH = 0;
        foreach (var e in _manifest.Where(x => x.Kind != "unit"))
        {
            var path = Path.Combine(_r.OutputDir, e.File.Replace('/', Path.DirectorySeparatorChar));
            using var sprite = GameImage.Load<Rgba32>(path);
            if (cursorX + sprite.Width > img.Width)
            {
                cursorX = 0; cursorY += rowMaxH + 4; rowMaxH = 0;
            }
            img.Mutate(ctx => ctx.DrawImage(sprite, new Point(cursorX, cursorY), 1f));
            cursorX += sprite.Width + 4;
            rowMaxH = Math.Max(rowMaxH, sprite.Height);
        }

        var previewFile = string.IsNullOrWhiteSpace(_r.PreviewPath)
            ? @"D:\Temp\opencode\plan34-prototypes\renderpipeline\bake-preview.png"
            : _r.PreviewPath;
        var previewDir = Path.GetDirectoryName(Path.GetFullPath(previewFile))!;
        Directory.CreateDirectory(previewDir);
        img.SaveAsPng(previewFile);
        img.Dispose();
    }
}

// ---------------------------------------------------------------------------
// Manifest types
// ---------------------------------------------------------------------------

public sealed class Manifest
{
    [JsonPropertyName("recipeFile")] public string RecipeFile { get; set; } = "";
    [JsonPropertyName("recipe")] public string Recipe { get; set; } = "";
    [JsonPropertyName("sprites")] public List<ManifestEntry> Sprites { get; set; } = new();
}

public sealed class ManifestEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = ""; // unit|tile|prop|portrait
    [JsonPropertyName("unit")] public string Unit { get; set; } = "";
    [JsonPropertyName("frame")] public string Frame { get; set; } = "";
    [JsonPropertyName("direction")] public string Direction { get; set; } = "";
    [JsonPropertyName("directionIndex")] public int DirectionIndex { get; set; }
    [JsonPropertyName("width")] public int Width { get; set; }
    [JsonPropertyName("height")] public int Height { get; set; }
    [JsonPropertyName("pixelsPerUnit")] public float PixelsPerUnit { get; set; }
    [JsonPropertyName("camera")] public CameraInfo Camera { get; set; } = new();
    [JsonPropertyName("litFromViewSpace")] public float[] LitFromViewSpace { get; set; } = Array.Empty<float>();
    [JsonPropertyName("pivot")] public Pivot Pivot { get; set; } = new();
    [JsonPropertyName("source")] public SourceRef Source { get; set; } = new();
    [JsonPropertyName("derivation")] public string? Derivation { get; set; }
}

public sealed class CameraInfo
{
    [JsonPropertyName("pitchDegrees")] public float PitchDegrees { get; set; }
    [JsonPropertyName("yawDegrees")] public float YawDegrees { get; set; }
    [JsonPropertyName("orthographic")] public bool Orthographic { get; set; }
}

public sealed record Pivot
{
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("normalizedX")] public float NormalizedX { get; set; }
    [JsonPropertyName("normalizedY")] public float NormalizedY { get; set; }
}

public sealed class SourceRef
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("pack")] public string Pack { get; set; } = "";
    [JsonPropertyName("clip")] public string? Clip { get; set; }
}

public sealed class BakeProvenance
{
    [JsonPropertyName("packsRoot")] public string packsRoot { get; set; } = "";
    [JsonPropertyName("recipe")] public string recipe { get; set; } = "";
    [JsonPropertyName("sprites")] public List<ManifestEntry> sprites { get; set; } = new();
}
