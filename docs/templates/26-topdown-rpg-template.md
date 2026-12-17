# 26 — Top-down RPG Template Plan

Status: **Implemented (slice complete, 2026-12-15).** Ships as `Templates/TopDownRpg/` — a complete game project (manifest, two scenes, ten databases, three dialogue graphs, content) plus its `TopDownRpg.Gameplay` script assembly, following the same per-project boot contract as [25-platformer-template.md](25-platformer-template.md). Universal components stay in `Engine/ECS`; template-specific data components, slots and presenters live only in `Templates/TopDownRpg/Content/Assets/Scripts/`.

## 1. Purpose

- **Showcase:** database-driven MVC end-to-end — typed `DataComponent` rows, slot bindings, runtime row switching, and presenters that push row data into sprites/HUD; the dialogue graph system (database-backed, choice branches, `onEnter` GameEvents); 4-direction animation trees; top-down character movement and collision; A* chase enemies; interaction flow; modal dialogue UI and HUD.
- **Baseline:** starting point for top-down RPGs / Zelda-likes.
- **Learning path:** the flagship "custom workflow" demo — database rows + scene slot bindings + dialogue `.graph` + GameEvent wiring with zero bespoke dialogue runtime. The assets and project layout are compatible with the stock editor tools and the MCP/CLI agent surface ([../22-agent-mcp-tools.md](../22-agent-mcp-tools.md)); this slice itself was verified headless (see §10).

## 2. Scope — vertical slice

- **Two maps** (`Templates/TopDownRpg/Content/Assets/Scenes/`): Town (`Town_TownMap.yaml`, 40x24 cells at 16px, tileset/database `TownTiles`/`town_tiles`) and Dungeon (`Dungeon_DungeonMap.yaml`, 32x24 cells at 16px, tileset/database `DungeonTiles`/`dungeon_tiles`), both square grids with collision enabled and `TileMapColliderSystem`.
- **3 NPCs** in Town with database-bound sprites and dialogue graphs: `ElderMirelle` (slice 84, `Graphs/Dialogue/elder_mirelle.graph`, 3-choice branch incl. quest accept), `BlacksmithBram` (slice 86, `blacksmith_bram.graph`, 4-choice branch), `VillagerTomas` (slice 85, `villager_tomas.graph`, 2-choice branch). Every NPC has a sibling `DataRowSlotComponent` (`Npcs`), a `DialogueRunnerComponent` (graph key set by `NpcActor` from the row) and an `InteractionComponent` (`Prompt: Talk`).
- **Fetch quest "TheSunSigil"** (`Quests.database`): `Collect` `SunSigil` x1, reward `Swords`/`Dawnbreaker`. Accepted from the Elder's accept dialogue line via `onEnter` -> `QuestTracker.AcceptQuest` on the Town `Game` entity (GUID `a1000000-0000-4000-8000-000000000001`); progress and completion are persisted to `RpgRunState` and shown on the HUD quest label.
- **Pickups** (all via `DataRowSlotComponent` + `InteractionComponent` `OnInteract` -> `PickupActor.Collect`): Town — `PickupSword` = `IronSword` (`Swords`), `PickupArmor` = `IronMail` (`Armor`), `PickupSpell` = `FrostShard` (`Spells`); Dungeon — `PickupFrostbrand` = `Frostbrand` (`Swords`), `PickupSpark` = `Spark` (`Spells`), `PickupSunSigil` = `SunSigil` (`Relics`).
- **Enemies** (Dungeon): `Slime1` = `GreenSlime`, `Slime2` = `BlueSlime`, `BoneGuard1` = `BoneGuard` — each with `DataRowSlotComponent` + `PathfinderComponent` + `ChaseEnemy` (no physics body): A* chase inside `ChaseRadius`, contact damage inside `AttackRange` with row cooldown, elemental weakness x1.5 / resistance x0.5. Player combat: sword melee from the equipped `Swords` row (damage/speed/range/crit/element) and `CastSpell` projectile from the equipped `Spells` row (mana cost/cooldown/speed/range/element/damage).
- **Player start loadout** (`Player` entity): `Swords`/`TravelersShortSword`, `Armor`/`TravelerTunic`, `Spells`/`FireBolt`; base move speed 110, base max health 100, base max mana 50. `GameplayInput.inputactions` binds `MoveX`/`MoveY`/`Attack`/`Cast`/`Interact`/`CycleSword` (Q, 1)/`CycleArmor` (R, 2)/`CycleSpell` (F, 3) (+ `Start`) for keyboard and gamepad. Collected gear is added to `RpgRunState.Owned*` and can be cycled at runtime with Q/R/F.
- **Portals:** `DungeonGate` (Town -> Dungeon) and `TownGate` (Dungeon -> Town), both `InteractionComponent` (`OneShot: false`) -> `Portal.Enter` -> `GameScene.RequestSceneChange`, consumed by `GameHost.TrySwitchScene`. `RpgRunState` mirrors loadout rows, health/mana, quest state, owned lists and kills across the scene reloads.
- **UI:** HUD canvas (HP/MP, three equipped-item rows with icon + `[Q]`/`[R]`/`[F]` key hints, quest panel, transient message, always-visible controls legend, backdrop panels) in thick high-contrast `Kenney Mini` text with restored word spacing; an interaction prompt floats above the Player in a world-space `WorldPromptCanvas`; modal dialogue box (`DialoguePanel` on `ui_panel.png`, speaker/text/choices labels with wrapped text; `MoveY` navigates choices, `Interact` advances/chooses, player controller disabled while open). Player slash, enemy claw/bite and hit sparks play through the pooled `CombatFx` presenter (`combat_fx.sprsheet`). Five SFX entities wired (`SfxSword`, `SfxHit`, `SfxSpell`, `SfxPickup`, `SfxQuest`); `sfx_talk.wav` ships in the audio assets.
- **Out of slice scope (future work):** save system (no disk persistence), inventory grid, more quests, music loop, title/credits cards (manifest registers only `Town.scene` as startup and `Dungeon.scene`).

## 3. Database-driven MVC (centerpiece)

Every gameplay value comes from a database row. The template defines typed `DataComponent` row classes (`*DataComponent` under `Content/Assets/Scripts/`) and `.database` files under `Content/Assets/Databases/`; entities bind rows through `DataRowSlotComponent` (or a typed slot subclass), and presenters push the resolved rows into sprites, stats and HUD.

| Database | Row type | Rows | Loaded content |
|---|---|---|---|
| `Swords.database` | `SwordDataComponent` | 100 | damage, attack speed, range, crit chance/multiplier, element, rarity, icon slice/tint |
| `Armor.database` | `ArmorDataComponent` | 24 | defense, max-health bonus, move-speed multiplier, elemental resist, icon slice/tint |
| `Spells.database` | `SpellDataComponent` | 24 | damage, mana cost, cooldown, projectile speed/range, element, icon slice/tint |
| `Enemies.database` | `EnemyDataComponent` | 8 | health, damage, move speed, chase radius, attack range/cooldown, weakness/resistance, boss flag, icon slice/tint |
| `Npcs.database` | `NpcDataComponent` | 3 | role, dialogue graph key, description, icon slice/tint |
| `Quests.database` | `QuestDataComponent` | 1 | title, description, objective type (`Collect`/`Defeat`), target name, required count, reward database/row |
| `Relics.database` | `RelicDataComponent` | 3 | kind, power bonus, description, icon slice/tint |
| `Dialogue.database` | `DialogueLineDataComponent` | 15 | text, choices, speaker name, display duration |
| `TownTiles.database` | `TileDataComponent` | 131 | tile size/type, `hasCollider`, tags/event |
| `DungeonTiles.database` | `TileDataComponent` | 131 | tile size/type, `hasCollider`, tags/event |

- **Rows carry presentation data too:** all 162 item/enemy/NPC rows (`Swords`, `Armor`, `Spells`, `Enemies`, `Npcs`, `Relics`) carry `IconSheet` + `IconSlice` + `TintR`/`TintG`/`TintB`; the generated rows currently all reference `IconSheet: dungeon_tiles`. The typed data components default `IconSheet` to `dungeon_tiles`. Authored tints are 0..1; `RpgRuntimeUtil.ToSpriteColour` converts them to `SpriteComponent.Colour`'s 0..255 storage/renderer range (see §5).
- **`DataRowSlotComponent`** (`Content/Assets/Scripts/DataRowSlotComponent.cs`) is a serializable `GameComponent` with `DatabaseName`, `RowName`, and optional `RowId` (GUID, takes precedence when set). `Resolve()` fetches the row from the scene's `DatabaseManager` (`scene.Database`) by name or id and caches it; `SelectRow(string)` / `SelectRowById(Guid)` switch rows and bump `ChangeVersion`; `GetRow<T>()` returns the cached typed row. Empty typed subclasses `SwordSlotComponent`, `ArmorSlotComponent`, `SpellSlotComponent` live on the Player.
- **`HeroController`** (`Content/Assets/Scripts/HeroController.cs`) owns runtime loadout switching: `EquipSword` / `EquipArmor` / `EquipSpell` validate the row type, call `SelectRow` (restoring the previous row on failure), then `ApplyLoadout()` recomputes move speed (`BaseMoveSpeed * armor.MoveSpeedMultiplier`), max health (`BaseMaxHealth + armor.MaxHealthBonus`), mana, clamps current pools, re-applies the three HUD icons (`SwordIcon`/`ArmorIcon`/`SpellIcon` slice + tint), updates HUD labels, and persists the equipped rows/health/mana to `RpgRunState`. `ApplyLoadout` never stacks bonuses; external slot changes are noticed through `ChangeVersion`; `Start` restores saved rows and pools after a scene change.
- **Enemies, NPCs and pickups** bind their row through a sibling `DataRowSlotComponent`; presenters `ChaseEnemy`, `NpcActor`, `PickupActor`, `HudController` and `HeroController` push row data to sprites/HUD: `ChaseEnemy` applies the row's sprite slice/tint and syncs `PathfinderComponent.MoveSpeed`; `NpcActor` applies slice/tint and sets `DialogueRunnerComponent.GraphPath` from `DialogueGraph`; `PickupActor` applies slice/tint and on collect adds ownership, equips gear (sword/armor/spell) or notifies `QuestTracker` (relic), then destroys itself; `HudController` writes stats/loadout/icons/quest/message/prompt; `DialogueBox` renders the runner's current `DialogueLineDataComponent` row.

## 4. Built-ins usage map

| Need | Built-in | Anchor |
|---|---|---|
| Player input | `PlayerControllerComponent` actions: `MoveX`/`MoveY` axis, `Attack` -> `HeroController.Attack`, `Cast` (wired via `JumpAction`) -> `HeroController.CastSpell`, `Interact`; keyboard + gamepad map in `Content/GameplayInput.inputactions` | `Engine/ECS/Components/PlayerControllerComponent.cs`; `Templates/TopDownRpg/Content/GameplayInput.inputactions` |
| Movement & collision | `CharacterControllerComponent` (no gravity) + `PhysicsBodyComponent` (Dynamic, `ignoreGravity: true`, fixed rotation) + `BoxColliderComponent` (10x10, friction 0); `TileMapColliderSystem` over square `Map` YAML (`Town_TownMap.yaml`, `Dungeon_DungeonMap.yaml`) | `Engine/ECS/Components/CharacterControllerComponent.cs`; `Engine/Gameplay/TileMapColliderSystem.cs`; scenes |
| 4-dir animation | `StateComponent` (`idle_/walk_` x `down/up/left/right`) + `AnimTreeComponent` (`hero.animtree`, 8 states) + `AnimationComponent`; `HeroController` selects the state from movement/facing | `Engine/ECS/Components/StateComponent.cs`, `AnimTreeComponent.cs`, `AnimationComponent.cs`; `Templates/TopDownRpg/Content/Assets/AnimTrees/hero.animtree` |
| Tilemaps & tile databases | `Map.TileDatabaseName` -> `TownTiles` / `DungeonTiles` typed `TileDataComponent` rows; 40x24 / 32x24, 16px cells, collision enabled | `Templates/TopDownRpg/Content/Assets/Scenes/*.yaml`; `Templates/TopDownRpg/Content/Assets/Databases/*Tiles.database` |
| Dialogue | `DialogueRunnerComponent.GraphPath` + `DialogueSession` (`Engine/Runtime/DialogueRuntime.cs`) + `.graph` assets (`Dialogue/elder_mirelle`, `blacksmith_bram`, `villager_tomas`) with `dialogue.line` nodes whose `dataId` points at `Dialogue.database` rows; choice lists live on `DialogueLineDataComponent.Choices` and the graph exposes `choice0..N-1` flow outputs; accept node `onEnter` GameEvent -> `QuestTracker.AcceptQuest` | `Engine/ECS/Components/DialogueRunnerComponent.cs`; `Engine/ECS/Components/DialogueLineDataComponent.cs`; `Templates/TopDownRpg/Content/Assets/Graphs/Dialogue/` |
| Interaction | `InteractionComponent` + `InteractionSystem`: pickups `OneShot: true` (`Prompt: Take`), NPCs/portals `OneShot: false` (`Prompt: Talk` / `Enter Dungeon` / `Return to Town`); `HudController` derives the prompt from the nearest in-range enabled interaction | `Engine/ECS/Components/InteractionComponent.cs`; `Engine/ECS/Systems/InteractionSystem.cs` |
| Pathfinding | `PathfinderComponent` + `NavigationGrid` A*; `KinematicPathfindingSystem`/`PhysicsPathfindingSystem` registered in the scene systems; `ChaseEnemy` requests paths while within `ChaseRadius`, attacks in `AttackRange`, clears targets outside range | `Engine/ECS/Components/PathfinderComponent.cs`; `Engine/Gameplay/Pathfinding/NavigationGrid.cs` |
| HUD & dialogue UI | `UICanvasComponent` + `PanelComponent` + `LabelComponent` + `UIImageComponent`; `HudController` and `DialogueBox` drive high-contrast Kenney Mini labels/icons/panels; `HudStatsPanel`, `HudQuestPanel`, `MessagePanel`, `ControlsPanel` and `DialoguePanel` use original `ui_panel.png` backdrops; `WorldPromptCanvas` (Space `World`) floats the prompt above the Player | `Engine/ECS/Components/UI/`; `Templates/TopDownRpg/Content/Assets/Scenes/*.scene` |
| Combat feedback | Pooled `CombatFx` presenter over pre-authored `CombatFx0..7` sprites + `combat_fx.sprsheet` (0-3 player slash, 4-7 enemy claw/bite, 8-11 hit spark); spawned by `HeroController.Attack`, `ChaseEnemy` attacks and damage callbacks | `Templates/TopDownRpg/Content/Assets/Scripts/CombatFx.cs`; `Content/Assets/Textures/combat_fx.png`; scenes |
| Dungeon lighting | `LightingSystem` registered in both scenes; `DungeonAmbient` (`AmbientLight2D`) + warm/cool `PointLight2D` torches, `SunSigilGlow` and a dynamic player lantern on the Dungeon `Player`; Town stays unlit (lighting pass no-op) | `Engine/ECS/Systems/LightingSystem.cs`; `Engine/ECS/Components/PointLight2D.cs`, `AmbientLight2D.cs`; `Templates/TopDownRpg/Content/Assets/Scenes/Dungeon.scene` |
| Camera | `GameCameraComponent` (`IsPrimary`, Zoom 2, `FollowTarget` -> Player GUID) on the `Camera` entity | `Engine/ECS/Components/GameCameraComponent.cs`; scenes |
| Audio | `AudioComponent` on `SfxSword`/`SfxHit`/`SfxSpell`/`SfxPickup`/`SfxQuest`, played through `RpgRuntimeUtil.PlayNamedSfx` | `Engine/ECS/Components/AudioComponent.cs`; scenes; `Content/Assets/Scripts/RpgRuntimeUtil.cs` |
| Scene switching & session state | `Portal.Enter` -> `GameScene.RequestSceneChange` -> `GameHost.TrySwitchScene`; `RpgRunState` static session fields restore loadout/health/mana/quest/owned lists across reloads | `Engine/ECS/GameScene.cs`; `Engine/Runtime/GameHost.cs`; `Content/Assets/Scripts/Portal.cs`, `RpgRunState.cs` |

## 5. Engine gaps & notes

No new engine code was needed for this slice — the template uses the existing `InteractionComponent`/`InteractionSystem` (landed 2026-12-15, [../02-ecs.md](../02-ecs.md) §4), dialogue runner/graph system, pathfinding, animation trees, UI and scene-change host hook. Gotchas discovered while wiring the template:

- **(a) One `ScriptComponent` per entity.** `ScriptComponentSystem` runs only `GameObject.GetComponent<ScriptComponent>()` (first match), so the template splits controllers onto separate entities: `Game` (`QuestTracker`), `Dialogue` (`DialogueBox`), `Hud` (`HudController`).
- **(b) Script activation.** Script components need `IsActive: true` in scene YAML (or self-activation in `Start`) or `Update` never runs; the template scripts set `IsActive = true` defensively in `Start`.
- **(c) Tint range mismatch.** `SpriteComponent.Colour` is byte-backed 0..255 while row tints are authored 0..1; use `RpgRuntimeUtil.ToSpriteColour(r, g, b)` whenever pushing row tints to sprites/HUD/projectiles.
- **(d) `QuestTracker.IsActive` shadowing.** `QuestTracker.IsActive` intentionally shadows `ScriptComponent.IsActive` to expose read-only quest-active state; the base script activation is set separately (`ActivateBaseScript`/`EnsureInitialized`) so the script system still ticks `Update`.
- **(e) Dialogue choices and `onEnter`.** Choice lists live on `DialogueLineDataComponent.Choices` and the editor/runtime derive graph flow outputs `choice0..N-1`; the Elder's `elder_accept` node fires `onEnter` targeting the Town `Game` entity GUID `a1000000-0000-4000-8000-000000000001` (`QuestTracker.AcceptQuest`). `NpcActor` sets each runner's `GraphPath` from the `Npcs` row; `DialogueRunnerComponent.GraphPath` is authored empty in scenes.
- **(f) Scene manifest.** Registered scenes are `Town.scene` (startup) and `Dungeon.scene`; title/credits cards are not part of this slice. `RpgRunState` is plain static session state, not serialized save data.
- **Agent authoring surface:** curated `database_*` and `graph_*`/`dialogue_*` tools landed 2026-12-14 ([../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) §2 D1/D2): `dialogue_save` is the write path for line nodes carrying choices (it bakes `choice0..N-1` flow outputs from the row's `Choices`), and dialogue runner state is read/asserted through the test-runner recipe (D3) rather than `property_get`. See [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) §6 for recipes.

## 6. Human editor workflow showcased

Database tool (edit typed rows: stats, flags, `IconSheet`/`IconSlice`, 0..1 tints) -> Graph tool (line nodes with `dataId` rows, choice outputs, `onEnter` GameEvent) -> Scene editor (bind typed slots and sibling `DataRowSlotComponent`, wire `InteractionComponent.OnInteract`, `DialogueRunnerComponent`, `GameCameraComponent.FollowTarget`, UI canvas/labels/icons, portals) -> Tilemap map/database wiring -> content build -> headless test suite.

## 7. Agent authoring workflow (MCP/CLI recipe)

The project layout, typed row scripts and scene wiring are compatible with the curated agent surface ([../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) §6), which includes `database_*` and `graph_*`/`dialogue_*` tools plus the test-runner dialogue read-back recipe; this slice was verified by the headless test suite and builds rather than a claimed end-to-end MCP authoring run.

1. **Project & assets:** `project_create`/`project_open` -> `files_import` packs and fonts/audio -> `spritesheet_save` for `town_tiles`, `dungeon_tiles`, `hero`; `scripts_reload_types` after any `files_create_script` changes under `Content/Assets/Scripts/`.
2. **Databases & graphs:** `database_create`/`database_row_add`/`database_row_set` for the typed `DataComponent` row classes (create and row mutations auto-save) -> author the `Dialogue` rows first, then `graph_save` for line chains and `dialogue_save` for choice-bearing dialogue graphs (`dataId` is the row's **AssetID GUID**, not its display name; `dialogue_save` bakes `choice0..N-1` outputs from the row's `Choices`) -> `graph_validate`.
3. **Scene wiring:** `component_add`/`property_set` for typed slots on `Player`, sibling `DataRowSlotComponent` on actors/pickups/enemies, `InteractionComponent.OnInteract` GameEvents, `DialogueRunnerComponent`, `QuestTracker` `onEnter` event on the accept node, `GameCameraComponent.FollowTarget`; keep script components `IsActive: true`; `scenegraph_validate`.
4. **Build & verify:** content build (`build_jobs_start`) reports success; `scripts/build.ps1` now includes `Templates/TopDownRpg/Source/TopDownRpg.Gameplay/TopDownRpg.Gameplay.csproj`; headless verification runs `Engine.Tests/TopDownRpgTemplateTests.cs` (20 tests). Live `simulation_play` + `viewport_screenshot` verification is supported by doc 22 §9 but was not run for this slice.

## 8. Assets (CC0 — recorded in [30-licensing-and-credits.md](30-licensing-and-credits.md))

Imported in this slice (all CC0, see `Templates/TopDownRpg/CREDITS.md` and `Licenses/`): `kenney_tiny-town` (`town_tiles.png`) · `kenney_tiny-dungeon` (`dungeon_tiles.png`) · `kenney_kenney-fonts` (`Kenney Mini.ttf`). Template-authored CC0: `hero.png` (8-frame 16x16 hero strip derived from Kenney Tiny Dungeon cell 88), `combat_fx.png` + `combat_fx.sprsheet` (12-frame 32x32 slash/bite/hit strip), `ui_panel.png` (original dark UI panel), and 6 synthesized WAV SFX (`sfx_sword.wav`, `sfx_hit.wav`, `sfx_spell.wav`, `sfx_pickup.wav`, `sfx_quest.wav`, `sfx_talk.wav`). `Licenses/` bundles the Kenney license texts plus `topdownrpg-derived-assets_CC0.txt` and `topdownrpg-synthesized-audio_CC0.txt`; `kenney_pixel-ui-pack_License.txt` is bundled for reference only (`ui_panel.png` is original, not from the pack). Local asset root: `D:\GameDevelopment\MyAssets\free assets\`.

## 9. Done criteria

- Town + Dungeon playable end-to-end: movement/4-dir animation, pickups/equipment switching, dialogue choices and quest accept, A* enemy chase/combat, portal round-trip preserving session state, SunSigil collection -> `Dawnbreaker` reward.
- Dialogue driven entirely by `.graph` + `Dialogue.database` assets — `DialogueBox` only presents/advances the engine runner; no bespoke dialogue graph runtime.
- Typed database rows carry stats/flags + icon slice/tint; runtime equipment switching recomputes stats, updates HUD labels + 3 icons, and persists to `RpgRunState`.
- No engine-coupled editor code; template code lives only in `Content/Assets/Scripts/` (`TopDownRpg.Gameplay`).
- Headless suite green (`Engine.Tests/TopDownRpgTemplateTests.cs`), `TopDownRpg.Desktop` builds, content build succeeds; `CREDITS.md` + `Licenses/` present (doc 30).

## 10. Implementation notes (2026-12-15)

### What landed

- Complete `Templates/TopDownRpg/` project: `Content/ProjectManifest.db` (Town startup + Dungeon registered), `Content/GameplayInput.inputactions`, two scenes + map YAMLs, four spritesheets/animtree, ten `.database` files (440 typed rows total: 100+24+24+8+3+1+3+15+131+131), three dialogue graphs, 20 template scripts, textures/font/audio, `Licenses/`, `CREDITS.md`, `TopDownRpg.Desktop` and `TopDownRpg.Gameplay` projects.
- Databases, dialogue graphs, scenes, presenters (Hero/ChaseEnemy/NpcActor/PickupActor/Portal/HudController/DialogueBox/QuestTracker/SpellProjectile) and static `RpgRunState` session persistence as described in §2-§4.

### Verification

- **Headless suite:** `Engine.Tests/TopDownRpgTemplateTests.cs` - 22 xUnit tests green, loading the authored project through `GameHost.RunFrames` with a scripted input source and `NullFrameRenderer` (manifest/input map, database row counts/types, tile databases + maps, start loadout/HUD, Kenney Mini fonts + backdrop panels, controls legend, floating world prompt, gear cycling, Dungeon lighting, player/enemy combat FX, runtime equipment switching, movement + 4-dir animtree, pickups, dialogue/quest activation, graph validation, sword combat + elements, spell projectile, armor mitigation/invulnerability/respawn, A* chase + contact damage, portal round-trip + loadout persistence, cross-scene quest grant, credits/licenses coverage). The fixture builds `TopDownRpg.Gameplay.dll` itself (guarded `dotnet build` when missing/stale).
- **Desktop build:** `TopDownRpg.Desktop` builds.
- **Content build:** `DynamicBuilder` content build reports 55 succeeded, 0 failed.
- `scripts/build.ps1` includes `Templates/TopDownRpg/Source/TopDownRpg.Gameplay/TopDownRpg.Gameplay.csproj` in its build list.

### Design decisions

- All gameplay tuning lives in typed database rows; scenes only bind rows and reference entities/events, so balancing is a database edit.
- `DataRowSlotComponent` is shared by all presenters (with empty typed subclasses for the Player's three equipment slots); `ChangeVersion` lets `HeroController` react to external row switches.
- Quest completion grants rewards through `HeroController.Equip*` and deduplicated `RpgRunState` owned lists; no inventory UI/grid in this slice.
- Cross-scene state uses a static `RpgRunState` (explicitly not a save system) so scene reloads in the slice stay self-contained.
- UI readability polish: switched to `Kenney Mini` with runtime `SpriteFont.Spacing = 2` (restores word/letter gaps that the raw XNB glyph advances collapse), bright high-contrast text colors on clean dark backdrop panels, three icon-aligned equipment rows with `[Q]`/`[R]`/`[F]` hints, a right-side quest panel that fits the full text, a bottom controls legend, and a taller dialogue panel with word wrapping.
- Hero polish: the `hero.png` up-facing frames (2/3) are back-of-head views derived from the down frames instead of vertical flips; `hero.animtree` keeps the same 8 states/frames.
- Dungeon atmosphere uses the engine lighting pass: low blue `DungeonAmbient` fill plus warm torches, a cool `SlimeGlow`, golden `SunSigilGlow`, and a moving lantern `PointLight2D` on the Dungeon `Player`; Town has zero light components so `LightingSystem` skips the pass.

### Open items / future work

- Save system (serialize run state to disk), inventory grid, additional quests (engine/`QuestTracker` already supports `Defeat` objectives), music loop and wiring `sfx_talk.wav`, optional title/credits cards.
- Optional MCP/live viewport screenshot verification was not run for this slice; current verification is headless tests + builds. Note `docs/10-known-issues.md` still tracks a packaged-desktop lighting render issue; verify Dungeon lighting visually in the target host before shipping a packaged build.

## See also

[../00-status-and-scope.md](../00-status-and-scope.md) · [../02-ecs.md](../02-ecs.md) · [../04-databases.md](../04-databases.md) · [../09-build-and-content.md](../09-build-and-content.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) · [../31-mcp-authoring-gaps-plan.md](../31-mcp-authoring-gaps-plan.md) · [25-platformer-template.md](25-platformer-template.md) · [27-isometric-tactical-template.md](27-isometric-tactical-template.md) · [28-card-roguelite-template.md](28-card-roguelite-template.md) · [29-doomlike-raycast-template.md](29-doomlike-raycast-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md)
