# CardRoguelite Template

Deck-building card-battle roguelite vertical slice: a single-run battle loop with an animated card fan, relic and enemy databases, card effects, rewards between fights, and a restart flow. UI-heavy showcase (buttons, panels, custom widgets). See [docs/templates/28-card-roguelite-template.md](../../docs/templates/28-card-roguelite-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.5.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (CardRoguelite's Gameplay csproj is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/CardRoguelite.Desktop -- --project <path to this folder>`. The host walks up to `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads `CardRoguelite.Gameplay` (`Source/CardRoguelite.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `CardRoguelite.Gameplay`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/Run.scene`.

## Controls

Minimal by design — the battle loop is confirmation-driven (from `Content/GameplayInput.inputactions`):

| Action | Keyboard | Gamepad |
|---|---|---|
| Confirm | `Enter`, `Space` | Start |
| EndTurn | `E`, `Escape` | B |
| Restart | `R` | Y |

Keyboard/gamepad focus navigation between cards is a queued plan §6.5 item, not yet implemented.

## Architecture

- **Scene:** one `Run.scene`; the run is orchestrated by scripts.
- **Scripts (10):** `CardRogueliteGame` (flow: battles, rewards, restart), `CardBattleState` (battle rules), `CardRogueliteRun` (run progression), `CardView` (card fan layout/animation), `CardEffectSystem`, `RogueliteUi` + `RogueliteButton` (shared UI widgets), data components for cards, enemies, and relics.
- **Data:** `Databases/Cards.database`, `Enemies.database`, `Relics.database` (unique, nonempty `AssetID` per row).
- **Assets:** generated/synthesized CC0 art + shaders in `Effects/` (`foil_sheen.fx`, `boss_aura.fx`, `enemy_fx.fx`, `hero_aura.fx`) and `AnimTrees/hero.animtree`; no prefabs.

## Adding content

1. Add a card row to `Databases/Cards.database` (and effects in `CardEffectSystem` if a new behavior is needed) — the hand/reward pools read the database.
2. Add relics/enemies analogously in `Relics.database`/`Enemies.database`.
3. Adjust presentation by copying/extending `CardView.cs` in `Content/Assets/Scripts/`, then rebuild `Content/Bin` and the `CardRoguelite.Gameplay` project.

## Performance and scaling

The frame cost is almost entirely UI (card fan, labels, panels). Plan §6.5 flags uncached card/label/entity references and full-hand rebuilds after each card as the scaling cleanup; card-fan spacing at an eight-card hand is a known layout bug to fix with viewport-aware math (`CardView.cs`). Keep the hand size qualitative-modest until then; no per-template profiling numbers exist yet (plan §11).

## Known limitations

- Plan §6.5 open items: eight-card hand clipping (`CardView.cs`), pending drop/reward state surviving `StartNewRun` (`CardRogueliteGame.cs`), scale-zero screen visibility, uncached references, full-hand rebuilds, and missing keyboard/gamepad focus navigation.
- Engine-level: shared UI foundation work (visibility, buttons/focus, responsive canvas, fonts) is tracked in plan §3 and affects this template's widgets.

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (Kenney Micro Roguelike, Pixel UI Pack, Kenney Fonts, plus template-generated/synthesized assets).
