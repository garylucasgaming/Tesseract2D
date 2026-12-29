# 30 â€” Licensing & Credits

Status: **Active (first templates shipped, 2026-12-15).** Single source of truth for third-party credits (assets and libraries) for shipped templates; per-template shipped asset copies live at `Templates/Platformer/CREDITS.md`, `Templates/TopDownRpg/CREDITS.md`, `Templates/IsoTactics/CREDITS.md` and `Templates/Survival/CREDITS.md` (mirroring the Â§3 rows for that template). Maintained from day one of template work: every asset import records a row here before it lands in a template project.

## 1. Policy

- **Assets: CC0 only.** Kenney packs preferred; other CC0 sources allowed when Kenney has no fit (e.g. the local audio packs). Every pack is verified against its license file/source page **at import time** â€” never trust a filename or a memory.
- CC0 legally requires no attribution, but we credit anyway (source of truth: this doc; shipped copies: Â§4).
- **Libraries:** name, version, license, upstream URL â€” read from `*.csproj` / `Directory.Build.props` / lockfiles when this doc is implemented; do not transcribe from memory.
- Any non-CC0 asset or copyleft library is a policy violation for shipped templates â€” stop and decide before committing.

## 2. Library credits (fill at implementation; verify from csproj refs)

| Library | Version | License | Upstream | Used by |
|---|---|---|---|---|
| MonoGame (DesktopGL) | pinned per `global.json` build | verify | monogame.net | Engine, all templates |
| Aether.Physics2D | `2.2.0` ([../00-status-and-scope.md](../00-status-and-scope.md) Â§1) | verify | github.com/tainicom/Aether.Physics2D | Physics, templates 25-29 |
| Photino (editor host) | verify | verify | github.com/standard-software/Photino | Editor only |
| React / frontend toolchain | verify | verify | react.dev | Editor only |
| YAML serializer | verify (package name + license) | verify | â€” | Serialization, all templates |
| xUnit | verify | verify | xunit.net | Test suites (not shipped) |

Add every `PackageReference` that ends up in a shipped template's binaries â€” the table must cover the full dependency closure of `Templates/` builds. Shipped template `CREDITS.md` files point to the repository root `README.md` for the engine dependency list while this table is filled in.

## 3. Asset credits (CC0)

| Pack | Author | License | Source | Used in |
|---|---|---|---|---|
| kenney_pixel-platformer | Kenney | CC0 | kenney.nl | ~~25 Platformer~~ (removed 2026-12-17 — Plan 34 migration replaced the art; see SunnyLand/GothicVania rows below) |
| kenney_pixel-ui-pack | Kenney | CC0 | kenney.nl | 28, 32 RTS, 33 Survival (~~25~~ removed 2026-12-17) |
| kenney_input-prompts-pixel-1-bit | Kenney | CC0 | kenney.nl | 32 RTS (~~25~~ removed 2026-12-17) |
| kenney_kenney-fonts | Kenney | CC0 | kenney.nl | all |
| kenney_tiny-town | Kenney | CC0 | kenney.nl | 26 RPG, 32 RTS, 33 Survival |
| kenney_tiny-dungeon | Kenney | CC0 | kenney.nl | 26 RPG, 29 Doom-like, 33 Survival |
| kenney_micro-roguelike | Kenney | CC0 | kenney.nl | 28 Card, 32 RTS, 33 Survival |
| kenney_1-bit-pack | Kenney | CC0 | kenney.nl | 25 |
| kenney_sketch-town | Kenney | CC0 | kenney.nl | 27 Iso Tactical |
| IsoTactics generated art (tiles, unit sprites, portraits, UI, FX, shader sources) | Tesseract2D template | CC0 | template-authored (original artwork; prop crops derived from Kenney Sketch Town) | 27 Iso Tactical |
| 400 Sounds Pack | Chequered Ink | CC0 â€” **verify at import** | local `D:\GameDevelopment\MyAssets\free assets\audio\` | all |
| ~~Free Music Pack (1-50)~~ | Clement Panchout | **NOT CC0** — CC BY 4.0; excluded, must not ship | local `D:\GameDevelopment\MyAssets\free assets\audio\` | none (removed from Survival 2026-12-17) |
| TopDownRpg hero animation strip | Tesseract2D template | CC0 | template-authored (derived from Kenney Tiny Dungeon cell 88) | 26 RPG |
| TopDownRpg combat FX strip (`combat_fx.png`) | Tesseract2D template | CC0 | template-authored (original artwork) | 26 RPG |
| TopDownRpg UI panel (`ui_panel.png`) | Tesseract2D template | CC0 | template-authored (original artwork) | 26 RPG |
| TopDownRpg synthesized audio (`sfx_*.wav`) | Tesseract2D template | CC0 | template-authored (synthesized) | 26 RPG |
| IsoTactics synthesized audio (`music_loop.wav`, `sfx_*.wav`) | Tesseract2D template | CC0 | template-authored (synthesized) | 27 Iso Tactical |
| Doomlike wall atlas and billboard sheet (`doom_walls.png`, `doom_sprites.png`, `doom_sprites.sprsheet`) | Kaylousberg (KayKit) + Tesseract2D template | CC0 | KayKit Dungeon 1.1 / Skeletons 1.1 / Character Animations 1.1 CC0 packs, offline BakeKit face-on bake (plan 34 §3.3; atlas cells 0-2 of the sprite sheet and all wall cells; per-sprite mapping in `Templates/Doomlike/Licenses/kaykit-baked-assets_license.md`); atlas assembly, `.sprsheet` metadata, fireball/player_shot slices, and the remaining medkit/ammo/exit_switch billboard slices template-authored / Kenney Tiny Dungeon CC0 | 29 Doom-like |
| Doomlike UI panel, accent, crosshair, and blaster overlay (`ui_panel.png`, `ui_accent.png`, `crosshair.png`, `weapon_blaster.png`) | Tesseract2D template | CC0 | template-authored (original artwork) | 29 Doom-like |
| Doomlike surface atlas (`doom_surfaces.png`: FloorGrate, FloorConcrete, CeilingPanel, CeilingGrate) | Tesseract2D template | CC0 | template-authored pixel art in `Templates/Doomlike/Content/Assets/PixelArt/doom_surfaces.pxgrid.yaml`, palette sampled from the `doom_walls.png` CC0 tiles | 29 Doom-like |
| Doomlike synthesized audio (`sfx_*.wav`, `music_engine_loop.wav`) | Tesseract2D template | CC0 | template-authored (synthesized) | 29 Doom-like |
| CardRoguelite actors/card-art strips (`actors.png`, `cards_art.png`) | Tesseract2D template | CC0 | template-authored (derived from Kenney Micro Roguelike tiles) | 28 Card |
| CardRoguelite generated UI textures (`card_frame`, `ui_dropzone`, `ui_node`, `boss_aura`, `battle_bg`) | Tesseract2D template | CC0 | template-authored (original artwork) | 28 Card |
| CardRoguelite synthesized audio (`sfx_*.wav`, `music_loop.wav`) | Tesseract2D template | CC0 | template-authored (synthesized) | 28 Card |
| Survival derived atlas sheets (`terrain_tiles.png`, `units.png`, `nodes.png`, `icons.png` and `.sprsheet` metadata) | Tesseract2D template | CC0 | template-authored (derived from Kenney Tiny Town / Tiny Dungeon / Micro Roguelike tiles; enemy cells scaled 2x; recolored variants) | 33 Survival |
| Survival UI cursor (`ui_cursor.png`) | Tesseract2D template | CC0 | template-authored (original artwork) | 33 Survival |
| Survival modern HUD panel textures (`ui_hud_*.png`) | Tesseract2D template | CC0 | template-authored (original artwork) | 33 Survival |
| Survival audio imports (`sfx_*.wav`, `music_world.wav`) | Chequered Ink (SFX) / Cleyton Kauffman "Exploration Theme" (music) | CC0 (verified against official publisher pages 2026-12-17) | SFX from `400 Sounds Pack` (evidence: chequered.ink/400-sounds-pack); music replaced 2026-12-17 — old Panchout track was CC BY 4.0, mislabeled CC0, no longer ships; provenance + hashes in `Templates/Survival/Licenses/audio-packs_CC0.txt` | 33 Survival |
| Rts derived assets (`rts_tiles.png`, `units.png`, `buildings.png`, `minimap_bg.png`, `water_overlay.png`, UI/minimap helper textures, `.sprsheet`s, `.fx` effects) | Tesseract2D template | CC0 | template-authored / derived from Kenney Tiny Town + Micro Roguelike CC0 tiles | 32 RTS |
| Rts synthesized audio (`sfx_*.wav`, `music_loop.wav`) | Tesseract2D template | CC0 | template-authored (synthesized; third-party audio packs not imported because local copies carry no license file) | 32 RTS |
| SunnyLand Forest (ansimuz) | Ansimuz | CC0 v1.0 Universal (itch "Asset license" field; embedded `public-license.pdf` = CC0; verified at import 2026-12-17) | https://ansimuz.itch.io/sunnyland-forest | 25 Platformer — levels 1–2 art family |
| GothicVania Cemetery (ansimuz) | Ansimuz | CC0 v1.0 Universal (itch "Asset license" field; embedded `public-license.pdf` = CC0; verified at import 2026-12-17). ⚠ A ~6-year-old dev comment on the page said "USe in commercial projects, don't redistribute or sell the assets"; the current formal declarations (itch metadata field + the CC0 `public-license.pdf` shipped inside the current archive) supersede it. Shipping inside templates is redistribution, so both statements are recorded here and in `Templates/Platformer/Licenses/plan34-migration_PROVENANCE.md` §2. | https://ansimuz.itch.io/gothicvania-cemetery | 25 Platformer — dark third-level art family |
| Platformer derived sheets (repainted `tilemap_packed.png`, `characters_packed.png`, `player.png`, `gothicplayer.png`, `gothic_enemies.png`, `platform_2..5.png`, `water_shimmer.png`, `ui_panel*.png` + `.sprsheet`/`.animtree` metadata) | Tesseract2D template | CC0 | template-authored derivations from the SunnyLand Forest + GothicVania Cemetery CC0 sources above (16→18 px tile resample, 24 px actor cells, full mapping in `Templates/Platformer/Licenses/plan34-migration_PROVENANCE.md` §3) | 25 Platformer |
| Platformer prop copies (`sunny_tree.png`, `sunny_rock.png`, `sunny_mushroom_*.png`, `sunny_plant.png`, `gothic_statue.png`, `gothic_tree2.png`, `gothic_bush_large.png`, `gothic_stone1.png`) | Ansimuz | CC0 (same packs as above) | as above | 25 Platformer |

Local library root: `D:\GameDevelopment\MyAssets\free assets\` (kenney\, audio\). Keep imported copies inside each template's `Content/Assets/` â€” templates must be self-contained.

Per-template derivation and file-mapping records live in each template's `Licenses/` directory (for example, [Doomlike](../../Templates/Doomlike/Licenses/) — per-pack sources, CC0 statements, retrieval dates, archive hashes and role mapping).

## 4. Where credits ship

- **Repo root `THIRD-PARTY-NOTICES.md`** â€” libraries table (Â§2) rendered to file; linked from the README.
- **`Templates/<Name>/CREDITS.md`** â€” per-template asset credits (Â§3 rows for that template); generated from this doc, never hand-edited. Present for `Templates/Platformer/` (template 25), `Templates/TopDownRpg/` (template 26), `Templates/IsoTactics/` (template 27), `Templates/CardRoguelite/` (template 28), `Templates/Doomlike/` (template 29), `Templates/Rts/` (template 32) and `Templates/Survival/` (template 33). Rts license copies live under `Templates/Rts/Licenses/` (`kenney_tiny-town_License.txt`, `kenney_micro-roguelike_License.txt`, `kenney_pixel-ui-pack_License.txt`, `kenney_kenney-fonts_License.txt`, `kenney_input-prompts-pixel-1-bit_License.txt`, `rts-derived-assets_CC0.txt`, `rts-synthesized-audio_CC0.txt`). Survival license copies live under `Templates/Survival/Licenses/` (`kenney_tiny-town_License.txt`, `kenney_tiny-dungeon_License.txt`, `kenney_micro-roguelike_License.txt`, `kenney_pixel-ui-pack_License.txt`, `kenney_kenney-fonts_License.txt`, `audio-packs_CC0.txt`, `survival-derived-assets_CC0.txt`, `survival-synthesized-audio_CC0.txt`). IsoTactics license copies live under `Templates/IsoTactics/Licenses/` (`kenney_sketch-town_License.txt`, `kenney_kenney-fonts_License.txt`, `isotactics-generated-assets_CC0.txt`, `isotactics-synthesized-audio_CC0.txt`). Shipped license copies for Doomlike live under `Templates/Doomlike/Licenses/` (`kenney_tiny-dungeon_License.txt`, `kenney_kenney-fonts_License.txt`, `doomlike-derived-assets_CC0.txt`, `doomlike-synthesized-audio_CC0.txt`). CardRoguelite license copies live under `Templates/CardRoguelite/Licenses/` (`kenney_micro-roguelike_License.txt`, `kenney_pixel-ui-pack_License.txt`, `kenney_kenney-fonts_License.txt`, `cardroguelite-generated-assets_CC0.txt`, `cardroguelite-synthesized-audio_CC0.txt`).
- Optional editor About-panel mention â€” out of Alpha scope; revisit at release packaging ([../24-release-workflow.md](../24-release-workflow.md)).

## 5. Import checklist (per asset import, agent or human)

1. License file present / source page checked â†’ still CC0? Record the row here.
2. Assets copied into the template's `Content/Assets/`, no stray licenses renamed.
3. `CREDITS.md` regenerated for that template.
4. Template ships only credited assets â€” a template with uncredited assets fails its done criteria (see each template doc Â§8).

## See also

[../00-status-and-scope.md](../00-status-and-scope.md) · [../09-build-and-content.md](../09-build-and-content.md) · [../24-release-workflow.md](../24-release-workflow.md) · [Platformer](../../Templates/Platformer/) · [TopDownRpg](../../Templates/TopDownRpg/) · [IsoTactics](../../Templates/IsoTactics/) · [CardRoguelite](../../Templates/CardRoguelite/) · [Doomlike](../../Templates/Doomlike/)


