# TopDownRpg Template

Top-down action RPG vertical slice: a town hub and a dungeon, hero melee/spell combat, gear cycling (swords/armor/spells), dialogue, quests, pickups, portals, and chase enemies. See [docs/templates/26-topdown-rpg-template.md](../../docs/templates/26-topdown-rpg-template.md) and [docs/35-template-professionalization-plan.md](../../docs/35-template-professionalization-plan.md) §6.1.

## Launch and build

Prerequisites: .NET SDK 8 (repo-root `global.json` pins `8.0.428`, `rollForward: latestFeature`).

- Build engine + this template: `./scripts/build.ps1` from the repo root (TopDownRpg's Gameplay csproj is in its build list).
- Package and run a standalone desktop build: start the Photino/React editor (`dotnet run --project Engine.Frontend/Engine.Frontend.csproj`), open this folder as the project, and run the Build tool's `build.run { target: "desktopgl" }`.
- Dev run: `dotnet run --project Source/TopDownRpg.Desktop -- --project <path to this folder>`. The host walks up to `Content/ProjectManifest.db`, loads built content from `Content/Bin/Content`, and force-loads `TopDownRpg.Gameplay` (`Source/TopDownRpg.Desktop/Program.cs`).
- `Content/Bin` is gitignored; regenerate it with the editor's content build. Gameplay scripts are `Content/Assets/Scripts/*.cs`, compiled into `TopDownRpg.Gameplay`.

The manifest boots 1280×720 DesktopGL with startup scene `Content/Assets/Scenes/Town.scene`.

## Controls

From `Content/GameplayInput.inputactions`:

| Action | Keyboard / mouse | Gamepad |
|---|---|---|
| MoveX / MoveY | `WASD`, arrows | Left stick (Axis0/Axis1), D-pad |
| Attack | `Z`, `J` | X |
| Cast | `X`, `K` | Y |
| Interact | `E`, `Enter` | A |
| CycleSword | `Q`, `1` | B |
| CycleArmor | `R`, `2` | — (keyboard only) |
| CycleSpell | `F`, `3` | — (keyboard only) |
| Start | `Enter` | Start |

Note: inverted gamepad vertical input is a queued plan §6.1 fix.

## Architecture

- **Scenes:** `Town.scene` (hub: NPCs, dialogue, quest grant, pickups) and `Dungeon.scene` (enemies, lighting, portal back to town); linked by `Portal.cs`.
- **Scripts:** `HeroController` (melee + spell casting), `SpellProjectile`, `ChaseEnemy` (A* chase + contact damage), `CombatFx`, `NpcActor`, `DialogueBox`, `QuestTracker`, `PickupActor`, `HudController`, `RpgRunState` (run state), `RpgRuntimeUtil`.
- **Data:** `Databases/` — `Swords`, `Armor`, `Spells`, `Relics`, `Enemies`, `Npcs`, `Quests`, `Dialogue`, plus `TownTiles`/`DungeonTiles` tile databases; `AnimTrees/hero.animtree`.
- **Run flow:** equipment loadout persists across the town↔dungeon portal round-trip (`RpgRunState`).

## Adding content

1. Add a row to a database, e.g. a new sword in `Databases/Swords.database` (unique, nonempty `AssetID`), then cycle to it with `Q`.
2. Author a spell or enemy by extending the matching database and, for behavior, copying a script such as `SpellProjectile.cs` into `Content/Assets/Scripts/`.
3. Extend a scene with the editor Tilemap/Tile tools (`TownTiles`/`DungeonTiles`), then rebuild `Content/Bin` and the `TopDownRpg.Gameplay` project.

## Performance and scaling

Two modest scenes with a handful of actors; cost is dominated by tilemap rendering, Aether physics, and per-actor animation trees. No per-template profiling numbers exist yet — plan §11 defines the intended before/after verification. Plan §6.1 calls out repeated scene scans in dialogue/interaction/HUD presenters as the main scaling cleanup.

## Known limitations

- Plan §6.1 open items: gamepad vertical inversion, zeroing player motor velocity while dialogue is open, melee/spell occlusion and swept projectile collision (`HeroController.cs`, `SpellProjectile.cs`), static run state, and cached presenter references.
- Engine-level: packaged play-mode scenes with ≥1 enabled light can render black after the lighting pass's batch break (`docs/10-known-issues.md`, Lighting) — the dungeon uses lighting, so verify after engine fixes.

## Assets and licenses

All template assets are CC0; see [CREDITS.md](CREDITS.md) for the per-asset table and [Licenses/](Licenses/) for bundled license files (Ninja Adventure, Kenney Fonts, plus template-derived assets and the retired Kenney Tiny Dungeon/Tiny Town/Pixel UI Pack/synthesized-audio records).
