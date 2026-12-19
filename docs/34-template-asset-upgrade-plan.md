# 34 — Template Asset Upgrade Plan

**Status:** Plan only — no code, scenes, or assets have been changed.
**Created:** 2026-12-16
**Scope:** Upgrade visual/audio asset direction for all shipped game templates while preserving gameplay geometry and Tesseract2D's 2D/DesktopGL scope. This is the asset half of the broader professionalization work; non-asset engineering fixes are tracked in [35-template-professionalization-plan.md](35-template-professionalization-plan.md).
**License policy:** **Free CC0 only.** Attractive packs with CC BY, CC BY-SA, GPL, royalty-free restrictions, no-redistribution terms, or ambiguous provenance are excluded.

This document records the researched direction and implementation strategy. It does **not** authorize asset replacement on its own. Each selected pack must be re-verified and visually prototyped before migration.

## 1. Goals

1. Replace the simplest Kenney-derived art with more distinctive, cohesive CC0 alternatives.
2. Avoid mixing incompatible art families purely because individual assets look impressive.
3. Keep every template self-contained and legally redistributable.
4. Preserve gameplay collision, navigation, animation timing, and project structure.
5. Use a single offline pre-render pipeline where it provides a real quality advantage, especially for RTS, isometric, Doom-like, and card illustration work.
6. Keep no runtime 3D dependency; pre-rendering produces normal 2D sprites and textures.

## 2. Constraints

- **2D only.** No new 3D runtime, networking, or cross-platform work.
- **DesktopGL scope.** Pack sizing must respect existing manifest target resolution and engine content pipeline.
- **Free CC0.** Paid CC0 packs may be good candidates, but the user-selected policy excludes paid downloads.
- **No placeholder-looking assets.** Higher resolution is not enough; the set must feel authored and coherent.
- **No gameplay rewrite as part of asset migration.** Sprite pivots and tile metadata may change, but physics and grid behavior should not be re-tuned to fit the new art.
- **No bundled OFL fonts under this plan.** Fonts supplied inside UI kits must be either already CC0 or replaced with template-owned CC0 fonts.
- **No direct bulk import.** Every pack goes through visual proof, atlas remapping, provenance recording, and content-build verification.

## 3. Recommended template directions

### 3.1 TopDownRpg

**Primary:** [Ninja Adventure](https://pixel-boy.itch.io/ninja-adventure-asset-pack).

- 16×16 top-down fantasy/ninja pixel art.
- 50+ animated characters, 30+ monsters, nine bosses.
- Items, interior/exterior tiles, UI, VFX, portraits, fonts, audio, and music.
- Official page states the pack is released under CC0.

This is the strongest single-pack replacement because it covers actors, terrain, UI, and audio from one visual family.

**Migration work:**

- Map existing NPCs, enemies, pickups, gear, and tile types to the new roster.
- Re-author the Town/Dungeon tile database and spritesheet mappings.
- Adapt nine-patch panels and character face/portrait framing.
- Preserve dialogue graph, database-driven equipment, interaction wiring, lighting, and scene structure.
- Evaluate whether the ninja theme requires renaming or repositioning the current story.

**Fallback / alternative:**

- [Tiny RPG Adventure](https://ansimuz.itch.io/tiny-rpg-forest) for the bright overworld.
- [0x72 DungeonTileset II](https://0x72.itch.io/dungeontileset-ii) for the darker dungeon, including animated characters, traps, weapons, and autotiles.

The fallback is less complete than Ninja Adventure but closer to a conventional fantasy dungeon/town look.

### 3.2 Platformer

**Primary bright direction:** [SunnyLand Forest](https://ansimuz.itch.io/sunnyland-forest).
**Dark third-level direction:** [GothicVania Cemetery](https://ansimuz.itch.io/gothicvania-cemetery).

Both packs are cohesive 16×16 pixel-art sets with animated actors, terrain, props, and backgrounds. Using SunnyLand for the first two levels and GothicVania Cemetery for the darker third level creates a deliberate forest-to-dark-cave progression rather than a random biome swap.

**Migration work:**

- Re-author tile rules, spritesheets, and tilemap IDs.
- Update player/enemy spritesheets and animation states.
- Keep character controller, one-way platforms, camera, hazards, coins, and level flow unchanged.
- Rebuild matching UI using the same palette/typography rather than importing an unrelated UI kit.
- Reuse SunnyLand or GothicVania music where it fits, or use shared CC0 audio below.

### 3.3 Doomlike

**Primary pre-render direction:** KayKit [Dungeon Pack](https://kaylousberg.itch.io/kaykit-dungeon-pack) plus [Adventurers](https://kaylousberg.com/game-assets/characters-adventurers) and [Skeletons](https://kaylousberg.com/game-assets/characters-skeletons).

- Cohesive stylized dungeon environment, animated characters, weapons, and props.
- Official KayKit pages mark the free packs CC0 with no attribution required.
- Render through one fixed orthographic pipeline into wall textures, billboards, props, portraits, and weapon source art.
- Downsample/palette-quantize to preserve a readable raycast-FPS look.

Keep the existing custom blaster and HUD during the first pass. Replace them only if the new render style and the current bespoke weapon still look coherent together.

**Native fallback:** [0x72 DungeonTileset II](https://0x72.itch.io/dungeontileset-ii). It provides high-quality billboards and props but requires more custom wall, attack, and weapon work.

Optional supplementary material: [ambientCG](https://docs.ambientcg.com/license/) stone/brick/plaster/wood surfaces, but only as baked and palette-matched textures, not raw PBR kits.

### 3.4 Survival

**Primary pre-render direction:** KayKit [Forest Nature Pack](https://kaylousberg.com/game-assets/forest-nature-pack) + [Resource Bits](https://kaylousberg.com/game-assets/resource-bits) + [City Builder Bits](https://kaylousberg.com/game-assets/city-builder-bits) + [Dungeon Remastered](https://www.kaylousberg.com/game-assets/dungeon-remastered) + Adventurers.

This gives a single free CC0 family covering:

- surface and cave terrain,
- ore/resource props,
- tools/materials,
- buildable buildings,
- camp/defensive props,
- animated characters,
- portraits for HUD,
- pre-rendered sprite support for all layers.

Distinguish Survival from RTS with a steeper top-down camera, warmer natural palette, softer outlines, and less saturated faction color.

**Migration work:**

- Render top-down character/building/resource sprites.
- Create or render gather/build/craft action poses where the source animations are insufficient.
- Author construction, damaged, and destroyed states.
- Keep layered navigation, world generation, interaction, inventory, and build placement logic unchanged.
- Replace the current music track with free CC0 audio before any migration build ships.

**Native fallback:** [Ninja Adventure](https://pixel-boy.itch.io/ninja-adventure-asset-pack), but it lacks dedicated survival gathering/building animation and construction states, so it requires more custom work.

### 3.5 CardRoguelite

**Primary UI:** [Classic Dark Fantasy RPG UI Kit](https://amompharetus.itch.io/classic-dark-fantasy-rpg-ui-kit).

- Includes dark fantasy panels, buttons, card/rarity frames, bars, slots, tooltips, scrollbars, cursors, and nine-slice metadata.
- Explicitly CC0 on the official page.
- Excellent match for the existing dark card-battle identity.

Do **not** treat its bundled Cinzel/Crimson Text fonts as CC0; they are SIL OFL and must not ship under this plan.

**Primary icons:** [Limofeus Hand Drawn Dungeon Icon Pack](https://limofeus.itch.io/handdrawniconpack).

- 455 unique hand-drawn icons with realistic and cartoony variants.
- Explicitly CC0 on the official page.
- Can cover weapons, monsters, resources, symbols, spell effects, and map props.
- Requires trimming and visual-weight normalization before use.

**Optional illustration source:** [Quaternius 3D Card Kit: Fantasy](https://quaternius.com/packs/3dcardkitfantasy.html).

- Purpose-built fantasy card dioramas for spells, abilities, heroes, enemies, elements, and objects.
- Official page marks the pack CC0 and offers a free Standard tier.
- Use only the free portion and verify that enough scenes fit the current card pool.
- The Limofeus icons should still cover every effect so the plan does not become dependent on the paid tier.

**Full pixel alternative:** [Dark Dwellers GUI](https://tiopalada.itch.io/tiny-rpg-dark-dwellers-gui).

- Pixel/gothic UI, buttons, bars, frames, cursors, and nine-slice panels.
- Official page explicitly says CC0.
- Use if the template should remain entirely pixel-styled rather than adopting high-resolution card art.

### 3.6 RTS

**Primary pre-render direction:** KayKit [Medieval Builder Pack](https://kaylousberg.itch.io/kaykit-medieval-builder-pack) + Adventurers + Skeletons + [Character Animations](https://kaylousberg.com/game-assets/character-animations) + [Resource Bits](https://kaylousberg.com/game-assets/resource-bits).

This provides the strongest free-CC0 cohesion for:

- buildings,
- walls and terrain,
- roads/coasts,
- units,
- enemy/raider visuals,
- resource props,
- directional animation,
- portraits.

**Migration work:**

- Bake unit/building sprites with one camera/light/palette recipe.
- Produce faction recolors from the gradient atlas.
- Author or render crystal nodes and depleted states.
- Author construction, destroyed/rubble, and selection feedback sprites.
- Rebuild HUD/command-card assets from the new art family.
- Preserve selection, orders, flow-field movement, pathfinding, production, waves, fog mask, and minimap behavior.

A free native-2D pack with similarly complete RTS coverage was not identified. Paid options exist, including Pixel Kingdom Strategy, but are excluded by the free-only policy.

### 3.7 IsoTactics

**Primary pre-render direction:** KayKit Adventurers + Skeletons with Medieval Builder/Forest terrain.

- Covers the existing six-unit roster better than the free native candidate.
- Bake eight-direction movement/attack/idle animations and matching portraits.
- Use a square/isometric terrain source; do **not** substitute the hex pack into the current diamond grid.
- Keep turn order, BFS movement, fog, targeting, HUD wiring, and encounter structure unchanged.

**Native alternative:** [Tiny Tactics — Battle Kit I](https://tiopalada.itch.io/tiny-tactics-battle-kit-i).

- Excellent isometric terrain with bridges, water, height variation, roads, and doodads.
- Includes three animated classes and six weapons.
- Official page marks the asset license CC0.
- However, three classes alone cannot cover the current roster, so it is better as a terrain/prototype supplement or fallback than as a complete replacement.

## 4. Shared assets

### 4.1 UI and icons

| Candidate | Role | License status |
|---|---|---|
| [Dark Dwellers GUI](https://tiopalada.itch.io/tiny-rpg-dark-dwellers-gui) | Gothic pixel UI for Doomlike/dark RPG screens | CC0 |
| [Classic Dark Fantasy RPG UI Kit](https://amompharetus.itch.io/classic-dark-fantasy-rpg-ui-kit) | High-resolution dark fantasy UI, strongest for CardRoguelite | CC0; bundled fonts are OFL and excluded |
| [Limofeus Hand Drawn Dungeon Icons](https://limofeus.itch.io/handdrawniconpack) | 455 hand-drawn fantasy icons for cards/inventory/map/tech | CC0 |
| [CoMiGo Hand-drawn Fantasy Icon Pack](https://comigo.itch.io/fantasy-icons-ink) | Simpler black/white hand-drawn icons with PNG/SVG variants | CC0 |

Do not automatically replace IsoTactics' current custom UI or Doomlike's existing blaster. Prototype them against the new art before deciding.

### 4.2 Fonts

Candidates:

- [Monogram](https://datagoblin.itch.io/monogram) — compact CC0 monospace bitmap font.
- [m5x7](https://managore.itch.io/m5x7) — compact CC0 pixel font.

The existing Kenney fonts are already CC0 and readable. These replacements should be tested for style, not treated as automatic upgrades.

### 4.3 Audio

| Candidate | Role | License status |
|---|---|---|
| [HydroGene High Quality 16-bit RPG Music](https://hydrogene.itch.io/high-quality-16-bit-music) | 28 original SNES-style tracks, strongest free music replacement | CC0 |
| [ObsydianX Interface SFX Pack 1](https://obsydianx.itch.io/interface-sfx-pack-1) | 200+ interface/UI sounds | CC0 |
| [Lentikula Sci-Fi Weapon Shots](https://lentikula.itch.io/sci-fi-weapon-shots-sfx-freecc0) | Weapon SFX, particularly Doomlike | CC0 |
| [Ninja Adventure audio](https://pixel-boy.itch.io/ninja-adventure-asset-pack) | TopDownRpg-compatible music and SFX | CC0 |
| [Lentikula spell packs](https://lentikula.itch.io/) | Optional spell effects for RPG/cards | CC0 per pack |

HydroGene is also the immediate replacement candidate for Survival's currently mislabeled CC BY music.

Only import selected files, not whole large libraries.

## 5. Excluded candidates

These were considered and rejected:

| Candidate | Reason |
|---|---|
| Pixel Kingdom Strategy | Strong thematic fit, but paid |
| Minifantasy | Redistribution restrictions / non-CC0 commercial licensing |
| rvros animated hero | No redistribution |
| Shapeforms free audio | Royalty-free but redistribution-restricted, not CC0 |
| Shikashi icons | CC BY |
| Eleazzaar painterly icons | CC BY / CC BY-SA / GPL, not CC0 |
| Ravenmore icons | Restricts redistribution as asset pack |
| Quaternius Bestiary | Newer QAL terms rather than CC0 |
| Gustavo Vituri isometric TRPG pack | Explicit no-redistribution |

“Free for commercial use” is not sufficient on its own; the pack must permit redistribution of modified/unmodified assets under CC0.

## 6. Implementation strategy

### Phase 1 — Visual proof

Before any bulk migration:

1. Build one small visual prototype per major style family:
   - SunnyLand/GothicVania Platformer.
   - Ninja Adventure TopDownRpg.
   - Classic Dark + Limofeus CardRoguelite.
   - One KayKit-rendered IsoTactics encounter.
2. Compare against current screenshots at 1280×720 and at least one other aspect ratio.
3. Confirm that each chosen direction is an improvement rather than merely different.

### Phase 2 — Shared render pipeline

For pre-render families:

1. Create one offline render script/tooling path, not per-template hacks.
2. Standardize:
   - camera angle/FOV,
   - lighting,
   - palette quantization,
   - feet/pivot anchor,
   - shadow direction,
   - outline style,
   - sprite resolution,
   - directional frame count.
3. Output only PNGs and metadata into each template's `Content/Assets/`.
4. Do not add 3D runtime dependencies.
5. Pilot the pipeline in IsoTactics before using it across Doomlike, Survival, RTS, and card illustrations.

### Phase 3 — Asset migration

Recommended order:

1. Survival audio replacement.
2. Platformer native packs.
3. TopDownRpg native pack.
4. CardRoguelite UI/icons.
5. IsoTactics pre-render pilot.
6. Doomlike, Survival, RTS once the render pipeline is proven.

During migration:

- Keep old assets available only while the replacement is incomplete.
- Remove old assets once the new scene passes its template tests.
- Avoid long-lived mixed art families.
- Update spritesheet metadata, pivots, tile rules, and database icon references.
- Do not change colliders/navigation/timing to accommodate art.

### Phase 4 — License and packaging

For every imported pack, record:

1. Official source URL.
2. Exact free tier/version and retrieval date.
3. CC0 statement or official license page.
4. Local license copy.
5. Downloaded archive hash.
6. Files actually used.
7. Modifications/derivations made.
8. Any separate credits for template-authored output.

Also:

- Do not rely on itch.io tags alone.
- Do not bundle source-authoring files unless needed.
- Remove stale `.scene.bak` files when the asset work touches scenes.
- Keep each template self-contained.

## 7. Verification checklist

For each migrated template:

- [ ] Clean DesktopGL content build succeeds.
- [ ] Packaged template boots from clean checkout.
- [ ] All gameplay paths still work end-to-end.
- [ ] Physics collision/navigation unchanged.
- [ ] Spritesheets use correct slice indices and pivot anchors.
- [ ] Tile rules/autotiles produce seamless terrain.
- [ ] Animations fire at correct rates.
- [ ] HUD remains readable at 1280×720 and other resolutions.
- [ ] All sprites are covered by provenance records.
- [ ] No missing font glyphs or runtime text crashes.
- [ ] No tracked build artifacts added.
- [ ] No stale `.bak` files remain in the touched scene set.
- [ ] Audio uses configured buses and loops cleanly.
- [ ] Every pack's license is re-verified at import time.

## See also

- [00-status-and-scope.md](00-status-and-scope.md)
- [25-platformer-template.md](templates/25-platformer-template.md)
- [26-topdown-rpg-template.md](templates/26-topdown-rpg-template.md)
- [27-isometric-tactical-template.md](templates/27-isometric-tactical-template.md)
- [28-card-roguelite-template.md](templates/28-card-roguelite-template.md)
- [29-doomlike-raycast-template.md](templates/29-doomlike-raycast-template.md)
- [32-rts-template.md](templates/32-rts-template.md)
- [33-survival-template.md](templates/33-survival-template.md)
- [30-licensing-and-credits.md](templates/30-licensing-and-credits.md)
