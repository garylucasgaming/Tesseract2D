using System.Text.Json;
using System.Text.Json.Serialization;
using System.Numerics;

namespace T2D.Tools.BakeKit;

/// <summary>
/// Standardized pre-render recipe (plan 34 §6 Phase 2). The defaults here are the
/// shared contract: every template bakes with the same camera, lighting, anchor,
/// outline, palette and directional frame rules; per-asset fields only override
/// framing (what is in frame), never the recipe.
/// </summary>
public sealed class Recipe
{
    // ---- paths -------------------------------------------------------------
    [JsonPropertyName("packsRoot")] public string PacksRoot { get; set; } = @"D:\Temp\opencode\plan34-packs";
    [JsonPropertyName("outputDir")] public string OutputDir { get; set; } = @"D:\Temp\opencode\plan34-packs\baked\isotactics";

    // ---- camera (fixed orthographic, isometric-style) ----------------------
    /// <summary>Ground-plane tilt: 30° gives the classic 2:1 isometric diamond.</summary>
    [JsonPropertyName("pitchDegrees")] public float PitchDegrees { get; set; } = 30f;
    /// <summary>Camera azimuth. The character/prop is rotated instead of the camera,
    /// so screen-space lighting, shadow and anchor stay identical across frames.</summary>
    [JsonPropertyName("cameraYawDegrees")] public float CameraYawDegrees { get; set; } = 45f;
    /// <summary>Supersampling factor (AA): render at N×, box-filter down.</summary>
    [JsonPropertyName("supersample")] public int SuperSample { get; set; } = 2;

    // ---- lighting (fixed relative to the camera => consistent shadows) -----
    /// <summary>View-space direction pointing FROM the scene TOWARDS the light.</summary>
    [JsonPropertyName("lightViewSpace")] public float[] LightView { get; set; } = { -0.45f, 0.62f, 0.40f };
    [JsonPropertyName("ambient")] public float Ambient { get; set; } = 0.62f;
    [JsonPropertyName("diffuse")] public float Diffuse { get; set; } = 0.55f;
    [JsonPropertyName("lightColorR")] public float LightR { get; set; } = 1.00f;
    [JsonPropertyName("lightColorG")] public float LightG { get; set; } = 0.97f;
    [JsonPropertyName("lightColorB")] public float LightB { get; set; } = 0.90f;
    /// <summary>Drop shadow strength on the ground plane (0..1).</summary>
    [JsonPropertyName("shadowAlpha")] public float ShadowAlpha { get; set; } = 0.30f;
    /// <summary>Maximum ground-projected shadow length in world units.</summary>
    [JsonPropertyName("shadowMaxDistance")] public float ShadowMaxDistance { get; set; } = 1.6f;

    // ---- post processing ----------------------------------------------------
    /// <summary>Posterize levels per RGB channel (palette quantization).</summary>
    [JsonPropertyName("posterizeLevels")] public int PosterizeLevels { get; set; } = 6;
    /// <summary>Final palette size (Wu quantizer). 0 disables.</summary>
    [JsonPropertyName("paletteColors")] public int PaletteColors { get; set; } = 48;
    [JsonPropertyName("outlineColor")] public string OutlineColor { get; set; } = "#241d2b";
    [JsonPropertyName("outlineWidth")] public int OutlineWidth { get; set; } = 1;
    /// <summary>Optional hue rotation (degrees) applied to every sprite before the
    /// outline. 0 disables. Per-unit/per-prop values override this; used for faction
    /// recolor proofs (KayKit gradient-atlas characters re-map cleanly by hue).</summary>
    [JsonPropertyName("hueShiftDegrees")] public float HueShiftDegrees { get; set; } = 0f;
    /// <summary>Where to write the contact-sheet preview. Empty keeps the legacy
    /// shared path (D:\Temp\opencode\plan34-prototypes\renderpipeline\bake-preview.png).</summary>
    [JsonPropertyName("previewPath")] public string PreviewPath { get; set; } = "";

    // ---- sprites ------------------------------------------------------------
    [JsonPropertyName("directions")] public string[] Directions { get; set; } =
        { "s", "sw", "w", "nw", "n", "ne", "e", "se" };
    /// <summary>Extra yaw (degrees) added to the first direction so the model's
    /// native "front" faces the camera-south.</summary>
    [JsonPropertyName("directionYawOffsetDegrees")] public float DirectionYawOffset { get; set; } = 0f;

    [JsonPropertyName("units")] public List<UnitBake>? Units { get; set; }
    [JsonPropertyName("props")] public List<PropBake>? Props { get; set; }
    [JsonPropertyName("tiles")] public List<TileBake>? Tiles { get; set; }
    [JsonPropertyName("portraits")] public List<PortraitBake>? Portraits { get; set; }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Recipe Load(string path)
    {
        var json = File.ReadAllText(path);
        var recipe = JsonSerializer.Deserialize<Recipe>(json, JsonOpts) ?? new Recipe();
        recipe.LightView = Normalize(recipe.LightView);
        return recipe;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    private static float[] Normalize(float[] v)
    {
        var x = v[0]; var y = v[1]; var z = v[2];
        var l = MathF.Sqrt(x * x + y * y + z * z);
        if (l < 1e-6f) return new[] { 0f, 1f, 0f };
        return new[] { x / l, y / l, z / l };
    }
}

/// <summary>A unit baked in 8 directions with idle/attack frames.</summary>
public sealed class UnitBake
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>Character model (skinned GLB) relative to PacksRoot.</summary>
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    /// <summary>GLB file containing Rig animations to apply (by node names).</summary>
    [JsonPropertyName("animationModel")] public string AnimationModel { get; set; } = "";
    /// <summary>Optional second animation GLB that carries the attack clip
    /// (e.g. the KayKit Character Animations CombatMelee/CombatRanged/Tools rigs).</summary>
    [JsonPropertyName("attackAnimationModel")] public string AttackAnimationModel { get; set; } = "";
    [JsonPropertyName("idleClip")] public string IdleClip { get; set; } = "Idle_A";
    /// <summary>Idle sample times (seconds) -> frame ids "idle_a", "idle_b", ...</summary>
    [JsonPropertyName("idleTimes")] public float[] IdleTimes { get; set; } = { 0.25f, 0.85f };
    /// <summary>Procedural weapon swing applied on top of the idle pose
    /// (rotation axis in the arm bone's local space, degrees per frame phase).</summary>
    [JsonPropertyName("attackArm")] public string AttackArm { get; set; } = "upperarm.r";
    /// <summary>Optional real attack clip (sampled from animationModel) — e.g. the
    /// KayKit Character Animations pack's `Melee_1H_Attack_Slice_Diagonal`. When set,
    /// attack frames are sampled at attackTimes from this clip instead of the
    /// procedural arm swing.</summary>
    [JsonPropertyName("attackClip")] public string AttackClip { get; set; } = "";
    /// <summary>Attack sample times (seconds) -> frame ids "attack_a", "attack_b", ...</summary>
    [JsonPropertyName("attackTimes")] public float[] AttackTimes { get; set; } = { 0.25f, 0.5f, 0.8f };
    /// <summary>Optional per-unit hue rotation (degrees); overrides the recipe value.
    /// Used for faction recolor samples.</summary>
    [JsonPropertyName("hueShiftDegrees")] public float HueShift { get; set; } = 0f;
    [JsonPropertyName("attackAxis")] public float[] AttackAxis { get; set; } = { 1, 0, 0 };
    /// <summary>Attack swing phases: (windup, strike, recover) in degrees.</summary>
    [JsonPropertyName("attackPhasesDegrees")] public float[] AttackPhases { get; set; } = { 70, -55, 15 };
    /// <summary>Body height (world units) used to frame the cell.</summary>
    [JsonPropertyName("bodyHeight")] public float BodyHeight { get; set; } = 1.8f;

    [JsonPropertyName("weapons")] public List<WeaponAttach>? Weapons { get; set; }
}

public sealed class WeaponAttach
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("slotNode")] public string SlotNode { get; set; } = "handslot.r";
    [JsonPropertyName("rotationDegrees")] public float[] RotationDegrees { get; set; } = Array.Empty<float>();
    [JsonPropertyName("offset")] public float[] Offset { get; set; } = Array.Empty<float>();
}

public sealed class PropBake
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    /// <summary>Optional scale (tile models are 1x1; props often 2x2-based).</summary>
    [JsonPropertyName("scale")] public float Scale { get; set; } = 1f;
    /// <summary>Optional yaw so the prop reads consistently with tiles.</summary>
    [JsonPropertyName("yawDegrees")] public float YawDegrees { get; set; } = 0f;
    /// <summary>Optional X-axis rotation (degrees), applied after the yaw. Used to
    /// stand horizontal plane models (floor tiles) up face-on to the camera.</summary>
    [JsonPropertyName("pitchDegrees")] public float PitchDegrees { get; set; } = 0f;
    /// <summary>Optional per-prop hue rotation (degrees); overrides the recipe value.
    /// Used for resource-node recolor proofs (e.g. gold nuggets -> cyan crystal).</summary>
    [JsonPropertyName("hueShiftDegrees")] public float HueShift { get; set; } = 0f;
    /// <summary>Optional per-prop drop-shadow strength (0..1); -1 keeps the recipe
    /// value. Small node props (bushes, ore nuggets) read cleaner with 0 — the
    /// shared 0.9u shadow overwhelms them at sprite-cell size.</summary>
    [JsonPropertyName("shadowAlpha")] public float ShadowAlpha { get; set; } = -1f;
}

public sealed class TileBake
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>OBJ + MTL square tile (flat-colored) relative to PacksRoot.</summary>
    [JsonPropertyName("obj")] public string Obj { get; set; } = "";
    /// <summary>Squash the tile height (side walls) so thin slabs fit the cell.</summary>
    [JsonPropertyName("scaleY")] public float ScaleY { get; set; } = 0.4f;
    /// <summary>Optional GLB/GLTF tile source; when set it replaces <see cref="Obj"/>
    /// (model tiles are framed by their projected bounds like props).</summary>
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    /// <summary>Optional per-tile camera pitch override (degrees); 0 uses the recipe
    /// pitch. A near-plan pitch (~89°) projects the ground square as a full-cell
    /// 1:1 diamond for engines that draw square isometric cells.</summary>
    [JsonPropertyName("pitchDegrees")] public float PitchDegrees { get; set; } = 0f;
    /// <summary>Optional yaw so a model tile reads consistently (degrees).</summary>
    [JsonPropertyName("yawDegrees")] public float YawDegrees { get; set; } = 0f;
    /// <summary>Optional uniform model scale (model tiles only).</summary>
    [JsonPropertyName("scale")] public float Scale { get; set; } = 1f;
    /// <summary>Target cell width in px; 0 keeps the legacy 128x96 diamond frame.
    /// Square cells pass the same value for width and height (e.g. 96).</summary>
    [JsonPropertyName("cellSize")] public int CellSize { get; set; } = 0;
    /// <summary>Optional per-tile hue rotation (degrees); overrides the recipe value.</summary>
    [JsonPropertyName("hueShiftDegrees")] public float HueShift { get; set; } = 0f;
}

public sealed class PortraitBake
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("animationModel")] public string AnimationModel { get; set; } = "";
    [JsonPropertyName("idleClip")] public string IdleClip { get; set; } = "Idle_A";
    [JsonPropertyName("idleTime")] public float IdleTime { get; set; } = 0.25f;
    /// <summary>World half-height of the head crop.</summary>
    [JsonPropertyName("headHalfHeight")] public float HeadHalfHeight { get; set; } = 0.42f;
    /// <summary>Crop center distance below the content top (world units). The head
    /// span (chin..helmet top) varies per headgear; ~0.5 fits Rig_Medium heads.</summary>
    [JsonPropertyName("headCenterBelowTop")] public float HeadCenterBelowTop { get; set; } = 0.5f;
}
