# CardRoguelite Template Credits

Template 28 ships only CC0 assets. License copies are bundled under `Licenses/`.

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Micro Roguelike | Kenney | CC0 | kenney.nl | Source tiles for `Content/Assets/Textures/actors.png`, `Content/Assets/Textures/cards_art.png` |
| Pixel UI Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/ui_panel.png` |
| Kenney Fonts | Kenney | CC0 | kenney.nl | `Content/Assets/Fonts/Kenney Blocks.ttf`, `Content/Assets/Fonts/Kenney Future.ttf` |
| CardRoguelite actors and card art strips | Template-authored | CC0 | Derived from Kenney Micro Roguelike CC0 tiles | `Content/Assets/Textures/actors.png`, `Content/Assets/Textures/cards_art.png`, `Content/Assets/Spritesheets/actors.sprsheet`, `Content/Assets/Spritesheets/cards_art.sprsheet` |
| CardRoguelite generated UI textures | Template-authored | CC0 | Original artwork for this template | `Content/Assets/Textures/ui_panel_title.png`, `ui_panel_map.png`, `ui_panel_reward.png`, `ui_panel_result.png`, `ui_button.png`, `ui_button_hover.png`, `ui_button_small.png`, `ui_node.png`, `card_frame.png`, `ui_dropzone.png`, `ui_hp_bar_bg.png`, `ui_hp_fill.png`, `ui_shield_icon.png`, `ui_energy_orb.png`, `boss_aura.png`, `battle_bg.png` |
| CardRoguelite audio (SFX and music) | Template-authored | CC0 | Synthesized for this template | `Content/Assets/Audio/sfx_click.wav`, `sfx_card_draw.wav`, `sfx_card_play.wav`, `sfx_hit.wav`, `sfx_block.wav`, `sfx_enemy_hit.wav`, `sfx_heal.wav`, `sfx_win.wav`, `sfx_lose.wav`, `music_loop.wav` |

The Kenney packs were verified CC0 against the bundled `License.txt` files at import time. The synthesized audio is an original work dedicated to the public domain under CC0 (see `Licenses/cardroguelite-synthesized-audio_CC0.txt`), and the derived actor and card-art strips, generated UI textures, and supporting spritesheet metadata are dedicated under CC0 (see `Licenses/cardroguelite-generated-assets_CC0.txt`).

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.
