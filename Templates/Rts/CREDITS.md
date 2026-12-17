# Rts Template Credits

Template 32 ships only CC0 assets. License copies are bundled under `Licenses/`.

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Tiny Town | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/rts_tiles.png` (grass/dirt/stone tiles), `Content/Assets/Textures/buildings.png` (building composites) |
| Micro Roguelike | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/units.png` (unit/crystal strip), `Content/Assets/Textures/rts_tiles.png` (water + crystal tiles), `Content/Assets/Textures/buildings.png` (tent/props) |
| Pixel UI Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/ui_panel.png`, `Content/Assets/Textures/ui_button.png`, `Content/Assets/Textures/ui_button_pressed.png` |
| Kenney Fonts | Kenney | CC0 | kenney.nl | `Content/Assets/Fonts/Kenney Future.ttf`, `Content/Assets/Fonts/Kenney Future Narrow.ttf`, `Content/Assets/Fonts/Kenney Blocks.ttf` |
| Input Prompts Pixel 1-Bit | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/input_prompts.png`, `Content/Assets/Spritesheets/input_prompts.sprsheet` |
| Rts derived assets | Template-authored | CC0 | Derived from Kenney CC0 tiles / generated for this template | `Content/Assets/Textures/minimap_bg.png`, `water_overlay.png`, `ui_dim.png`, `ui_white.png`, `fx_white.png`, `minimap_dot.png`, `minimap_frame.png`, `hud_panel_resource.png`, `hud_panel_wave.png`, `hud_panel_selection.png`, `hud_panel_command.png`, `hud_panel_legend.png`, `hud_panel_end.png`, `hud_panel_toast.png`, `hud_panel_placement.png`, `hud_minimap_header.png`, `hud_minimap_footer.png`, `hud_btn_build.png`, `hud_btn_stop.png`, `hud_btn_worker.png`, `hud_btn_soldier.png`, `hud_btn_archer.png`, `Content/Assets/Spritesheets/rts_tiles.sprsheet`, `units.sprsheet`, `buildings.sprsheet`, `Content/Assets/Effects/crystal_pulse.fx`, `water_sparkle.fx`, `fog_of_war.fx` |
| Rts audio (SFX + looping music) | Template-authored | CC0 | Synthesized for this template | `Content/Assets/Audio/sfx_select.wav`, `sfx_denied.wav`, `sfx_harvest.wav`, `sfx_deposit.wav`, `sfx_build.wav`, `sfx_buildcomplete.wav`, `sfx_train.wav`, `sfx_place.wav`, `sfx_hit.wav`, `sfx_death.wav`, `sfx_wavehorn.wav`, `music_loop.wav` |

The Kenney packs were verified CC0 against the bundled `License.txt` files at import time. All audio in this template is original synthesized CC0 work (the third-party audio packs were not imported because their local folders carry no license file); see `Licenses/rts-synthesized-audio_CC0.txt`. Derived/generated art and metadata are dedicated under `Licenses/rts-derived-assets_CC0.txt`.

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.
