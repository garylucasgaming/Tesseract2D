# IsoTactics Template Credits

Template 27 ships only CC0 assets. License copies are bundled under `Licenses/`.

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Sketch Town (1.0) | Kenney | CC0 | kenney.nl | Cropped tiles in `Content/Assets/Textures/`: `prop_tree.png`, `prop_trees.png`, `prop_rocks.png`, `prop_arch.png`, `prop_wall.png`, `prop_tower.png` |
| Kenney Fonts | Kenney | CC0 | kenney.nl | `Content/Assets/Fonts/Kenney Future.ttf`, `Content/Assets/Fonts/Kenney Blocks.ttf` |
| IsoTactics generated art | Tesseract2D template | CC0 | Original artwork for this template | `Content/Assets/Textures/iso_tiles.png`, `units.png`, `portraits.png`, `fx_white.png`, `fx_ring.png`, `water_glint.png`, `ui_*.png`; matching `Content/Assets/Spritesheets/*.sprsheet` |
| IsoTactics shaders | Tesseract2D template | CC0 | Original HLSL for the built-in `ShaderComponent` pipeline | `Content/Assets/Effects/fog_of_war.fx`, `water_shimmer.fx`, `selection_pulse.fx` |
| IsoTactics synthesized audio | Tesseract2D template | CC0 | Synthesized for this template | `Content/Assets/Audio/music_loop.wav`, `sfx_select.wav`, `sfx_move.wav`, `sfx_slash.wav`, `sfx_arrow.wav`, `sfx_fire.wav`, `sfx_hit.wav`, `sfx_death.wav`, `sfx_turn.wav`, `sfx_victory.wav`, `sfx_defeat.wav` |

The Kenney packs were verified CC0 against the bundled `License.txt` files at import time. The prop sprites are alpha-bbox crops of Kenney's `_N` single-tile PNGs; the remaining art, shaders and audio are original work dedicated to the public domain under CC0 (see `Licenses/isotactics-generated-assets_CC0.txt` and `Licenses/isotactics-synthesized-audio_CC0.txt`).

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.
