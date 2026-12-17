# Survival Template Credits

The Survival template ships only CC0 assets. License copies and source notes are bundled under [`Licenses/`](Licenses/).

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Tiny Town | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/terrain_tiles.png`, `nodes.png`, `icons.png` (frames derived from pack tiles; water/lava/rock/metal/berry variants recolored) |
| Tiny Dungeon | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/terrain_tiles.png`, `units.png`, `icons.png` (frames derived from pack tiles; ore/tool variants recolored) |
| Micro Roguelike | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/units.png` (enemy frames, 8x8 cells scaled 2x to 16x16), `nodes.png`, `icons.png` (props scaled 2x) |
| Pixel UI Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/ui_panel.png` (48x48 panel from 9-Slice/Ancient/brown.png) |
| Kenney Fonts | Kenney | CC0 | kenney.nl | `Content/Assets/Fonts/Kenney Future.ttf`, `Kenney Future Narrow.ttf`, `Kenney Blocks.ttf`, `defaultFont.ttf` (Kenney Future copy for ListBox item labels) |
| Survival UI cursor | Template-authored | CC0 | Original artwork for this template | `Content/Assets/Textures/ui_cursor.png` |
| Survival HUD panels | Template-authored | CC0 | Original artwork for this template | `Content/Assets/Textures/ui_hud_*.png` |
| Survival 400 Sounds Pack (SFX) | Chequered Ink | CC0 | "400 Sounds Pack" (no bundled license file; see source note) | `Content/Assets/Audio/sfx_chop.wav`, `sfx_mine.wav`, `sfx_craft.wav`, `sfx_build.wav`, `sfx_levelup.wav`, `sfx_combat.wav`, `sfx_hurt.wav`, `sfx_pickup.wav` |
| Survival Free Music Pack (1-50) | Clement Panchout | CC0 | "Free Music Pack (1-50)" - `[CINEMATIC Upbeat Jazzy Ambient] Tiny World Insects (Layer Exploration).wav` (no bundled license file; see source note) | `Content/Assets/Audio/music_world.wav` |

## Derived spritesheets

- `Content/Assets/Spritesheets/terrain_tiles.sprsheet` â€” 8x8 grid of 16x16 tiles (64 named slices: grass/dirt/sand/stone/water/rock/cave/lava/ore/planks/fences/walls etc.).
- `Content/Assets/Spritesheets/units.sprsheet` â€” 4x2 grid of 16x16 cells (player, cave_crawler, deep_stalker, raider plus alt variants).
- `Content/Assets/Spritesheets/nodes.sprsheet` â€” 4x2 grid of 16x16 cells (tree, stone_outcrop, fiber_bush, berry_bush, copper_vein, iron_vein, mushroom, campfire).
- `Content/Assets/Spritesheets/icons.sprsheet` â€” 8x4 grid of 16x16 cells (resource, tool-tier, building and prop icons).
- `Content/Assets/Spritesheets/ui_panel.sprsheet` â€” single 48x48 `panel` slice.

The five Kenney packs were verified CC0 against their bundled `License.txt` files at import time and copied under `Licenses/` ([Tiny Town](Licenses/kenney_tiny-town_License.txt), [Tiny Dungeon](Licenses/kenney_tiny-dungeon_License.txt), [Micro Roguelike](Licenses/kenney_micro-roguelike_License.txt), [Pixel UI Pack](Licenses/kenney_pixel-ui-pack_License.txt), [Kenney Fonts](Licenses/kenney_kenney-fonts_License.txt)). The two audio pack folders contained no bundled license/readme files; provenance, source paths and CC0 notes are recorded in [audio-packs_CC0.txt](Licenses/audio-packs_CC0.txt). The template-authored cursor, derived frames, atlas arrangements and spritesheet metadata are dedicated under CC0 (see [survival-derived-assets_CC0.txt](Licenses/survival-derived-assets_CC0.txt)), and the template audio set is dedicated under CC0 in [survival-synthesized-audio_CC0.txt](Licenses/survival-synthesized-audio_CC0.txt).

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.




