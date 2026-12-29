# ArenaShooter — Arena Level Design (Design-Only Spec)

Status: design spec for implementation. Writable scope of this run: this file only.
Target scenes: `Content/Assets/Scenes/Arena.scene` (combat) and `Content/Assets/Scenes/Lobby.scene` (menu preview).
Authoritative sources inspected: `Arena.scene`, `Lobby.scene`, `tiles.sprsheet`, `ui.sprsheet`, `PickupSpawner.cs`, `WaveDirector.cs`, `PlayerController.cs`, `EnemyAI.cs`, `EnemySpawner.cs`, `ArenaGameCoordinator.cs`, `ArenaParticles.cs`, `Waves.database`, `Enemies.database`, `Pickups.database`, `Engine.Tests/ArenaShooterTemplateTests.cs`, `Engine/ECS/Components/UI/*`.

---

## 0. Ground truth (read before implementing)

### 0.1 World geometry
| Fact | Value | Source |
|---|---|---|
| World rect | 2000 × 1500 centred on origin: x ∈ [-1000, 1000], y ∈ [-750, 750]; **+Y is down** (-Y = north) | `Arena.scene` floor grid + brief |
| Player clamp (centre) | x ∈ [-926, 926], y ∈ [-676, 676] (constants ±940/±690 minus `BodyRadius` 14) | `PlayerController.cs:28-31,77-78` |
| Wall dressing inner face | x = ±940, y = ±690 (dressing tiles at ±1004/±754, scale 8 → 128 px deep) | `Arena.scene` `Dress_Wall_*` (concurrent dressing pass) |
| Player start | (0, 0), body radius 14, speed **220 px/s** (1 s = 220 px) | `PlayerController.cs:34-37`, `ArenaGameCoordinator.cs:140-150` |
| Camera | follows the player, zoom 1, 1280×720 window → shows ±640 × ±360 around the player. The arena is larger than the viewport; spawn portals at the walls are **off-screen from the centre** | `Arena.scene` Camera + brief |
| Pickup collect radius | 14 + 12 = 26 px; pickup visual 20×20 | `PickupSystem.cs:53,77` |
| Enemy AI | Straight-line chase toward nearest player; **no collision with props, no avoidance, no arena clamp**. Skitterer adds a small perpendicular sine jitter; Bomber arms at ≤140 px then explodes | `EnemyAI.cs:121-203` |
| Enemy speeds / sizes | Crawler 45 (r 12), Skitterer 110 (r 9.6), Bruiser 30 (r 21.6), Bomber 55 (r 18) | `Enemies.database`, `ProjectileSystem.cs:38` |
| Melee contact reach | Crawler/Skitterer/Bomber 26/23.6/32 px, Bruiser **35.6 px** (radius + player 14) | `EnemyAI.cs:144` |
| Sorting convention | All scene dressing (`Dress_*`, `Decor_*`) = SortingLayer `Background`, LayerDepth 0, `isUI: false`. Runtime actors + particles use `Default`, so everything in `Background` draws **under** actors. Append new scenery **after** all existing `Dress_Floor_*`, `Dress_Wall_*`, `Decor_*` entities in the YAML | `Arena.scene`, `SpriteComponent.cs:18-24,217` |
| Name-prefix gate | `ArenaGameCoordinator.StripDressingSprites` strips `SpriteComponent` from entities named `Dress_*` / `Decor_*` when `tiles` is not built. **All new scenery and pad entities must keep a `Dress_`/`Decor_` prefix** | `ArenaGameCoordinator.cs:73-93` |
| Test invariants | 8 spawn points must exist with those exact names and pairwise-distinct positions (coords not asserted); Pickups DB must keep exactly 9 rows (do **not** add a pickup row) | `Engine.Tests/ArenaShooterTemplateTests.cs:28-33,146-155,177` |
| Coordinate convention for tiles | `TransformComponent`: `Origin: Center`, `X == XOffset == WorldPosition.X == LocalPosition.X`, same for Y; `SizeX/SizeY: 16`, `Size: {16,16}`, `Scale: {s,s}` | `Arena.scene` |

### 0.2 Verified sprite sheets (existing, do not renumber)
`tiles.sprsheet` — `Textures/tiles.png` 80×32, 5×2 grid of 16 px cells, 0 spacing/margin:

| Index | Slice name | Visual (verified from the PNG) | Use here |
|---|---|---|---|
| 0 | `wall_block` | purple wall block, dark outline, top notch | border walls (already placed) |
| 1 | `wall_top` | purple wall face/top band | unused (reserved) |
| 2 | `floor_plain` | purple floor, sparse 1-px speckles | floor base |
| 3 | `floor_alt` | purple floor, denser diagonal speckle cluster (same value/hue → subtle) | floor variation |
| 4 | `floor_sparkle` | purple floor + one light 4-px sparkle cross | sparse accent (existing `Decor_Sparkle_*`) |
| 5 | `floor_teal` | teal/mint floor with light vertical dashes | teal corner mats (south) + station pads |
| 6 | `floor_teal_edge` | teal floor with a peach "sand" strip along the **top** edge | teal corner mats (north) |
| 7 | `crate_purple` | lavender/grey-blue crate front with centre clasp | cover (Phase 1) |
| 8 | `crate_red` | orange-red crate front with centre clasp | cover (Phase 1) |
| 9 | `crate_red_side` | plain orange-red crate side (no clasp, right edge highlight) | cover (Phase 1) |

`ui.sprsheet` — `Textures/ui.png` 96×48, 2×1 grid of 48×48 cells (Kenney Pixel UI 9-slice panels):

| Index | Slice name | Visual (verified pixel probe) |
|---|---|---|
| 0 | `panel` | blue panel: fill `#1EA7E1`, inner highlight `#35BAF3`, 1-px outer border `#1989B8`, 1-px transparent corner pixel. Content starts at (3,3) → **nine-slice inset 6** is safe |
| 1 | `panel_dark` | light panel: fill `#EEEEEE`, inner highlight `#FFFFFF`, outer border `#D5D5D5` (multiply-tint via `SpriteComponent.Colour` → any dark UI colour) |

**Tile-set gap flagged:** the existing `tiles` sheet has **no rock / cactus / tree / barrel / medkit / chest prop tiles** — only the three crate faces (7/8/9). Phase-1 cover therefore uses crate tiles only. Section 7 proposes a `props` sheet built from the *same* Desert Shooter Pack tilemap (no new pack, no new licence) to upgrade the same entities to rocks/cacti/trees/barrels/a medkit crate.

### 0.3 Current state vs. brief (discrepancies you must know)
1. **Station count:** `PickupSpawner.FixedStations` currently has **3** entries — `Health (0,300)`, `Ammo_Shotgun (-600,-400)`, `Ammo_SMG (600,-400)` (`PickupSpawner.cs:22-27`), not 4. This design specifies **4** stations using the existing `Ammo_Pistol` row (`Pickups.database:16-25`, already one of the 9 rows). Adding it is a one-line script edit (spec step **S1**); no database change and no new asset.
2. **Current stations sit on spawn lanes:** `Health (0,300)` is directly on the S→centre line (x=0); `(-600,-400)` is ~32 px off the NW→centre line and `(600,-400)` ~32 px off the NE→centre line. All move (section 3).
3. **Current spawn points sit inside the player clamp** (±900/±660 vs reachable ±926/±676) and 40/30 px inside the new wall face (±940/±690). Section 4 moves them onto the wall face.
4. **Concurrent dressing already in `Arena.scene`:** `Dress_Wall_*` (64 border tiles, slice 0, scale 8), `Decor_Sparkle_A..D` (slice 4, scale 8, at (-512,-256), (512,256), (-256,512), (256,-512)), `Decor_Teal_A/B` (slice 5, scale 8, at (-768,128), (768,-128)), `Decor_Crate_A..D` (scale 8, at (-760,480) s7, (700,-520) s7, (820,350) s8, (-680,-580) s8). This design **keeps** Sparkles, Teals and Crate_C as placed; **nudges** Crates A, B, D (section 2.4) and folds all four into the 12-prop cover set.

---

## 1. Floor composition

### 1.1 Concept
"Sunken purple stone courtyard with muted teal spawn mats in the four corners."
- **Base = `floor_plain` (2).** The whole central fight space (centre 3×3 cells and every straight firing lane) stays plain purple so bullets (bright cyan/orange), enemies (teal/orange/purple with white outlines), pickups and particles read first.
- **`floor_alt` (3) only** for a soft 180°-symmetric inner pattern: 12 cells, identical hue/value to `floor_plain`, only the speckle cluster differs → zero readability cost.
- **`floor_teal` (5) / `floor_teal_edge` (6) only** in the 4 corner cells, marking the four corner spawn approaches as "mats". North corners use slice 6 (sand lip along the top edge, under the north wall); south corners use slice 5. The existing `Decor_Sparkle_A..D` all land on `floor_alt` cells and blend in.
- **No `floor_sparkle` (4) in the floor grid** — the 4 existing 128-px sparkle overlays are the only sparkles in the arena.
- **Station pads:** one 128-px teal tile (slice 5, scale 8) under each pickup station (section 3) so the 4 stations are learnable floor landmarks even while a pickup is respawning.

### 1.2 Floor grid (mechanical rule)
Existing entities `Dress_Floor_{r}_{c}`, r = 0..6 (rows, north→south), c = 0..8 (cols, west→east), each 256×256 world units at centre
`X = -1024 + 256·c`, `Y = -768 + 256·r`, `Scale: 16`, `Origin: Center`, `SortingLayer: Background`, `LayerDepth: 0`, `SpriteSheetPath: tiles`.
**Keep every entity name, id, transform and scale; only set `SliceIndex` from this matrix** (visible playfield is r1..r5 × c1..c7; r0/r6 and c0/c8 are hidden under the walls and stay plain):

```
          c0  c1  c2  c3  c4  c5  c6  c7  c8
r0 (y-768) 2   2   2   2   2   2   2   2   2
r1 (y-512) 2   6   2   3   3   3   2   6   2
r2 (y-256) 2   2   3   2   2   2   3   2   2
r3 (y   0) 2   3   2   2   2   2   2   3   2
r4 (y 256) 2   2   3   2   2   2   3   2   2
r5 (y 512) 2   5   2   3   3   3   2   5   2
r6 (y 768) 2   2   2   2   2   2   2   2   2
```

Region rectangles (world units; tile rect = (X-128, Y-128)–(X+128, Y+128)) → slice:

| Region (entity names) | World rect | Slice | Count |
|---|---|---|---|
| All 63 floor cells (base) | full grid | **2** `floor_plain` | 63 minus the 16 below |
| Teal corner mats, north: `Dress_Floor_1_1`, `Dress_Floor_1_7` | [-896,-640]×[-640,-384] and [640,896]×[-640,-384] | **6** `floor_teal_edge` | 2 |
| Teal corner mats, south: `Dress_Floor_5_1`, `Dress_Floor_5_7` | [-896,-640]×[384,640] and [640,896]×[384,640] | **5** `floor_teal` | 2 |
| Alt cells, north band: `Dress_Floor_1_3`, `_1_4`, `_1_5` | [-384,-128]×[-640,-384], [-128,128]×[-640,-384], [128,384]×[-640,-384] | **3** `floor_alt` | 3 |
| Alt cells, south band (180° mirrors): `Dress_Floor_5_3`, `_5_4`, `_5_5` | [-384,-128]×[384,640], [-128,128]×[384,640], [128,384]×[384,640] | **3** `floor_alt` | 3 |
| Alt cells, mid ring: `Dress_Floor_2_2`, `_2_6`, `_3_1`, `_3_7`, `_4_2`, `_4_6` | centres (-512,-256), (512,-256), (-768,0), (768,0), (-512,256), (512,256) | **3** `floor_alt` | 6 |

Properties of this matrix (verified by inspection): 180° rotationally symmetric; the centre 3×3 cells (r2..r4 × c3..c5) and the entire 5×3 mid band are 100 % `floor_plain`; 19 plain + 12 alt + 4 teal visible cells. Every `floor_alt` cell is either under a prop or a paired accent: all four `Decor_Cover_Lane_*` shoulder crates and both inner caches (`Cache_NW` in r2c2, `Cache_SE` in r4c6) sit on alt cells, each of `Decor_Sparkle_A..D` sits at an alt-cell centre (r2c2, r4c6, r5c3, r1c5), and `Decor_Teal_A/B` straddle alt cells r3c1 / r3c7 at the edge.

### 1.3 Existing decor kept (no change)
| Entity | Position | Slice (scale 8) | Note |
|---|---|---|---|
| `Decor_Sparkle_A..D` | (-512,-256), (512,256), (-256,512), (256,-512) | 4 | each sits at the centre of an alt cell (r2c2, r4c6, r5c3, r1c5) |
| `Decor_Teal_A`, `Decor_Teal_B` | (-768,128), (768,-128) | 5 | small teal steps at the west/east mid-edges, straddling r3/r4 on c1/c7 (plain cells) — keep |

---

## 2. Cover layout

### 2.1 Honest constraint
Props are **purely visual** (no collider, no projectile block, enemies walk straight through them — `EnemyAI.TickChase` has no avoidance). They work as (a) sight-line breakers for the player's eye, (b) kiting landmarks, (c) readable "shoulders" bracketing each lane so the straight-line enemy streams *appear* channelled rather than crossing open floor. Rules used to keep that honest and fair:
1. **No prop footprint straddles a spawn→centre radial** (N/S x=0, W/E y=0, corner diagonals y=±0.738x): every prop centre is ≥ 110 px perpendicular from every radial (footprint half-extent perpendicular to a diagonal is 89 px).
2. **No prop centre inside r < 380 px of the centre** — the start view around (0,0) is open, with 360° clearance ≥ 350 px (nearest footprint point is 352 px from origin).
3. **No camp-spots at portals:** every spawn point is ≥ 260 px from the nearest prop footprint corner (actual minimum 264 px, NE portal–`Decor_Crate_B`), and portal particle glows are ≤ ~57 px radius (`ArenaParticles.PortalGlowSpec`, size 46 × 1.25 jitter).
4. **No prop on a station pad:** prop centre ≥ 150 px from every station centre (pad is 128 px wide → ≥ 22 px gap).
5. **180° rotational symmetry:** lane shoulders and caches are exact mirror pairs about the origin with matching slices; the four corner crates are balanced pairs (A↔B slice 7, C↔D slice 8) at radii 787–892.
6. **Modest count: 12 props total** = 4 corner crates (already in the scene, 3 nudged) + 4 inner lane shoulders + 4 station caches.

Every prop is a 16-px tile at **`Scale: 8` → 128×128 world-unit footprint** (centre ± 64), `Origin: Center`, `SpriteSheetPath: tiles`, `SortingLayer: Background`, `LayerDepth: 0`.

### 2.2 Prop table (final positions)
`Tiles slice` = Phase 1 (works today, existing sheet). `Props upgrade` = optional Phase 2 slice from the proposed `props` sheet (section 7), same entity/position/scale.

| # | Entity name | Position (x, y) | Radius / quadrant | Tiles slice (P1) | Props upgrade (P2) | Role | Status |
|---|---|---|---|---|---|---|---|
| 1 | `Decor_Crate_A` | (-700, 360) | 787 / SW | 7 `crate_purple` | `props:2` tree | SW corner strong-point (above SW teal mat) | **nudged** from (-760,480) |
| 2 | `Decor_Crate_B` | (775, -415) | 879 / NE | 7 `crate_purple` | `props:1` cactus | NE corner strong-point | **nudged** from (700,-520) |
| 3 | `Decor_Crate_C` | (820, 350) | 892 / SE | 8 `crate_red` | `props:2` tree | SE corner strong-point (above SE teal mat) | unchanged |
| 4 | `Decor_Crate_D` | (-600, -640) | 877 / NW | 8 `crate_red` | `props:1` cactus | NW corner strong-point | **nudged** from (-680,-580) |
| 5 | `Decor_Cover_Lane_NW` | (-190, -400) | 443 / N lane, west flank | 7 `crate_purple` | `props:0` boulder | N-lane shoulder (pinwheel) | new |
| 6 | `Decor_Cover_Lane_SE` | (190, 400) | 443 / S lane, east flank | 7 `crate_purple` | `props:0` boulder | S-lane shoulder (180° pair of #5) | new |
| 7 | `Decor_Cover_Lane_WS` | (-420, 150) | 446 / W lane, south flank | 7 `crate_purple` | `props:0` boulder | W-lane shoulder (pinwheel) | new |
| 8 | `Decor_Cover_Lane_EN` | (420, -150) | 446 / E lane, north flank | 7 `crate_purple` | `props:0` boulder | E-lane shoulder (180° pair of #7) | new |
| 9 | `Decor_Cover_Cache_NW` | (-480, -130) | 497 / NW inner wedge | 8 `crate_red` | `props:7` crate_orange | Shotgun pad supply crate | new |
| 10 | `Decor_Cover_Cache_SE` | (480, 130) | 497 / SE inner wedge | 8 `crate_red` | `props:7` crate_orange | SMG pad supply crate (180° pair of #9) | new |
| 11 | `Decor_Cover_Cache_NE` | (520, -660) | 840 / NE outer | 9 `crate_red_side` | `props:5` medkit_crate | Health pad supply cache (landmark; medkit reads instantly in P2) | new |
| 12 | `Decor_Cover_Cache_SW` | (-520, 660) | 840 / SW outer | 9 `crate_red_side` | `props:6` barrel | Pistol pad supply cache (180° pair of #11) | new |

Resulting structure:
- **Inner ring (r≈445):** 4 purple shoulder crates in a pinwheel, each flanking one cardinal lane 150–175 px off the axis (no lane is walled on both sides, so enemies never look boxed in and the centre stays open).
- **Station ring (r≈497–840):** a red supply crate 150–177 px beside each teal station pad.
- **Corner ring (r≈790–890):** one crate per corner, 351–439 px from its corner portal, giving each spawn approach a 2-prop cluster with its cache (NW: D + Cache_NW; NE: B + Cache_NE; SW: A + Cache_SW; SE: C + Cache_SE).

### 2.3 Verification numbers (checked for every prop)
- Perpendicular distance to nearest spawn→centre radial (needs ≥ 110): Lane_NW 300, Lane_SE 300, Lane_WS 129, Lane_EN 129, Cache_NW 180 (diag) / 130 (W axis), Cache_SE 180 / 130 (E axis), Cache_NE 222, Cache_SW 222, Crate_A 126, Crate_B 126, Crate_C 205, Crate_D 158.
- Nearest prop-to-prop centre distance: **286** (Cache_NW–Lane_WS and Cache_SE–Lane_EN); next closest are 350 (Crate_A–Cache_SW, Crate_A–Lane_WS) and 354 (Crate_B–Cache_NE) → 128 px footprints never touch (min gap > 150 px).
- Centre distance minimum: 443 (Lane_NW/Lane_SE) → nearest footprint point 352 px from origin; the inner ~350 px radius is prop-free.
- Spawn-to-prop-footprint clearance, nearest corner of the 128×128 box (needs ≥ 260): NE–Crate_B 264, N–Lane_NW 278, S–Lane_SE 278, E–Crate_C 296, NW–Crate_D 298, SE–Crate_C 308, SW–Crate_A 350, W–Crate_A 356, NE–Cache_NE 378, SW–Cache_SW 378, W–Cache_NW 423, E–Cache_SE 423, N–Cache_NE 456, S–Cache_SW 456, NW/SE–Cache_SE/NW 666.

### 2.4 Deltas to existing concurrent dressing (only 3 entities)
| Entity | Was | Becomes | Why |
|---|---|---|---|
| `Decor_Crate_A` | (-760, 480) | **(-700, 360)** | Was 65 px off the SW radial (footprint straddled it, 298 px from SW portal). Now 126 px off the radial, 324 from Pistol pad, 439 from SW portal. |
| `Decor_Crate_B` | (700, -520) | **(775, -415)** | Was 3 px off the NE radial (sat dead-centre on the NE spawn lane). Now 126 px off, 367 from Health pad, 351 from NE portal. |
| `Decor_Crate_C` | (820, 350) | unchanged | Already 205 px off the SE radial, 238 from SMG pad, 389 from SE portal. |
| `Decor_Crate_D` | (-680, -580) | **(-600, -640)** | Was 63 px off the NW radial. Now 158 px off, 463 from Shotgun pad, 369 from NW portal. |
| `Decor_Sparkle_*`, `Decor_Teal_*`, `Dress_Wall_*`, `Dress_Floor_*` | — | unchanged (floors: SliceIndex only, §1.2) | — |

### 2.5 Where colliders would go later (not now)
Each prop #1–#12 becomes a static AABB centred on its (x, y), **96 × 96** (75 % of the 128 px footprint, inset 16 px per side so actors can visually skirt corners). Pads and floor tiles stay non-colliding. Do **not** enable prop colliders before enemy navigation exists: `EnemyAI.TickChase` moves in a straight line with no avoidance (the scene already registers `KinematicPathfindingSystem` / `FlowFieldPathfindingSystem`, but the arena scripts do not use them). The AABB list is literally the positions in §2.2.

---

## 3. Pickup station placement

### 3.1 Final positions (replace `PickupSpawner.FixedStations`, `PickupSpawner.cs:22-27`)
| Row (existing `Pickups.database` row) | Current position | **New position** | Pad entity | Quadrant / third | Centre dist (travel) |
|---|---|---|---|---|---|
| `Health` | (0, 300) | **(430, -540)** | `Dress_Pad_Health` | NE / north third (x in east third too) | 690 (3.1 s) |
| `Ammo_Shotgun` | (-600, -400) | **(-650, -180)** | `Dress_Pad_Shotgun` | NW / **west third** | 674 (3.1 s) |
| `Ammo_SMG` | (600, -400) | **(600, 260)** | `Dress_Pad_SMG` | SE / **east third** | 654 (3.0 s) |
| `Ammo_Pistol` | *(not a station today)* | **(-430, 540)** | `Dress_Pad_Pistol` | SW / **south third** (x in west third) | 690 (3.1 s) |

Respawn stays 15 s for all four. Health is **not** at/near centre (690 px from origin, in the NE quadrant) and no station is on an axis. Ammo types occupy three different thirds/quadrants: Shotgun west, SMG east, Pistol south; Health north-east.

### 3.2 Why these points (all checks passed)
- **Off every spawn→centre radial** (perpendicular distance, needs ≥ 110): Shotgun 241 (NW diag) / 180 (W axis); SMG 147 (SE diag) / 260 (E axis); Health 179 (NE diag) / 430 (N axis); Pistol 179 (SW diag) / 430 (S axis). None is in a portal's direct line.
- **Not under a portal:** nearest spawn distances: Shotgun–W 360, SMG–E 446, Health–N 463, Pistol–S 463.
- **Reachable within ~3–4 s of travel from anywhere:** the distance from any reachable point to its *nearest* station peaks at ~700 px ≈ 3.2 s (worst spot is the centre at 654 px / 3.0 s). Corner reachables (±926, ±676): NW→Shotgun 568 (2.6 s), NE→Health 514 (2.3 s), SW→Pistol 514 (2.3 s), SE→SMG 528 (2.4 s). Edge midpoints: W→Shotgun 329, E→SMG 417, N→Health 451, S→Pistol 451.
- **Same-type worst case** (stated honestly — impossible to keep ≤ 4 s with one pad per type on a 1880×1352 field): Health 6.0 s from SE corner; Shotgun 8.2 s from SE; SMG 8.0 s from NW; Pistol 8.3 s from NE. KPIs (0.12 health / 0.10 ammo / 0.04 weapon / 0.03 upgrade per kill) and the 15 s respawn are the primary sources; stations are the guaranteed fallback.
- **Geometric fairness:** Health/Pistol are exact 180° mirrors; Shotgun/SMG are near-mirrors (SMG sits at (600,260) instead of (650,180) to stay 238 px clear of existing `Decor_Crate_C` at (820,350)).
- **Clearance:** every station pad is ≥ 150 px from every prop (tightest: Health pad–Cache_NE 150 → 22 px gap; Pistol pad–Cache_SW 150; SMG pad–Cache_SE 177; Shotgun pad–Cache_NW 177). Pads (128×128, slice 5, scale 8) double as the "here is a station" floor marker while the pickup is on its 15 s timer.

### 3.3 Script edit (only script change in this document)
**S1 — `Content/Assets/Scripts/PickupSpawner.cs`, `FixedStations` (lines 22–27)** becomes:
```csharp
private static readonly (string RowName, Vector2 Position, float RespawnSeconds)[] FixedStations =
{
    ("Health",       new Vector2( 430f, -540f), 15f),
    ("Ammo_Shotgun", new Vector2(-650f, -180f), 15f),
    ("Ammo_SMG",     new Vector2( 600f,  260f), 15f),
    ("Ammo_Pistol",  new Vector2(-430f,  540f), 15f),
};
```
No other code changes are required (pickup spawn, sparkle, 15 s re-arm and `OnStationVacated` all iterate `FixedStations`). `Ammo_Pistol` already exists in `Pickups.database` (24 rounds, `pickups:1`), so the 9-row test invariant is untouched. `ArenaShooter.Gameplay` must be rebuilt before tests (the test harness does this automatically).

---

## 4. Spawn point audit

### 4.1 Verdict: keep all 8 names/ids, **move all 8 outward by (+62, +52)**
| Entity | Current | **Proposed** | Delta |
|---|---|---|---|
| `SpawnPoint_NW` | (-900, -660) | **(-962, -712)** | (-62, -52) |
| `SpawnPoint_N` | (0, -660) | **(0, -712)** | (0, -52) |
| `SpawnPoint_NE` | (900, -660) | **(962, -712)** | (+62, -52) |
| `SpawnPoint_W` | (-900, 0) | **(-962, 0)** | (-62, 0) |
| `SpawnPoint_E` | (900, 0) | **(962, 0)** | (+62, 0) |
| `SpawnPoint_SW` | (-900, 660) | **(-962, 712)** | (-62, +52) |
| `SpawnPoint_S` | (0, 660) | **(0, 712)** | (0, +52) |
| `SpawnPoint_SE` | (900, 660) | **(962, 712)** | (+62, +52) |

Set `X`, `XOffset`, `WorldPosition.X`, `LocalPosition.X` (and Y) to the new values; `Origin: Center`, Size 16×16, Scale 1 unchanged.

### 4.2 Reasoning
1. **Current points are inside the player clamp.** Player centre reaches (±926, ±676), so a player can stand on/next to a portal: corner spawn (-900,-660) is 30.5 px from the reachable corner (-926,-676) and a Bruiser spawning there reaches 35.6 px → the player can be hit the instant an enemy spawns. Cardinal spawns (±900,0)/(0,±660) are 26 px from the reachable edge midpoint — inside Crawler contact reach (26 px).
2. **New points are outside the playable-clamp edge (±940/±690) and inside the map (±1000/±750):** x = ±962 (22 px outside the wall clamp line, 38 px inside the map edge), y = ±712 (22 px outside, 38 px inside). Minimum distance from any reachable player centre: cardinals 36 px, corners 50.9 px → strictly outside every enemy's contact reach including Bruiser (35.6 px).
3. **Aligned with the new wall dressing:** the wall tiles' inner face is at 940/690 and they extend outward; portals at ±962/±712 ignite 22 px inside the wall face band, so the additive portal glow draws on the `Default` layer over the `Background` wall → reads as a glowing breach in the wall, and enemies step out of the wall inward. No prop footprint is within 262 px (min corner distance), so portals never overlap cover.
4. **Pairwise distinct & names unchanged** → `ArenaShooterTemplateTests` spawn assertions stay green; `WaveDirector.ChooseSpawnPoints` matches by `SpawnPoint_` prefix and reads `WorldPosition`; `ArenaParticles.SyncSpawnPortals` keys by position, so portals follow automatically.
5. Cardinally symmetric (all four cardinals at 712/962, corners square at (±962, ±712)): no spawn is closer to the centre than another (cardinal 712, corner 1189).

---

## 5. Wave-flow pacing notes

### 5.1 Wave table (`Waves.database`) with pacing read
| Wave | Crawler | Skitterer | Bruiser | Bomber | Total | Interval | Spawners | Spawn drain | Feel / where the pressure goes |
|---|---|---|---|---|---|---|---|---|---|
| 01 | 6 | 0 | 0 | 0 | 6 | 2.0 s | 1 | 10 s | Tutorial. One portal, 1-shot kills (12 dmg pistol vs 10 HP). Clean centre, player learns aim + strafing. |
| 02 | 10 | 2 | 0 | 0 | 12 | 1.8 s | 1 | 19.8 s | First Skitterers (110 px/s, 1-shot). Same single portal, faster trickle — first "watch your flank" moments. |
| 03 | 12 | 4 | 0 | 0 | 16 | 1.6 s | 2 | 24.0 s | First two-vector wave: two portals light up (random pair, sometimes opposite). 16 kills > 12-round magazine → first reload + first Pistol pad visit. |
| 04 | 14 | 6 | 1 | 0 | 21 | 1.5 s | 3 | 30.0 s | First Bruiser (60 HP = 5 shots, slow 30 px/s, big 35.6 px reach) acts as a moving wall pushing the player off centre. Three portals = watch three compass points. |
| 05 | 16 | 8 | 2 | 1 | 27 | 1.4 s | 4 | 36.4 s | First Bomber (arms at 140 px, 10 dmg AoE, 24 HP) + 4 portals = half the arena hot. Centre stops being a home; start playing the ring between station pads and corner clusters. |
| 06 | 18 | 10 | 3 | 2 | 33 | 1.3 s | 5 | 41.6 s | Two Bombers and three Bruisers: the arena's straight lanes (N/S/E/W) become bad places to stand — shoulder crates + station pads are the kite loop anchors. |
| 07 | 20 | 12 | 4 | 3 | 39 | 1.2 s | 7 | 45.6 s | Seven of eight portals: only one compass point is quiet per wave. 4 s intermission is the only reset; 15 s station respawns mean the player should pre-position on a pad near the end of each wave. |
| 08 | 24 | 14 | 5 | 4 | 47 | 1.0 s | 8 | 46.0 s | Finale: all 8 portals, 1 enemy/s spawn rate, 47 enemies. Peak density; the four inner-wedge pockets (cache + pad) are the only structural breathers. After Wave08 `WaveDirector` wraps to Wave01 (`_waveIndex = 0`, survive loop). |

### 5.2 Wave01: one spawner — corner or cardinal?
`ChooseSpawnPoints` picks `SpawnerCount` random distinct `SpawnPoint_*` (`WaveDirector.cs:247-284`, uniform, `new Random()`), so scene-only the Wave01 portal is **50 % cardinal / 50 % corner**. It matters:
- **Cardinal (e.g. `SpawnPoint_S`, (0, 712)):** 712 px to centre → Crawler arrives at the player at centre in **15.8 s**; enters the 1280×720 viewport (bottom edge at y=+360) after **7.8 s**. One screen edge is hot → the opening reads as "something is coming from below", easy to teach aiming.
- **Corner (e.g. `SpawnPoint_SE`, (962, 712)):** 1189 px to centre → first Crawler reaches centre in **26.4 s**; enters the viewport corner region (|y| < 360) after **~13.1 s**. Diagonal entry from the teal corner mat looks great, but the opening has ~5 s more dead air, and the approach is split across two viewport edges.
- **Recommended first spawn: `SpawnPoint_S` (0, 712)** (alternates if ever varied: `SpawnPoint_W`). Reasons: (a) enemies walk up-screen into the player's forward view; (b) the S lane is flanked by `Decor_Cover_Lane_WS` and the player's natural kite direction leads to the SW cluster; (c) the nearest station to `SpawnPoint_S` is the new `Ammo_Pistol` pad at (-430, 540) — Wave01's 6 kills use half a magazine, so the first station the player discovers is the one they actually need; (d) deterministic openings make first-run experiences consistent across players/sessions.
- **How to get it:** scene-only cannot force it (all 8 `SpawnPoint_*` entities must exist with that prefix). If a one-line script follow-up is acceptable for the wave-pacing phase: in `WaveDirector.ChooseSpawnPoints`, before the random loop, when `CurrentWaveNumber == 1`, filter `candidates` to the single entry `(0f, 712f)` (the `SpawnPoint_S` position) and fall through to the existing pick loop. Until then the design tolerates random cardinal/corner picks: both spawn sides are clean (mats, cleared lanes, no prop footprint within 262 px).

### 5.3 Station/pad interaction with pacing
- 15 s respawn = roughly one wave's spawn drain at W4–W8, so each pad is realistically available about once per wave. With 4 pads (one per weapon type + health) the player can rotate pads on the lighter waves and contest a single pad on heavy ones.
- Intermission (4 s) at 220 px/s covers 880 px — enough to cross from any corner to the nearest pad (≤ 570 px from corners, ≤ 690 px from centre), so "heal/refill between waves" always succeeds if the player starts moving immediately. That is the main reason stations sit at r≈650–700 rather than hugging the walls.

---

## 6. Lobby scene layout (preview for the networking phase, not final)

`Lobby.scene` currently has only `LobbyRoot` + `Camera` (bg 0.05/0.07/0.12). Add one screen-space canvas and flat children (all elements are **direct children of the canvas** with absolute 1280×720 logical coordinates, matching how `HUDCanvas` labels and `CardRoguelite/Run.scene` panels/buttons are authored):

**Canvas entity `LobbyCanvas`** — `TransformComponent` Origin TopLeft, X 0, Y 0, SizeX 1280, SizeY 720, Scale 1.
`UICanvasComponent`: `Space: Screen`, `AspectMode: Fit`, `DesignResolutionX: 1280`, `DesignResolutionY: 720`, `PixelPerfect: false`, `SafeAreaEnabled: false`, `TextScaleBase: 48`, `TextScaleRelativeToFont: false`, `CanvasDrawLayer: UI`, `FocusNavigationEnabled: true`, `FocusBorderColor (255,200,40)`, `FocusBorderThickness: 2`, `ChildElements` refs to every lobby element, `IsActive: true` (event refs zeroed like `HUDCanvas`, lines 499–533 of `Arena.scene`).

**Element conventions**
- Panels / buttons / fields: `TransformComponent` Origin TopLeft, `X`/`Y` = left/top, `SizeX` = width, `SizeY` = height, Scale 1; `SpriteComponent` `isUI: true`, `SpriteSheetPath: ui`, `SliceIndex: 0|1`, `Colour` = multiply tint (0–255 vector), `SortingLayer: UI`, `LayerDepth: 0`, `NineSliceEnabled: true`, `NineSliceLeft/Top/Right/Bottom: 6`; plus `PanelComponent` (`ChildElements: []`, `Sprite: {$ref: Engine.Core.ECS.GameComponent, GameObjectId: <own id>, ComponentType: SpriteComponent}`) for panels/fields, or `ButtonComponent` (same sprite ref, `IsFocusable: true`, empty sprite overrides, zeroed events) for buttons.
- Labels: `TransformComponent` TopLeft at (X, Y), SizeX = width (0 = no wrap), SizeY 24, Scale 1; `LabelComponent` `Text`, `MaxWidth: 0`, `WrapText: false`, `FontSpacing: 0`, `TextSize`, `TextColor` (0–1 vector), `FontAssetPath: Kenney Future`, `IsActive: true`. Rendered glyph height ≈ `font.LineSpacing × TextSize/48`; `TextSize: 72` ≈ one HUD text line (~36 px). Sizes below are logical px on the 1280×720 design canvas.
- No text-input widget exists in the engine (`Engine/ECS/Components/UI` has no TextInput); fields are nine-sliced boxes + value labels for now. The networking phase swaps the value labels for live input and wires `ButtonComponent.Clicked`.

**Palette (verified from `ui.png`):** panel 0 fill `#1EA7E1` / highlight `#35BAF3`; panel 1 fill `#EEEEEE` / highlight `#FFFFFF` (so tint `(r,g,b)` renders ≈ `(0.93·r, 0.93·g, 0.93·b)` with a `(r,g,b)` highlight edge).

| # | Entity | Kind | Rect (X, Y, W, H) | Slice / tint | Text / value | TextSize | Text colour |
|---|---|---|---|---|---|---|---|
| L1 | `LobbyBackdrop` | Panel | 0, 0, 1280, 720 | ui:1, tint (22,30,48) | — | — | — |
| L2 | `LobbyHeader` | Panel | 300, 28, 680, 92 | ui:0, no tint | — | — | — |
| L3 | `LobbyTitleLabel` | Label | 400, 40, 560, 64 | — | `ARENA SHOOTER` | 112 | (1, 0.95, 0.85) |
| L4 | `LobbySubtitleLabel` | Label | 438, 124, 420, 28 | — | `TOP-DOWN WAVE ARENA  -  2-4 PLAYERS` | 34 | (0.65, 0.72, 0.85) |
| L5 | `LobbyHostPanel` | Panel | 120, 160, 470, 444 | ui:1, tint (40,52,80) | — | — | — |
| L6 | `LobbyHostHeading` | Label | 152, 180, 360, 44 | — | `HOST A MATCH` | 64 | (0.55, 0.80, 1) |
| L7 | `PlayerNameLabel` | Label | 152, 240, 300, 24 | — | `PLAYER NAME` | 34 | (0.72, 0.78, 0.90) |
| L8 | `PlayerNameField` | Panel | 152, 270, 406, 56 | ui:1, tint (16,22,38) | — | — | — |
| L9 | `PlayerNameValue` | Label | 170, 282, 360, 32 | — | `Player 1` | 52 | (0.95, 0.97, 1) |
| L10 | `HostButton` | Button | 152, 344, 406, 60 | ui:0 (primary blue) | — | — | — |
| L11 | `HostButtonLabel` | Label | 326, 356, 160, 32 | — | `HOST` | 56 | (1, 1, 1) |
| L12 | `HostInfoCaption` | Label | 152, 420, 360, 22 | — | `ROOM CODE / HOST ADDRESS` | 30 | (0.65, 0.72, 0.85) |
| L13 | `HostCodeValue` | Label | 152, 446, 360, 44 | — | `T2D-4F7K` | 72 | (1, 0.86, 0.45) |
| L14 | `HostIpValue` | Label | 152, 506, 380, 28 | — | `192.168.1.20 : 7777` | 40 | (0.86, 0.90, 1) |
| L15 | `HostHint` | Label | 152, 552, 406, 22 | — | `Share the code or IP - friends join on the right` | 26 | (0.58, 0.64, 0.78) |
| L16 | `LobbyJoinPanel` | Panel | 690, 160, 470, 444 | ui:1, tint (40,52,80) | — | — | — |
| L17 | `LobbyJoinHeading` | Label | 722, 180, 360, 44 | — | `JOIN A MATCH` | 64 | (0.55, 0.80, 1) |
| L18 | `JoinAddressLabel` | Label | 722, 240, 360, 24 | — | `HOST IP OR ROOM CODE` | 34 | (0.72, 0.78, 0.90) |
| L19 | `JoinAddressField` | Panel | 722, 270, 406, 56 | ui:1, tint (16,22,38) | — | — | — |
| L20 | `JoinAddressValue` | Label | 740, 282, 370, 32 | — | `192.168.1.20` | 52 | (0.95, 0.97, 1) |
| L21 | `JoinPortLabel` | Label | 722, 348, 180, 24 | — | `PORT` | 34 | (0.72, 0.78, 0.90) |
| L22 | `JoinPortField` | Panel | 722, 378, 190, 56 | ui:1, tint (16,22,38) | — | — | — |
| L23 | `JoinPortValue` | Label | 740, 390, 160, 32 | — | `7777` | 52 | (0.95, 0.97, 1) |
| L24 | `JoinCodeLabel` | Label | 938, 348, 190, 24 | — | `ROOM CODE` | 34 | (0.72, 0.78, 0.90) |
| L25 | `JoinCodeField` | Panel | 938, 378, 190, 56 | ui:1, tint (16,22,38) | — | — | — |
| L26 | `JoinCodeValue` | Label | 956, 390, 160, 32 | — | `----` | 52 | (0.95, 0.97, 1) |
| L27 | `JoinButton` | Button | 722, 458, 406, 60 | ui:1, tint (96,120,150) | — | — | — |
| L28 | `JoinButtonLabel` | Label | 898, 470, 160, 32 | — | `JOIN` | 56 | (1, 1, 1) |
| L29 | `JoinStatusLabel` | Label | 722, 536, 406, 26 | — | `Not connected` | 38 | (0.72, 0.78, 0.90) |
| L30 | `LobbyRosterPanel` | Panel | 120, 624, 1040, 76 | ui:1, tint (32,42,66) | — | — | — |
| L31 | `RosterCaption` | Label | 140, 632, 300, 20 | — | `ROSTER   1/4` | 30 | (0.65, 0.72, 0.85) |
| L32 | `RosterSlot1` | Label | 140, 658, 250, 28 | — | `1  PLAYER 1  (HOST)` | 46 | (1, 0.86, 0.45) |
| L33 | `RosterSlot2` | Label | 400, 658, 250, 28 | — | `2  OPEN` | 46 | (0.58, 0.64, 0.78) |
| L34 | `RosterSlot3` | Label | 660, 658, 250, 28 | — | `3  OPEN` | 46 | (0.58, 0.64, 0.78) |
| L35 | `RosterSlot4` | Label | 920, 658, 250, 28 | — | `4  OPEN` | 46 | (0.58, 0.64, 0.78) |
| L36 | `LobbyFooterLabel` | Label | 120, 702, 1040, 16 | — | `ENTER / A  confirm    -    ESC / B  back    -    preview layout, networking phase wires the fields` | 24 | (0.50, 0.56, 0.70) |

**Variant buttons for the networking phase (no new assets):** primary action (Host / Start Match when host) = `ui:0` untinted; success (`StartMatchButton`, placed at L10's rect on the host's client once connected) = `ui:1` tinted (64,168,96); secondary (`Join`, Leave) = `ui:1` tinted (96,120,150); disabled = `ui:1` tinted (70,74,86) with label colour (0.55,0.58,0.66).
**2–4 player roster behaviour (preview):** host gets `StartMatchButton` (slot L10) enabled only when ≥ 2 slots are filled; `RosterSlot{n}` texts become `n  NAME  (HOST|READY|OPEN)`.
**Status line usage:** "Hosting on 192.168.1.20:7777", "Joining 192.168.1.20:7777…", "Room not found", "Lobby full (4/4)".
**Footer note:** the `ui` sheet proved sufficient (2 nine-slice panels + multiply tint); no extra UI pack is proposed now. If richer widgets are wanted later, `kenney_ui-pack-space-expansion` is the closest catalogue match (CC0) but is not required by this layout.

---

## 7. Proposed new assets (optional Phase 2 upgrade — non-blocking)

**Pack: Kenney Desert Shooter Pack — already credited in `Templates/ArenaShooter/CREDITS.md` (`Licenses/kenney_desert-shooter-pack_License.txt`). No new pack → no new licence file.** Source file: `D:\GameDevelopment\MyAssets\free assets\kenney\kenney_desert-shooter-pack_1.0\PNG\Tiles\Tilemap\tilemap_packed.png` (288×208 px, 18×13 grid of 16-px cells, 0 spacing; cell (col,row) source rect = `(col*16, row*16, 16, 16)`). Verified cell-by-cell from that PNG.

New sheet to create: `Content/Assets/Textures/props.png` (64×32 px = 4×2 grid of 16-px cells) + `Content/Assets/Spritesheets/props.sprsheet` (same schema as `tiles.sprsheet`: `CellWidth: 16`, `CellHeight: 16`, `Spacing: 0`, `Margin: 0`, `TexturePath: props`, slices below). Sprite refs use the existing `<sheet>:<slice>` encoding → `props:0` … `props:7`, and scene entities use `SpriteSheetPath: props` + `SliceIndex: N` at `Scale: 8` (128×128) — identical transforms to Phase 1.

| Slice | Name | Source cell in `tilemap_packed.png` | Visual | Intended role (entity) |
|---|---|---|---|---|
| 0 | `boulder` | col 5, row 3 | beige dome boulder with dark base | `Decor_Cover_Lane_NW/SE/WS/EN` |
| 1 | `cactus` | col 9, row 3 | teal saguaro with arms | `Decor_Crate_B`, `Decor_Crate_D` |
| 2 | `tree` | col 8, row 4 | round teal canopy + trunk | `Decor_Crate_A`, `Decor_Crate_C` |
| 3 | `pebbles` | col 4, row 3 | two small rocks (low scatter) | optional scatter (unused) |
| 4 | `crystal` | col 3, row 2 | purple crystal cluster | optional scatter (unused) |
| 5 | `medkit_crate` | col 6, row 12 | orange crate with white cross | `Decor_Cover_Cache_NE` (Health landmark) |
| 6 | `barrel` | col 5, row 11 | teal/yellow canister drum | `Decor_Cover_Cache_SW` |
| 7 | `crate_orange` | col 3, row 8 | orange crate, grey side stripe | `Decor_Cover_Cache_NW`, `Decor_Cover_Cache_SE` |

Import + build note: place the 8 cells into `props.png` row-major (slice 0 at top-left), add `props.sprsheet`, rebuild content so `Textures/props.xnb` exists, then apply the "Props upgrade (P2)" column of §2.2. Entities keep their `Decor_` prefix, so `StripDressingSprites` still hides them when `tiles` is unbuilt. No `.db`/script changes for Phase 2.

**CREDITS.md row (ready to paste — replaces the existing "Desert Shooter Pack" row so its Files-used cell lists the new atlas; no second row needed):**
```
| Desert Shooter Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/players.png`, `enemies.png` (packed 4x4 24px sheets copied unmodified), `weapons.png`, `projectiles.png`, `tiles.png` (atlases recomposed from the pack's individual 24px/16px tiles), `props.png` (8 prop tiles recomposed from `PNG/Tiles/Tilemap/tilemap_packed.png` cells boulder/cactus/tree/pebbles/crystal/medkit_crate/barrel/crate_orange) |
```
And under **Derived spritesheets** append:
```
- `Content/Assets/Spritesheets/props.sprsheet` — 4x2 grid of 16x16 cells (boulder, cactus, tree, pebbles, crystal, medkit_crate, barrel, crate_orange; recomposed from the Desert Shooter Pack tilemap).
```
No other pack (audio or kenney) is proposed.

---

## 8. Implementation spec (plain ordered list)

Entity-id range: use `a5e00000-0000-4000-8000-000000000801` … `…081F` for new entities (free; concurrent dressing uses `…0740`–`…0781`). All new entities are appended **after** the last existing entity in `Arena.scene`'s `Entities:` list, `ParentId: 00000000-0000-0000-0000-000000000000`, `Tags: []`.

### A. Arena.scene — edits to existing entities
1. **Floors (63 entities `Dress_Floor_0_0` … `Dress_Floor_6_8`):** leave transforms/ids untouched; set `SpriteComponent.SliceIndex` from the §1.2 matrix (r0 all 2; r1 = `2,6,2,3,3,3,2,6,2`; r2 = `2,2,3,2,2,2,3,2,2`; r3 = `2,3,2,2,2,2,2,3,2`; r4 = `2,2,3,2,2,2,3,2,2`; r5 = `2,5,2,3,3,3,2,5,2`; r6 all 2, columns c0..c8).
2. **`Decor_Crate_A`** (existing id): set X/XOffset/WorldPosition.X/LocalPosition.X = **-700**, Y/… = **360**. Keep `SliceIndex: 7`, Scale 8.
3. **`Decor_Crate_B`** (existing id): X = **775**, Y = **-415**. Keep `SliceIndex: 7`, Scale 8.
4. **`Decor_Crate_C`**: no change (X 820, Y 350, `SliceIndex: 8`).
5. **`Decor_Crate_D`** (existing id): X = **-600**, Y = **-640**. Keep `SliceIndex: 8`, Scale 8.
6. **Spawn points (8 entities):** update X/Y (all four X/Y fields) to §4.1: NW (-962,-712), N (0,-712), NE (962,-712), W (-962,0), E (962,0), SW (-962,712), S (0,712), SE (962,712). Ids, names, Origin Center, Size 16, Scale 1 unchanged.

### B. Arena.scene — new entities (write with `tiles` sheet, `isUI: false`, `TexturePath: ''`, `Colour: (255,255,255)`, `SortingLayer: Background`, `LayerDepth: 0`, `Effects: None`, `NineSliceEnabled: false`, `UseSpriteOrigin: false`, `SprteOrigin: (0,0)`, `SpriteSheetPath: tiles`; Transform: `Origin: Center`, SizeX/SizeY 16, Size (16,16), Scale (8,8), Rotation 0, X==XOffset==WorldPosition.X==LocalPosition.X, Y likewise)

Station pads (slice 5 `floor_teal`, scale 8):
7. `Dress_Pad_Health` — id `a5e00000-0000-4000-8000-000000000801` — X **430**, Y **-540** — SliceIndex **5**.
8. `Dress_Pad_Shotgun` — id `…0802` — X **-650**, Y **-180** — SliceIndex **5**.
9. `Dress_Pad_SMG` — id `…0803` — X **600**, Y **260** — SliceIndex **5**.
10. `Dress_Pad_Pistol` — id `…0804` — X **-430**, Y **540** — SliceIndex **5**.

Lane shoulders (scale 8, SliceIndex 7 `crate_purple`):
11. `Decor_Cover_Lane_NW` — id `…0811` — X **-190**, Y **-400** — SliceIndex **7**.
12. `Decor_Cover_Lane_SE` — id `…0812` — X **190**, Y **400** — SliceIndex **7**.
13. `Decor_Cover_Lane_WS` — id `…0813` — X **-420**, Y **150** — SliceIndex **7**.
14. `Decor_Cover_Lane_EN` — id `…0814` — X **420**, Y **-150** — SliceIndex **7**.

Station caches (scale 8):
15. `Decor_Cover_Cache_NW` — id `…0815` — X **-480**, Y **-130** — SliceIndex **8** (`crate_red`).
16. `Decor_Cover_Cache_SE` — id `…0816` — X **480**, Y **130** — SliceIndex **8** (`crate_red`).
17. `Decor_Cover_Cache_NE` — id `…0817` — X **520**, Y **-660** — SliceIndex **9** (`crate_red_side`).
18. `Decor_Cover_Cache_SW` — id `…0818` — X **-520**, Y **660** — SliceIndex **9** (`crate_red_side`).

(Optional Phase 2, same entities, §7: set `SpriteSheetPath: props` and SliceIndex — Lane_NW/SE/WS/EN → 0, Crate_B/D → 1, Crate_A/C → 2, Cache_NW/SE → 7, Cache_NE → 5, Cache_SW → 6.)

### C. Script
19. `Content/Assets/Scripts/PickupSpawner.cs` — replace `FixedStations` with the 4-entry table in §3.3 (**S1**).

### D. Lobby.scene (preview only)
20. Add entity `LobbyCanvas` (`a5e00000-0000-4000-8000-000000000a01`, root-level) + the 36 child elements **L1–L36** of §6 with the listed Transform / Sprite / Panel|Button / Label values, all `ParentId` = LobbyCanvas id, and list them in `UICanvasComponent.ChildElements` (`$ref: Engine.Core.ECS.GameComponent`, `GameObjectId`, `ComponentType: SpriteComponent | LabelComponent | ButtonComponent`). Button labels are canvas children with absolute coordinates (not nested inside the buttons), mirroring `HUDCanvas`.

### E. Docs (only if asset phase 2 is imported)
21. `CREDITS.md`: replace the Desert Shooter Pack row and append the `props.sprsheet` bullet exactly as given in §7.

### F. Acceptance checks after implementing (run only when asked)
- `Engine.Tests` → `ArenaShooterTemplateTests` (8 spawn points present & distinct; 9 Pickups rows; scenes deserialize/boot).
- Load `Arena.scene`: confirm 63 floor tiles re-sliced, 4 pads, 8 new cover entities, 4 crates at final positions, 8 spawn points at 962/712.
- In-game: at start the view around (0,0) shows only floor and four props fully in frame (`Decor_Cover_Cache_NW` (-480,-130), `Decor_Cover_Lane_WS` (-420,150), `Decor_Cover_Lane_EN` (420,-150), `Decor_Cover_Cache_SE` (480,130)) plus slivers of `Decor_Crate_A` and the Shotgun/SMG pads at the view edges; no prop footprint within ~350 px of centre; taking damage and walking to `(430,-540)` consumes/re-arms the Health pad with a 15 s timer; `Ammo_Pistol` pad refills 24 Pistol rounds.
