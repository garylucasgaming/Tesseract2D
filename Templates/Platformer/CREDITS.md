# Platformer Template Credits

Template 25 ships only CC0 assets. License copies are bundled under `Licenses/`.

## Assets

| Asset | Author | License | Source | Files used |
|---|---|---|---|---|
| Pixel Platformer (1.2) | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/tilemap_packed.png`, `characters_packed.png`, `backgrounds_packed.png`, `platform_2.png`..`platform_5.png` (derived strips from tile 110) |
| Pixel UI Pack | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/ui_pack.png`, `ui_panel.png`, `ui_panel_title.png`, `ui_panel_win.png`, `ui_panel_lose.png` |
| Input Prompts Pixel 1-Bit (1.1) | Kenney | CC0 | kenney.nl | `Content/Assets/Textures/prompts.png` |
| Kenney Fonts | Kenney | CC0 | kenney.nl | `Content/Assets/Fonts/Kenney Pixel.ttf` |
| Platformer audio (SFX + music loop) | Template-authored | CC0 | Synthesized for this template | `Content/Assets/Audio/sfx_*.wav`, `Content/Assets/Audio/music_loop.wav` |
| Platformer player animation frames + water shimmer mask | Template-authored | CC0 | Derived from Kenney Pixel Platformer cell 0 / solid mask | `Content/Assets/Textures/player.png`, `Content/Assets/Textures/water_shimmer.png` |
| Platformer sprite shader sources | Template-authored | CC0 | Original HLSL for this template (built-in ShaderComponent pipeline) | `Content/Assets/Effects/hero_aura.fx`, `shimmer.fx`, `water_wave.fx`, `torch_flicker.fx` |

All four Kenney packs were verified CC0 against the bundled `License.txt` files at import time. The synthesized audio is an original work dedicated to the public domain under CC0 (see `Licenses/platformer-synthesized-audio_CC0.txt`).

## Engine libraries

The template is built on Tesseract2D's engine stack: MonoGame Framework (DesktopGL), Aether.Physics2D 2.2.0, YamlDotNet, Tommy, and NLua. See the repository root `README.md` for the full engine dependency list.
