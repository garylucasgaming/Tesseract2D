# BakeKit — T2D offline pre-render pipeline

Console tool that bakes 3D source models (KayKit GLB/GLTF/OBJ) into 2D sprite PNGs +
a JSON manifest. Part of plan doc 34 §6 Phase 2 ("shared offline render pipeline").
**Offline tooling only** — nothing in `Engine/` or the editor references this project;
the engine only ever sees the baked PNGs (no 3D runtime dependency).

## Tech stack

- .NET 8 console app, no GPU/native dependencies (deterministic software rasterizer).
- `SharpGLTF` (Schema2 + Toolkit) for GLB/GLTF loading, skeletal animation sampling
  and CPU skinning (`SkinnedTransform`).
- `SixLabors.ImageSharp` for texture decode, supersample downscale, outline,
  posterize + Wu palette quantization, trimming and the contact-sheet preview.

## Commands

```powershell
dotnet run --project tools/render/BakeKit -- probe <files...>   # inspect GLB structure
dotnet run --project tools/render/BakeKit -- bake <recipe.json> # bake a recipe
```

## Recipe

`recipes/isotactics-pilot.json` is the IsoTactics pilot. The shared recipe contract
(defined by defaults in `Recipe.cs`, overridable per recipe file):

- Fixed orthographic camera: pitch 30° (2:1 iso diamond), yaw 45°; the model is
  rotated per direction instead of the camera, so lighting/shadow/anchor are
  identical across all 8 direction frames.
- Camera-relative directional light (ambient 0.62, diffuse 0.55, warm tint),
  ground-projected drop shadow (alpha 0.30).
- 2× supersampling with box-filter downscale.
- Feet/ground origin anchored bottom-center in the sprite cell; pivot recorded in
  the manifest (normalized + pixel).
- Subtle dark outline (1px `#241d2b` ring outside the silhouette).
- Palette quantization: RGB posterize to 6 levels/channel, then Wu quantize ≤48 colors.
- 8 directional frames (`s sw w nw n ne e se`, 45° steps) for units, with idle and
  attack frame sets.

## IsoTactics pilot

- Units: KayKit Adventurers/Skeletons character GLBs posed by the shared
  `Rig_Medium` `Idle_A` clip (from the Skeletons pack's `Rig_Medium_General.glb`);
  weapons attached to the `handslot.*` bones; attack frames are a procedural arm
  swing composited on the idle pose (the free packs ship no `Attack` clip for
  Rig_Medium).
- Props/buildings: Medieval Builder object GLBs.
- Tiles: Medieval Builder square-tile OBJs (flat Kd colors), auto-scaled to a
  128px-wide diamond, height squashed to thin slabs.
- Portraits: front-facing head crop anchored on the actual rendered head geometry.

Output: `units|props|tiles|portraits/*.png` + `manifest.json` + `bake-provenance.json`
under the recipe's `outputDir`. The proof set is staged additively at
`Templates/IsoTactics/Content/Assets/ArtProof/` with licenses in
`ArtProof/LICENSES.md`. Full pipeline notes: plan34 prototype folder `PIPELINE.md`.
