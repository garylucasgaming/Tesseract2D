# Doomlike Template Credits

Template 29 ships only CC0 assets. License copies are bundled under `Licenses/`.

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Tiny Dungeon | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/doom_walls.png` (tiles 0037, 0057, 0040, 0032, tinted), `Content/Assets/Textures/doom_sprites.png` (tiles 0110 imp, 0084 cultist, 0108 brute, 0115 medkit, 0101 ammo, 0033 exit_switch door) |
| Kenney Fonts | Kenney | CC0 | kenney.nl | `Content/Assets/Fonts/Kenney Future.ttf` |
| Doomlike wall atlas and billboard sheet | Template-authored | CC0 | Derived from Kenney Tiny Dungeon CC0 tiles (exact tiles above) | `Content/Assets/Textures/doom_walls.png`, `Content/Assets/Textures/doom_sprites.png`, `Content/Assets/Spritesheets/doom_sprites.sprsheet` |
| Doomlike surface atlas (`doom_surfaces.png`: FloorGrate, FloorConcrete, CeilingPanel, CeilingGrate) | Template-authored | CC0 | Original pixel art in `Content/Assets/PixelArt/doom_surfaces.pxgrid.yaml`; palette sampled from `doom_walls.png` | `Content/Assets/Textures/doom_surfaces.png`, `Content/Assets/PixelArt/doom_surfaces.pxgrid.yaml` |
| Doomlike fireball and player-shot billboard slices | Template-authored | CC0 | Original artwork for this template (`doom_sprites.png` slices 6 and 7) | `Content/Assets/Textures/doom_sprites.png` (`fireball`, `player_shot` slices) |
| Doomlike UI panel, accent, crosshair, and blaster overlay | Template-authored | CC0 | Original artwork for this template | `Content/Assets/Textures/ui_panel.png`, `Content/Assets/Textures/ui_accent.png`, `Content/Assets/Textures/crosshair.png`, `Content/Assets/Textures/weapon_blaster.png` |
| Doomlike audio (SFX + ambient loop) | Template-authored | CC0 | Synthesized for this template | `Content/Assets/Audio/sfx_shot.wav`, `sfx_hit.wav`, `sfx_enemy_die.wav`, `sfx_player_hurt.wav`, `sfx_pickup.wav`, `sfx_exit.wav`, `sfx_denied.wav`, `sfx_win.wav`, `sfx_lose.wav`, `sfx_enemy_alert.wav`, `sfx_fireball.wav`, `music_engine_loop.wav` |

The Kenney packs were verified CC0 against the bundled `License.txt` files at import time. The synthesized audio is an original work dedicated to the public domain under CC0 (see `Licenses/doomlike-synthesized-audio_CC0.txt`), and the derived wall/sprite sheets, UI panel, crosshair, blaster overlay, and supporting asset metadata are dedicated under CC0 (see `Licenses/doomlike-derived-assets_CC0.txt`).

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.
