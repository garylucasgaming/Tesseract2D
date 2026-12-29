# ArenaShooter Template Credits

The ArenaShooter template ships only CC0 assets. License copies and source notes are bundled under [`Licenses/`](Licenses/).

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Desert Shooter Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/players.png`, `enemies.png` (packed 4x4 24px sheets copied unmodified), `weapons.png`, `projectiles.png`, `desert_tiles.png` (the pack's `PNG/Tiles/Tilemap/tilemap_packed.png` copied unmodified, 288x208 = 18x13 cells of 16px, bound to the Arena `Floor` + `Walls` tilemap layers) |
| Tiny Town Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/arena_tiles.png` (16px derived atlas: `pad_spawn`/`pad_pickup` drawn procedurally; spare `floor_grass`/`floor_grass_tuft`/`wall_brick` cells cut from Tiny Town tiles 0/1/60, only the pad slices are referenced by the four `Dress_Pad_*` scene entities), `props.png` (7 spare 16px accent tiles recomposed from Tiny Town tiles 16/4/5/7/29/17/31; not referenced by any scene) |
| Crosshair Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/crosshair.png` (`PNG/Light/crosshair-010.png` copied unmodified, 64x64) |
| Pixel UI Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/ui.png` (48x48 nine-slice panels from `9-Slice/Colored/blue.png` and `grey.png`) |
| Particle Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/particles/*.png` (muzzle_01, spark_01, smoke_01, circle_01, dirt_01, fire_01 downscaled 512->128), `pickups.png` upgrade cells (fire_01/circle_01 downscaled 24px, tinted) |
| ArenaShooter upgrade glow icons / atlas arrangement | Template-authored | CC0 | Derived (see license note) | tint of Particle Pack art in `pickups.png`; all `.sprsheet` files |
| ArenaShooter synthesized sfx | Template-authored | CC0 | Generated (see license note) | all thirteen `Content/Assets/Audio/sfx_*.wav` (procedurally synthesized, no third-party source material; replaces the former Kenney Desert Shooter Pack `.ogg` clips so sfx compile to SoundEffect XNBs) |

The Kenney packs were verified CC0 against their bundled `License.txt` files at import time and copied under `Licenses/` ([Desert Shooter Pack](Licenses/kenney_desert-shooter-pack_License.txt), [Tiny Town Pack](Licenses/kenney_tiny-town_License.txt), [Crosshair Pack](Licenses/kenney_crosshair-pack_License.txt), [Pixel UI Pack](Licenses/kenney_pixel-ui-pack_License.txt), [Particle Pack](Licenses/kenney_particle-pack_License.txt)). The derived atlases (including the procedural spawn/pickup pads), downscaled/tinted emitter textures and spritesheet metadata are dedicated under CC0 (see [arenashooter-derived-assets_CC0.txt](Licenses/arenashooter-derived-assets_CC0.txt)), and the synthesized audio provenance/mapping is recorded in [arenashooter-synthesized-audio_CC0.txt](Licenses/arenashooter-synthesized-audio_CC0.txt).

## Derived spritesheets

- `Content/Assets/Spritesheets/players.sprsheet` — 4x4 grid of 24px cells (four soldier color variants x idle/move_1/move_2/dead).
- `Content/Assets/Spritesheets/enemies.sprsheet` — 4x4 grid of 24px cells (crawler/skitterer/bomber/bruiser, 4 walk frames each).
- `Content/Assets/Spritesheets/weapons.sprsheet` — 4x3 grid of 24px cells (pistol/smg/shotgun icons + alts, heart, bullet, crosshairs).
- `Content/Assets/Spritesheets/projectiles.sprsheet` — single 24px `bullet` slice.
- `Content/Assets/Spritesheets/pickups.sprsheet` — 4x2 grid of 24px cells (health, ammo, weapon grants, upgrade glow icons).
- `Content/Assets/Spritesheets/desert_tiles.sprsheet` — 18x13 grid of 16px cells over the full unmodified Desert Shooter Pack `tilemap_packed.png` (`desert_tiles.png`); named slices document the cells the Arena maps use (`floor_plain` 19 = (1,1), wall panel cells 51/52/53, 69/70/71, 87/88/89), every cell stays addressable for Tile Paint mode.
- `Content/Assets/Spritesheets/arena_tiles.sprsheet` — 4x3 grid of 16px cells over `arena_tiles.png` (pads + spare Tiny Town ground/wall cells; only `pad_spawn` 4 and `pad_pickup` 5 are referenced by the `Dress_Pad_*` entities).
- `Content/Assets/Spritesheets/props.sprsheet` — 4x2 grid of 16x16 cells (tree_small, tree_round, bush_round, bush_small, mushrooms, sprout, bush_tall; recomposed from the Tiny Town Pack tilemap; unused spare sheet).
- `Content/Assets/Spritesheets/crosshair.sprsheet` — single 64x64 cell (`crosshair` 0) over the Kenney Crosshair Pack `crosshair-010` sprite.
- `Content/Assets/Spritesheets/ui.sprsheet` — 2x1 grid of 48px cells (nine-slice `panel`, `panel_dark`).
- `Content/Assets/Spritesheets/particles.sprsheet` — 2x3 grid of 128px cells (muzzle_flash, spark, smoke_puff, flash_circle, dust, fire). For `ParticleEmitterComponent.TexturePath`, use the individual textures under `Textures/particles/` instead of this atlas.

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.
