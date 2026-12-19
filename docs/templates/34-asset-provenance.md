# Plan 34 — Asset Pack Provenance Staging Record

**Retrieval date:** 2026-12-17
**Staging location:** `D:\Temp\opencode\plan34-packs\` (NOT in the repo)
**Method:** Official itch.io / kaylousberg.com pages only. $0 "name your own price" packs were obtained via itch.io's official `/download_url` → `/file/<upload_id>` endpoints on the official pages; no mirrors were used. SHA-256 computed locally on each archive.
**License policy check:** Plan 34 (`docs/34-template-asset-upgrade-plan.md` §License policy) requires Free CC0 only. Every pack below was verified against the official page statement AND, where available, the license file embedded in the archive.

---

## 1. Ninja Adventure (TopDownRpg primary — plan §3.1, §4.3)

- **Official URL:** https://pixel-boy.itch.io/ninja-adventure-asset-pack
- **License statement (official page):** "They are released under the Creative Commons Zero (CC0) license. You can use any and all of the assets found in this package in your own games, even commercial ones. Attribution is not required but appreciated."
- **License statement (embedded `LICENSE.txt`):** Full "CC0 1.0 Universal" legal text, ending with links to `http://creativecommons.org/publicdomain/zero/1.0/`.
- **Retrieval:** DOWNLOADED.
  - `ninja-adventure\file-2-21032953.zip` ("Ninja Adventure - Asset Pack.zip") — 94,634,752 B — sha256 `ef3c0abcac9f3e124476a8d5ab0a525d69e59f6d2fdef5c621e8260f5c62d1eb` ← **primary archive**
  - `ninja-adventure\file-1-10222874.zip` ("Godot Project V4.zip") — 32,050,262 B — sha256 `1872e1a3bf2397047c382a5c3f6737de46c8f870fc192ff491111352850a2208` (demo project only)
  - `ninja-adventure\file-3-3772171.zip` ("Godot project V3 (old).zip") — 8,985,731 B — sha256 `c7a2d17db092554dabc35f2154f1783145d91bf54c5d35bd0dc1ef9a38a2865b` (demo project only)
- **Contents overview:** `Ninja Adventure - Asset Pack/` → Actor, Audio, Backgrounds, FX, Items, Tiles, UI, fonts, LICENSE.txt, example GIFs.
- **Template/role mapping:** TopDownRpg — actors, terrain, UI, portraits, fonts, music+SFX (single art family).

## 2. SunnyLand Forest (Platformer bright primary — plan §3.2)

- **Official URL:** https://ansimuz.itch.io/sunnyland-forest
- **License statement (itch metadata field):** "Asset license: Creative Commons Zero v1.0 Universal"
- **License statement (embedded `public-license.pdf`):** "All assets included in this package are licensed under the Creative Commons Zero (CC0) license, which means you can use them freely in any project, whether personal or commercial, without the n[eed for attribution]."
- **Retrieval:** DOWNLOADED.
  - `sunnyland-forest\file-1-16858604.zip` ("Sunny-land-forest-files.zip") — 3,791,236 B — sha256 `aad985f40dcd1ba808b1cc9fd6c4fac2d87f8f42b8bc4c8eb0e3ea59b54d9ff8` ← **primary archive**
  - Godot/Phaser demo projects also downloaded (file-2 61 MB Godot, file-4 10 MB Godot project, file-3 demo-slf, file-5 Phaser) — auxiliary only.
- **Contents overview:** `Sunny-land-forest-files/` → Assets (spritesheets, tiles), Looking-for-more.pdf, public-license.pdf.
- **Template/role mapping:** Platformer — levels 1–2 bright forest art family.

## 3. GothicVania Cemetery (Platformer dark third level — plan §3.2)

- **Official URL:** https://ansimuz.itch.io/gothicvania-cemetery
- **License statement (itch metadata field):** "Asset license: Creative Commons Zero v1.0 Universal"
- **License statement (embedded `public-license.pdf`):** "All assets included in this package are licensed under the Creative Commons Zero (CC0) license, which means you can use them freely in any project, whether personal or commercial, without the n[eed for attribution]."
- **Retrieval:** DOWNLOADED.
  - `gothicvania-cemetery\file-1-11518051.zip` ("gothicvania-cemetery-files.zip") — 5,906,237 B — sha256 `a4b907c63ca6ac3dc46f147547c62d91d7962cfbab28ec5b6054feac125bca40`
- **Contents overview:** `gothicvania-cemetery-files/` → Assets (animated actors, terrain, props, parallax backgrounds), public-license.pdf.
- **⚠ License discrepancy recorded:** A ~6-year-old dev comment on the page says "USe in commercial projects, don't redistribute or sell the assets." The CURRENT formal declarations (itch "Asset license" field = CC0 v1.0 Universal, and the CC0 `public-license.pdf` shipped inside the current archive) supersede it. Because shipping inside templates is redistribution, record this URL + both statements in `docs/templates/30-licensing-and-credits.md` at migration time.
- **Template/role mapping:** Platformer — third-level dark/cemetery art family.

## 4. KayKit Dungeon Pack (Doomlike primary — plan §3.3)

- **Official URL:** https://kaylousberg.itch.io/kaykit-dungeon-pack (also https://kaylousberg.com/game-assets/dungeon-pack)
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0) — http://creativecommons.org/publicdomain/zero/1.0/ — This content is free to use in personal, educational and commercial projects."
- **Retrieval:** DOWNLOADED.
  - `kaykit-dungeon\file-1-18356749.zip` ("Free 1.1") — 32,868,755 B — sha256 `6acb859d1aefae074f937d1e6f13656a7312b2bdb6d9f1232ebdade8d93d6a1c`
- **Contents overview:** `KayKit_Dungeon_Pack_1.1_FREE/` → Assets (walls, floors, props), Samples, Textures (single gradient atlas), contents.png, License.txt.
- **Template/role mapping:** Doomlike — pre-render source for walls/billboards/props/portraits.

## 5. KayKit Dungeon Remastered (Survival component — plan §3.4)

- **Official URL:** https://www.kaylousberg.com/game-assets/dungeon-remastered
- **License statement (official kaylousberg.com page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"
- **Retrieval:** **NOT FEASIBLE as a separate archive** — the page's "Get this pack on itch.io" link (https://kaylousberg.itch.io/kaykit-dungeon-remastered) now **redirects to the KayKit Dungeon Pack page** (§4 above); the itch `/purchase` endpoint for the remastered slug returns an empty page. The Dungeon Pack "Free 1.1" archive (§4) is the downloadable continuation of this pack and was verified separately. Treat "Dungeon Remastered" and "Dungeon Pack" as one artifact for provenance purposes.
- **Template/role mapping:** Survival — cave/interior terrain (merged into Dungeon Pack source).

## 6. KayKit Adventurers (Doomlike/Survival/RTS/IsoTactics characters — plan §3.3, §3.4, §3.6, §3.7)

- **Official URL:** https://kaylousberg.com/game-assets/characters-adventurers → downloads at https://kaylousberg.itch.io/kaykit-adventurers
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"; itch metadata "Asset license: Creative Commons Zero v1.0 Universal"
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0)".
- **Retrieval:** DOWNLOADED.
  - `kaykit-adventurers\file-1-15363167.zip` ("Free 2.0") — 13,024,345 B — sha256 `abe48f4763fba0896bab486ee9e6d08ca6b5b3884b9601f235c8847ae94dc479`
- **Contents overview:** `KayKit_Adventurers_2.0_FREE/` → Animations, Assets, Characters, Samples, Textures, License.txt.
- **Template/role mapping:** All pre-render families — playable characters + portraits.

## 7. KayKit Skeletons (enemy characters — plan §3.3, §3.6, §3.7)

- **Official URL:** https://kaylousberg.com/game-assets/characters-skeletons → https://kaylousberg.itch.io/kaykit-skeletons
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"; itch metadata CC0 v1.0 Universal.
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0)".
- **Retrieval:** DOWNLOADED.
  - `kaykit-skeletons\file-1-15363145.zip` ("Free 1.1") — 8,177,445 B — sha256 `21fbad59ee6cc1d7bed12d0e425acab8ebe564b8620bbc1d017aedb29dd8a3d2`
- **Contents overview:** `KayKit_Skeletons_1.1_FREE/` → Animations, assets, characters, samples, texture, License.txt.
- **Template/role mapping:** Pre-render families — enemy/raider visuals.

## 8. KayKit Character Animations (RTS/IsoTactics — plan §3.6, §3.7)

- **Official URL:** https://kaylousberg.com/game-assets/character-animations → https://kaylousberg.itch.io/kaykit-character-animations
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"; itch metadata CC0 v1.0 Universal.
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0)".
- **Retrieval:** DOWNLOADED (at $0; the purchase widget's $14.99 is a *suggested* price — itch accepted the $0 download).
  - `kaykit-character-animations\file-1-15799903.zip` ("Free 1.1") — 14,858,957 B — sha256 `65882f31f905ad2e953819648a59287cdeab8f623908d5ef701971d3758be20f`
- **Contents overview:** `KayKit_Character_Animations_1.1/` → Animations (per-category), Mannequin Character, License.txt.
- **Template/role mapping:** RTS/IsoTactics — directional animation baking source.

## 9. KayKit Forest Nature Pack (Survival terrain — plan §3.4, §3.7)

- **Official URL:** https://kaylousberg.com/game-assets/forest-nature-pack → https://kaylousberg.itch.io/kaykit-forest
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"; itch metadata CC0 v1.0 Universal.
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0)".
- **Retrieval:** DOWNLOADED.
  - `kaykit-forest\file-1-13520330.zip` ("Free") — 6,435,630 B — sha256 `2ee83e63bb7695f2d884ec27ddf6fce020789a452e7d5c5b0bbdfc4f6ea1fc8c`
- **Contents overview:** `KayKit_Forest_Nature_Pack_1.0_FREE/` → Assets (trees, terrain, rocks), Samples, Textures, License.txt.
- **Template/role mapping:** Survival surface terrain; IsoTactics terrain source.

## 10. KayKit Resource Bits (Survival/RTS resources — plan §3.4, §3.6)

- **Official URL:** https://kaylousberg.com/game-assets/resource-bits → https://kaylousberg.itch.io/resource-bits
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"; itch metadata CC0 v1.0 Universal.
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0)".
- **Retrieval:** DOWNLOADED.
  - `resource-bits\file-1-13266824.zip` ("Free") — 8,520,574 B — sha256 `7056f1310896a4612a67703fd6d5af389fcccdeb46df0a89e2322aa8e3bcfcf7`
- **Contents overview:** `KayKit_ResourceBits_1.0_FREE/` → Assets (ore, wood, crystals), Textures, License.txt.
- **Template/role mapping:** Survival gatherables; RTS resource nodes.

## 11. KayKit City Builder Bits (Survival buildings — plan §3.4)

- **Official URL:** https://kaylousberg.com/game-assets/city-builder-bits → https://kaylousberg.itch.io/city-builder-bits
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0 Licensed)"; itch metadata CC0 v1.0 Universal.
- **License statement (embedded `License.txt`):** "License: (Creative Commons Zero, CC0)".
- **Retrieval:** DOWNLOADED.
  - `city-builder-bits\file-1-8567487.zip` ("Free") — 4,881,740 B — sha256 `aff444e1d083ddac331be94ea4a7590e5604ef49715ae23df71cd2e9659bd33f`
- **Contents overview:** `KayKit_City_Builder_Bits_1.0_FREE/` → Assets (buildings, walls, props), contents.png, License.txt.
- **Template/role mapping:** Survival buildables/camp props.

## 12. KayKit Medieval Builder Pack (RTS primary — plan §3.6, §3.7)

- **Official URL:** https://kaylousberg.itch.io/kaykit-medieval-builder-pack
- **License statement (official page):** "Free for personal and commercial use, no attribution required. (CC0)"; FAQ: "Yes, all included game assets are public domain (Creative Commons Zero) licensed."
- **Retrieval:** DOWNLOADED.
  - `kaykit-medieval-builder\file-1-4289072.zip` ("KayKit Medieval Builder Pack 1.0.zip") — 15,532,826 B — sha256 `588d931b62a33d71bb114078f0a7c02309a97a25c51a47083cf077bd97edaa3e`
- **Contents overview:** root `License.txt`, `Models/` (objects + tiles), `Samples/`, KayKit brand resources.
- **Template/role mapping:** RTS buildings/walls/terrain; IsoTactics terrain source.

## 13. Classic Dark Fantasy RPG UI Kit (CardRoguelite UI primary — plan §3.5, §4.1)

- **Official URL:** https://amompharetus.itch.io/classic-dark-fantasy-rpg-ui-kit
- **License statement (page description + embedded README.txt):** "License: CC0 1.0 Universal (Public Domain). All UI graphics, SVG vector sources, 9-slice metadata, and Godot 4 theme fil[es]... are dedicated to the public domain (CC0 1.0). You are free to use, modify, and distribute them in personal and commercial games without attribution or royalties."
- **⚠ Sub-asset exclusion (per plan §2/§3.5):** README states "Bundled Typography: Includes Cinzel and Crimson Text font families in /fonts/ (licensed under SIL Open Font License 1.1)." → the `/fonts/` folder must be **excluded** from any migration; template-owned CC0 fonts (e.g. Monogram/m5x7 below) replace it.
- **Retrieval:** DOWNLOADED.
  - `dark-fantasy-ui\file-1-20611312.zip` — 7,095,642 B — sha256 `856bc9d3d872864bdda5add028bedc629c6f01f459e8f179dfe092e277eea1d6`
- **Contents overview:** `Classic Dark Fantasy RPG UI Kit/` → fonts (EXCLUDED), godot_theme, metadata, png, previews, svg, README.txt.
- **Template/role mapping:** CardRoguelite — panels, buttons, card frames, bars, slots, tooltips, nine-slice.

## 14. Limofeus Hand Drawn Dungeon Icons (CardRoguelite icons — plan §3.5, §4.1)

- **Official URL:** https://limofeus.itch.io/handdrawniconpack
- **License statement (official page):** "License and Q&A — It's CC0! You can use the icons however you want, credit is really appreciated but not required."
- **Retrieval:** DOWNLOADED.
  - `handdrawn-icons\file-3-5029700.zip` ("HandDrawnIconPack.zip") — 130,193,462 B — sha256 `53f8450ccc9f84084ff33742fbee674cf69a0bd5d2fd69a63f1b8205bfa66c66` ← **primary archive**
  - `handdrawn-icons\file-2-5023935.zip` ("RawFiles+ProcessedPsd+ProcessingGuide.zip") — 693,398,808 B — sha256 `2a569d65dfa922bf1db27c304f804e0db86b96cfe2f0ac481032fc39585d9fc9` (source-authoring only; do not ship)
  - `handdrawn-icons\file-1-5023770.zip` ("IconProcessingGuide.pdf", zip-wrapped) — 2,493,261 B — sha256 `c1516d2d427b26dc1474ed66f365705e3ddb39543a876db48d40378a1952d298` (auxiliary)
- **Contents overview:** `HandDrawnIcons/` → Cartoony, CartoonyBW, Realistic, RealisticBW variants + Logo.
- **Template/role mapping:** CardRoguelite — 455 hand-drawn icons for cards/inventory/map/tech.

## 15. Dark Dwellers GUI (pixel UI alternative — plan §3.5, §4.1)

- **Official URL:** https://tiopalada.itch.io/tiny-rpg-dark-dwellers-gui
- **License statement (official page):** "Disclaimer: Since this pack is under CC0 you can use it for any end, but I would kindly ask anyone downloading this pack to refrain from using any of those resources to either feed [generative AI...]"; itch metadata "Asset license: Creative Commons Zero v1.0 Universal"; page notes "No generative AI was used".
- **Retrieval:** DOWNLOADED.
  - `dark-dwellers-gui\darkDwellers_v1_0.zip` — 159,013 B — sha256 `a9f414e2ef0526f4d1642aae30cea8a312b9b75b6e37fc74c00d04cee8625fae`
  - `dark-dwellers-gui\darkDwellers_v1_0.rar` — 148,268 B — sha256 `b92bb16d7b1821530fc65850237cf6a5161dcc158c683265c3947b18e6477935` (same content, alternate container)
- **Contents overview:** flat PNGs only — darkDwellers 9-slice/Button/Header/Tab sheet textures (dated 20251029/20251117). No embedded license file; the itch page statement is the license record.
- **Template/role mapping:** Doomlike/dark-RPG gothic pixel UI; full-pixel CardRoguelite alternative.

## 16. Tiny Tactics Battle Kit I (IsoTactics native alternative — plan §3.7)

- **Official URL:** https://tiopalada.itch.io/tiny-tactics-battle-kit-i
- **License statement (itch metadata field):** "Asset license: Creative Commons Zero v1.0 Universal"; page notes "No generative AI was used".
- **Retrieval:** DOWNLOADED.
  - `tiny-tactics-battle1\file-1-10307760.zip` ("TinyTactics_BattleKitI_v1_0.zip") — 110,021 B — sha256 `b61f94be13898ecf37a81538f308b68f18d8eef4dc5b9bc433c049f454bad577`
- **Contents overview:** flat PNGs — isometric tileset + animated classes (fighter, cleric, …) with NE/SE directional animation sheets.
- **Template/role mapping:** IsoTactics — terrain/prototype supplement (plan: 3 classes cannot cover roster).

## 17. Monogram (font — plan §4.2)

- **Official URL:** https://datagoblin.itch.io/monogram
- **License statement (official page):** "Monogram is a monospace bitmap font, free and CC0!"; itch metadata "Asset license: Creative Commons Zero v1.0 Universal".
- **License statement (embedded `credits.txt`):** "Monogram is a free and Creative Commons Zero pixel font, made by Vinícius Menézio (@vmenezio)."
- **Retrieval:** DOWNLOADED.
  - `monogram\monogram.zip` (full package) — 51,933 B — sha256 `81d0540290f73d6317dc86e34978af80babf8e24129941cdf087b0fdfb75c287`
  - Individual files also staged: `monogram.ttf` (10,468 B, `13658c0d344553a6c272bf9e72e0f2b6edf23ac5ecf066837d9b61254b7452d6`), `monogram-extended.ttf` (59,008 B, `68648b5c939c4935d8ec7b3a0614c8e7dc3ba23caa11070456a154600e4d2171`), `monogram-extended-italic.ttf` (60,904 B, `eb506dd378fc5dbc813cb9fb6bdb2da576fc7b6f53176fd9e5c0b7be73779b1a`), `monogram.p8`, `monogram-bitmap.png`, `monogram-bitmap.json`.
- **Contents overview:** `monogram/` → bitmap/, pico-8/, ttf/, credits.txt.
- **Template/role mapping:** Shared font candidate (style test only).

## 18. m5x7 (font — plan §4.2)

- **Official URL:** https://managore.itch.io/m5x7
- **License statement (itch metadata field):** "Asset license: Creative Commons Zero v1.0 Universal".
- **Retrieval:** DOWNLOADED.
  - `m5x7\m5x7.ttf` — 34,300 B — sha256 `47c3f0b01f0fd417b3a44c2888a71d3072f750e76f3e6e946a6a9b188d988cbf`
- **Contents overview:** single TTF file.
- **Template/role mapping:** Shared font candidate (style test only).

## 19. ObsydianX Interface SFX Pack 1 (shared UI SFX — plan §4.3)

- **Official URL:** https://obsydianx.itch.io/interface-sfx-pack-1
- **License statement (official page):** "The pack comes in two flavors: WAV and OGG. These are CC0 licensed and are free but I wouldn't say no to you buying me a cup of coffee."
- **License statement (embedded README.txt):** "Downloaded from: https://obsydianx.itch.io/interface-sfx-pack-1 — License: CC0"
- **Retrieval:** DOWNLOADED.
  - `obsydianx-sfx\file-1-195827.zip` ("Interface SFX Pack 1 OGG") — 18,802,047 B — sha256 `363431f4b1ff01d0400c217f582a82c0e87bdacee828df0b7b0f65bf668d8865` ← preferred for game import
  - `obsydianx-sfx\file-2-195829.zip` ("Interface SFX Pack 1 WAV") — 33,983,331 B — sha256 `71e700be84a43eca650fa868c7aff37e411445f5cddeb9fbbf2e419eaa7a8d7d`
- **Contents overview:** `Ogg/` → Back_tones, Confirm_tones, Cursor_tones, Error_tones (+ README.txt).
- **Template/role mapping:** Shared UI/interface SFX.

## 20. Lentikula Sci-Fi Weapon Shots (Doomlike weapon SFX — plan §4.3)

- **Official URL:** https://lentikula.itch.io/sci-fi-weapon-shots-sfx-freecc0
- **License statement (official page):** "I release this pack under a CC0 license, so you can use it in whatever project without attribution but you are obviously free to attribute me if you like."
- **License statement (embedded Readme.txt):** "Hi, thanks for downloading my pack! The content is released under a CC0 license."
- **Retrieval:** DOWNLOADED.
  - `lentikula-weapons\sci-fi-weapon-shots.7z` — 14,665,390 B — sha256 `bc08b2402803da0da4e199b10a3150a1dd931d015e527492ff599bf77852cf6e` (7z container)
- **Contents overview:** flat 24-bit WAVs — Laser Beam 1–5, Laser Pistol 1–5, Laser Rifle 1–5, Readme.txt.
- **Template/role mapping:** Doomlike weapon SFX.

## 21. HydroGene High Quality 16-bit RPG Music (plan §4.3)

- **Official URL:** https://hydrogene.itch.io/high-quality-16-bit-music
- **Retrieval:** **NOT FEASIBLE — SKIPPED.** Known gated (download requires an itch.io account/login). No re-attempt performed per task instructions. To be re-verified manually with a logged-in account before Survival audio replacement (plan migration order step 1).

---

## Staging layout

- `<pack>\` — one folder per pack; `jar.txt` is the itch.io session cookie jar (do not ship).
- `pages\` — cached official page HTML used for the quoted license statements.
- `_licenses\` — license files extracted from archives (ansimuz `public-license.pdf` ×2, Lentikula `Readme.txt`).
- `hash-report.txt`, `lic-report.txt` — raw verification output.
- `fetch*.ps1`, `hash.ps1`, `license-snips.ps1` — retrieval scripts (staging only).

## License verification summary

| Pack | Page statement | Embedded license | Verdict |
|---|---|---|---|
| Ninja Adventure | CC0 text | LICENSE.txt = CC0 1.0 legal code | ✅ CC0 |
| SunnyLand Forest | itch "Asset license: CC0 v1.0 Universal" | public-license.pdf = CC0 | ✅ CC0 |
| GothicVania Cemetery | itch "Asset license: CC0 v1.0 Universal" | public-license.pdf = CC0 | ✅ CC0 (old comment contradicting redistribution noted, superseded) |
| KayKit ×7 (dungeon, remastered*, adventurers, skeletons, char-animations, forest, resource-bits, city-bits, medieval) | "Free for personal and commercial use, no attribution required. (CC0 Licensed)" | License.txt = CC0 (checked per archive) | ✅ CC0 |
| Classic Dark Fantasy UI | CC0 1.0 Universal (graphics) | README.txt = CC0 + OFL fonts | ✅ CC0; ⛔ /fonts/ excluded (SIL OFL — plan §2/§3.5) |
| Limofeus Hand Drawn Icons | "It's CC0!" | — | ✅ CC0 |
| Dark Dwellers GUI | "under CC0" + itch metadata CC0 v1.0 | (no file; flat PNGs) | ✅ CC0 |
| Tiny Tactics Battle Kit I | itch metadata CC0 v1.0 | — | ✅ CC0 |
| Monogram | "free and CC0" | credits.txt = CC0 | ✅ CC0 |
| m5x7 | itch metadata CC0 v1.0 | — | ✅ CC0 |
| ObsydianX Interface SFX | "CC0 licensed" | README.txt = CC0 | ✅ CC0 |
| Lentikula Weapon Shots | "CC0 license" | Readme.txt = CC0 | ✅ CC0 |
| HydroGene music | gated | — | ⛔ not obtainable anonymously |

*Dungeon Remastered: separate download retired (redirects to Dungeon Pack); its kaylousberg.com page states CC0.
