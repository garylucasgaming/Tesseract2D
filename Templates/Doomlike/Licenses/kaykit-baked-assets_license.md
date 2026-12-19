# Licenses and provenance — Doomlike KayKit baked assets (plan 34 §3.3 Phase 3)

Covers the migrated Doomlike template art re-authored on 2026-12-17 from the
offline BakeKit pre-render bake: the raycast wall atlas `Content/Assets/Textures/doom_walls.png`
and the enemy-billboard slices (indices 0-2) of `Content/Assets/Textures/doom_sprites.png`.

All source packs are **CC0 / Public Domain** — no attribution required, but recorded
here per plan 34 §6 Phase 4. Source archives were verified at staging time in
`D:\Temp\opencode\plan34-packs\PROVENANCE.md` (page-quoted license statements).

## Derived atlas checksums

| File | sha256 |
|---|---|
| `Content/Assets/Textures/doom_walls.png` (256x64) | `BCE94F8EA0A424AA321D90AF3A16AE8E5757B93DCE3AE21F4F10632176681C4D` |
| `Content/Assets/Textures/doom_sprites.png` (512x64, slices 0-2 replaced; 3-7 unchanged from the prior template-authored sheet) | `03F33F34BB43C1B9B2761B39EEBBD23C82D6CE2D0CD4ADA791E8463BB7976DCD` |

## 1. KayKit Dungeon Pack 1.1 (FREE) — wall textures

- Official URL: https://kaylousberg.itch.io/kaykit-dungeon-pack (also https://kaylousberg.com/game-assets/dungeon-pack)
- License: CC0 ("Free for personal and commercial use, no attribution required. (CC0 Licensed)"; embedded `License.txt` = Creative Commons Zero)
- Retrieval date: 2026-12-17 (staged archive, "Free 1.1")
- Archive: `kaykit-dungeon\file-1-18356749.zip` — 32,868,755 B — sha256 `6acb859d1aefae074f937d1e6f13656a7312b2bdb6d9f1232ebdade8d93d6a1c`
- Files used (relative to `KayKit_Dungeon_Pack_1.1_FREE/Assets/gltf/`):
  - `wall.gltf` → baked `wall_plain` → atlas cell 1 (grid value 1, "Brick")
  - `wall_cracked.gltf` → baked `wall_cracked` → atlas cell 2 (grid value 2, "Stone")
  - `wall_gated.gltf` → baked `wall_gated` → atlas cell 3 (grid value 3, "Metal")
  - `wall_broken.gltf` → baked `wall_broken` → atlas cell 0 (spare cell, unpainted by Level1Map)
  - (+ `.bin` companions; baked `wall_doorway`, `wall_window_closed`, `wall_arched`, floor
    samples and dungeon props were staged but are not referenced by Level1Map — kept in the
    bake output only)

## 2. KayKit Skeletons 1.1 (FREE) — enemy billboards

- Official URL: https://kaylousberg.com/game-assets/characters-skeletons (https://kaylousberg.itch.io/kaykit-skeletons)
- License: CC0 (embedded `License.txt` = Creative Commons Zero)
- Retrieval date: 2026-12-17 (staged archive, "Free 1.1")
- Archive: `kaykit-skeletons\file-1-15363145.zip` — 8,177,445 B — sha256 `21fbad59ee6cc1d7bed12d0e425acab8ebe564b8620bbc1d017aedb29dd8a3d2`
- Files used: `characters/gltf/Skeleton_Minion.glb` → `doom_sprites.png` slice 0 `imp`
  (Level1 Imp1-3, Chaser melee); `Skeleton_Mage.glb` → slice 1 `cultist` (Cultist1-2,
  Ranged casters); `Skeleton_Warrior.glb` → slice 2 `brute` (Brute1, Tank);
  `assets/gltf/Skeleton_Blade.gltf`, `Skeleton_Staff.gltf` (+ `.bin`) as weapon attachments.

## 3. KayKit Adventurers 2.0 (FREE) — unused in the migrated set

- Official URL: https://kaylousberg.com/game-assets/characters-adventurers (downloads at https://kaylousberg.itch.io/kaykit-adventurers)
- License: CC0 (embedded `License.txt` = Creative Commons Zero)
- Retrieval date: 2026-12-17 (staged archive, "Free 2.0")
- Archive: `kaykit-adventurers\file-1-15363167.zip` — 13,024,345 B — sha256 `abe48f4763fba0896bab486ee9e6d08ca6b5b3884b9601f235c8847ae94dc479`
- The Rogue_Hooded/dagger cultist bake was not mapped into a template slice (the Ranged
  caster kind uses the Skeleton_Mage bake; gameplay kinds are pinned). Weapon-viewmodel
  candidates (`sword_1handed`, `crossbow_2handed`) stay unwired — plan §3.3 keeps the
  template's custom blaster for the first pass. No files from this pack ship in the
  template.

## 4. KayKit Character Animations 1.1 (FREE) — pose source for the billboards

- Official URL: https://kaylousberg.com/game-assets/character-animations (https://kaylousberg.itch.io/kaykit-character-animations)
- License: CC0 (embedded `License.txt` = Creative Commons Zero)
- Retrieval date: 2026-12-17 (staged archive, "Free 1.1")
- Archive: `kaykit-character-animations\file-1-15799903.zip` — 14,858,957 B — sha256 `65882f31f905ad2e953819648a59287cdeab8f623908d5ef701971d3758be20f`
- Files used (Rig_Medium rigs): `Rig_Medium_General.glb` (Idle_A pose sampled for every
  billboard), `Rig_Medium_CombatMelee.glb` / `Rig_Medium_CombatRanged.glb` (attack poses —
  not shipped: the template's static slice art samples the idle pose only)

## Derivation (BakeKit)

The listed 3D source models were rendered offline to 2D PNG sprites by
`tools/render/BakeKit` (recipe `tools/render/BakeKit/recipes/doomlike.json`): fixed
orthographic **face-on camera (pitch 0°, yaw 0°)**, no ground shadow, camera-relative
directional light + ambient, 2× supersampled software rasterization, 1px dark outline
(`#141019`), **RGB posterize (5 levels) and Wu palette quantization (≤24 colors)**.

Migration pass (2026-12-17, per-sprite mapping in `kaykit-baked-assets_manifest.json`):

- `doom_walls.png` — each 260x260 face-on wall render cropped to the 244x176 wall-face
  region (drops the model's ground-skirt/ceiling bands) and box-filtered to the existing
  64x64 atlas cells. Atlas geometry, grid-value → cell mapping (identity), cell size 64,
  and 4-cell row layout are unchanged from the prior template-authored atlas.
- `doom_sprites.png` — for each of slices 0-2 the s-facing `idle_a` bake frame (128x176)
  is alpha-trimmed, box-filtered to fit the 64px cell height, and anchored bottom-center,
  preserving the sheet's feet-at-bottom pivot semantics. Slices 3-7 (medkit, ammo,
  exit_switch, fireball, player_shot) are byte-identical to the prior sheet.

No source textures or meshes are redistributed; only the derived 2D renders. The bake
tooling and recipe in `tools/render/BakeKit` are repository code (template-authored,
not derived from the packs).
