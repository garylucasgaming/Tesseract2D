# 28 — Roguelite Card Game Template Plan

Status: **Implemented (vertical slice, 2026-12-16).** Ships as `Templates/CardRoguelite/` (project + `CardRoguelite.Gameplay`), per the packaging rules in [25-platformer-template.md](25-platformer-template.md) §1.

## 1. Purpose

- **Showcase:** database-driven content design (every card is a `DataComponent` row), UI-heavy screens (hand/deck/energy), drag-and-drop interaction, run-map progression via graphs, seeded generation (`NoiseComponent`), juice (`TimelineComponent`, shaders, mixer).
- **Baseline:** starting point for card builders (Slay-the-Spire-likes) and, more broadly, any data-driven game — the card effect system is the flagship "databases as gameplay content" demo.

## 2. Scope — vertical slice

- ~16 cards (attack/skill/power), energy-based turn combat vs 3 encounter types + a boss.
- Branching run-map (3-4 nodes), deck of 8 growing by card-pick rewards, 1 relic, death/win loop with a title card. No meta-progression, no save (future work).

## 3. Built-ins usage map

| Need | Built-in | Anchor |
|---|---|---|
| Card content | `DataComponent` database rows (name, cost, type, effect params); `DatabaseReference`/`DataReference` resolution | [../04-databases.md](../04-databases.md) |
| Run map | `GraphComponent` + `GraphSystem` (node per encounter; picks traverse edges) | `Engine/ECS/Components/GraphComponent.cs` |
| Hand/deck UI | `UICanvasComponent` / `PanelComponent` / `UIImageComponent` / `LabelComponent` + `LayoutComponent` | `Engine/ECS/Components/UI/` |
| Play sequencing | `TimelineComponent` (attack anims) + GameEvents | doc 22 §6 |
| Encounter seeding | `NoiseComponent` | `Engine/ECS/Components/NoiseComponent.cs` |
| Polish | `ShaderComponent` (hover glow/foil) + juice/mixer tools | `Engine/ECS/Systems/ShaderParameterBinder.cs` |
| Combat state | `StateComponent` (player turn / enemy turn) | `Engine/ECS/Components/StateComponent.cs` |

Shader recipes (D4 audit verdict: foil/hover COVERED, no new tooling — audited 2026-12-14, [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) §2 D4):

- **Foil sheen:** author via dispatch `juicefx.save` — `shader.screenUv` (or `shader.uv`) → `shader.math.add` with `shader.time` (× `shader.param.float` `SheenSpeed`) → `shader.math.sin` → `shader.math.smoothstep` → `shader.math.lerp` base/sheen colors → `shader.master` `Emission` (glow) + `BaseColor` from `shader.spriteTexture`. Save returns `effectKey: "JuiceFX/<name>"`; set it on `ShaderComponent.EffectPath` via `property.set` `rawValue`, then `shader.reloadEffects` + content build (`JuiceFxShaderService.cs:159-214` compile-gates the save).
- **Hover state is script-driven, not `shader.params.set`:** that command is `MutatesScene: true` (blocked during play, doc 22 §10), and its values store correctly via the AI surface as of 2026-12-14 (JsonElement bug fixed, [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) §2 D4). The card hover/fan system is template-local script code (`CardView`: script-driven tint/scale/tilt; `ShaderComponent.AddParameter`/`SetParameters` → applied every frame by `ShaderParameterBinder.Apply`).
- **Shaders shipped (world-space):** `foil_sheen.fx` on `Backdrop`, `hero_aura.fx` on `Hero`, `enemy_fx.fx` (`Flash` float parameter decayed by the controller on each hit) on `Enemy`, `boss_aura.fx` on `BossAura` (tinted red on enrage). `UICanvasComponent` does not bind `ShaderComponent` on UI sprites, so card hover juice is script tint/scale and shaders live on world actors/backdrop.

## 4. Engine gaps & proposed additions

- **Drag-and-drop — LANDED (2026-12-15):** `UIDragDropComponent` + `UIDropTargetComponent` (`Engine/ECS/Components/UI/`), drag handling in `UIInputSystem` (`Engine/ECS/Systems/UIInputSystem.cs` — `UpdateActiveDrag`): press inside a draggable canvas child moves the element with the mouse in the canvas's space (screen/world), release resolves the FIRST `UIDropTargetComponent` sibling under the point and fires `Dropped` (source, with `LastDropTarget` readback) + `ReceivedDrop` (target, with `LastDraggedElement`). Card hover stays script-driven as noted in §3. Tests: `Engine.Tests/UIDragDropTests.cs` + round trip in `TemplateGapComponentRoundTripTests.cs`.
- **Card fan layout:** template-local script over `LayoutComponent` (fan arc math) — genre-specific.
- **Card effect execution — template-local `CardEffectSystem` in `CardRoguelite.Gameplay`:** reads card rows and applies effects; registered in `Run.scene` `Systems:` (AQN `CardEffectSystem, CardRoguelite.Gameplay, ...`). This is deliberate: it demonstrates a data-driven rules layer built on databases, without growing the engine. Hand/reward `CardView` spawns/destroys are deferred and flushed from the system because mutating script entities during `ScriptComponentSystem.Update` re-enters the script query set.
- **Curated database MCP tools:** same D1 gap as doc 26 §4 — this template authors ~16 card rows plus enemies via dispatch-only commands.
- **UI authoring friction:** complex screens via generic `component_add`/`property_set` work but are verbose; record recipes in this doc at build time, curate helpers only if the verbosity proves painful.

## 5. Human editor workflow showcased

Database tool (cards/enemies/relics) → UI screen authoring in the viewport → Graph tool (run map) → juicefx/timeline polish → mixer.

## 6. Agent authoring workflow (MCP/CLI recipe)

1. `project_create` → `files_import` UI art → UI canvas + hand/deck/energy widgets via `component_add` + `property_set`.
2. Card/enemy/relic databases via `database.row.add` (dispatch, auto-saving) — verify with read-back.
3. Run map graph via `graph.*` dispatch; encounter picker script (`files_create_script` → `scripts_reload_types`).
4. `CardEffectSystem` script → `lifecycle_add_system`; drag-drop wiring once the engine component lands.
5. Verify: `simulation_play` + `viewport_screenshot` per encounter; `testrunner_run` for effect resolution (row → outcome assertions).

## 7. Assets (CC0 — record in [30-licensing-and-credits.md](30-licensing-and-credits.md))

Imported in this slice: `kenney_micro-roguelike` (enemy/hero/card-art tile sources) · `kenney_pixel-ui-pack` (`ui_panel.png` base panel texture) · `kenney_kenney-fonts` (`Kenney Blocks.ttf` for display headers, `Kenney Future.ttf` for body text). Template-authored CC0: `actors.png`, `cards_art.png`, exact-size UI kit (`ui_panel_title`, `ui_panel_map`, `ui_panel_reward`, `ui_panel_result`, `ui_button`, `ui_button_hover`, `ui_button_small`, `ui_node`, `ui_dropzone`, `ui_hp_bar_bg`, `ui_hp_fill`, `ui_shield_icon`, `ui_energy_orb`), dark `card_frame.png`, `boss_aura.png`, `battle_bg.png`, and all 10 synthesized WAVs under `Content/Assets/Audio/` (no third-party audio packs imported). Credits in `Templates/CardRoguelite/CREDITS.md`, license copies under `Licenses/`.

## 8. Done criteria

- Full run (title → 3 encounters → boss → win/death) playable.
- Adding a new card = adding a database row (+ effect params) with no scene edits — the demo criterion for data-driven content.
- Authored/verified via MCP; `CREDITS.md` present (doc 30).

## 9. Implementation notes (2026-12-16)

### What landed

- **Single `Run.scene`** drives five screens (`TitleRoot`/`MapRoot`/`CombatRoot`/`RewardRoot`/`ResultRoot`) from `CardRogueliteGame`: title → map → combat/rest/treasure → reward → boss → victory/defeat. UI is hidden by zeroing each UI descendant's `TransformComponent.Scale` (+ disabling UI input), since `UICanvasComponent.Render` ignores `UIElementComponent.IsActive`/`isEnabled` and draws every descendant at its own transform.
- **Databases:** `Cards.database` (16 rows: 3 Basic starter cards + 13 reward-pool Attack/Skill/Power cards), `Enemies.database` (GoblinScout, Sporeling, BoneGolem elite, LichKing boss with enrage at 50% HP), `Relics.database` (EmberIdol +1 first-turn energy). Starter deck is 8 cards (4 Strike / 3 Guard / Spark); each encounter draws 5 per turn, 3 energy, 8-card hand cap.
- **Run map:** `Graphs/run_map.graph` (6 `map.room` nodes, 8 edges, 4 floors: Goblin Scout → Spore Cavern/Campfire → Bone Colosseum/Cursed Vault → Lich Throne) read through `GraphComponent`/`GraphSystem`; room buttons are authored UI with `RogueliteButton` action routing.
- **Polish:** `Timelines/battle_flow.timeline` (`CardPlay` / `EnemyStrike` event chains fire impact/finish callbacks on `CardRogueliteGame`); `Noises/run_seed.noise` perlin sampler derives deck/reward seeds via `NoiseComponent`; `AnimTrees/hero.animtree` states `idle/attack/hit/cast` driven from `StateComponent`; enemy `AnimationComponent` cycles 2 actor frames; 4 compiled `.fx` shaders; drag-and-drop via `UIDragDropComponent`/`UIDropTargetComponent` (drag card to `PlayZone`); 10 synthesized WAVs wired through `AudioComponent` (`MusicLoop` looping).
- **Scene-context resolution:** `TimelineComponent.Play()` resolves paths through ambient `EngineContext.Current` (null in standalone headless hosts), so the template loads its timeline via `TryGetTimeline(out window, scene.Context)` and starts `TimelineChainPlayback` directly; `NoiseComponent.Sample01` similarly receives the scene context.

### Play-mode gotchas

- **Authored `Camera` entity:** the scene carries `Camera` with `GameCameraComponent` (`IsPrimary: true`, `Zoom: 1`, centred at `0,0`, dark `BackgroundColor`). Without a scene camera, editor Play mode keeps using the shared editor camera (world can frame off-screen); headless tests don't render, so the suite now asserts `Scene.HasActiveCamera` and camera settings.
- **ASCII-only runtime text:** the compiled `Kenney Blocks` SpriteFont covers ASCII; any non-ASCII character in a label or runtime string makes `SpriteBatch.DrawString` throw inside the editor live-render pass, which silently falls back to the viewport placeholder (dark ambient-glow quadrant + pink accent block). `CardRogueliteTemplateTests` scans template scripts/scene/databases for non-ASCII characters.
- **Readable font tracking + two-font roles:** `Kenney Blocks` is used only for display headers/logo (title, map title, node titles, enemy name, reward/result titles, card cost); `Kenney Future` carries all body/HUD/card text. Both compiled SpriteFonts are 12px and need runtime `SpriteFont.Spacing = 2f` (applied every frame by `RogueliteUi.TuneFonts`) or glyphs collapse. Body/UI labels use `TextSize` 48 (1:1 with the compiled font under the editor's PointClamp screen batch — smaller sizes drop glyph rows), display labels 48-84, card title 44 / desc 40 / cost 48.
- **UI kit + palette:** exact-size dark-navy textures (`ui_panel_title/map/reward/result`, `ui_button`, `ui_button_small`, `ui_node`, `ui_dropzone`, `card_frame`, `ui_hp_bar_bg`, `ui_hp_fill`, `ui_shield_icon`, `ui_energy_orb`) generated for the 1280x720 layout: 720x292 drop zone, 164x224 cards. Accent gold/cyan/red on warm-white text.
- **Hotkeys:** number keys `1`-`8` (plus `0` for slot 9, top row or numpad) play the matching left-to-right hand card through the same `TryPlayCard` path as drag-drop (`CardRogueliteGame.TryGetHotkeySlot`); hand cards show a cyan slot digit in the top-right corner, and the title/arena hints mention `[1]-[8]`.
- **World-space-style combat HUD:** `CardRogueliteGame.LayoutCombatWorldUi` projects actor world positions into UI coordinates each frame (using the live viewport centre): HP bars + armor shield badges sit above the hero and enemy sprites, enemy name/intent/status float above its bar, an energy gem sits bottom-left, and turn/relic/log text hugs the top edge. No large top HUD bar or enemy info panel remains. Bars use `Origin TopLeft` sprites (UI canvas sprite origin handling is output-pixel-based), with neutral white fills tinted green/coral via 0..1 `SpriteComponent.Colour`.
- **UI canvas sprite origin gotcha:** centered spritesheet icons with `Size > source cell` misplace drastically because `UICanvasComponent.Render` passes `OriginVector` (output pixels) as the texture-pixel origin. Card art icons therefore use `Origin TopLeft`, 48x48 cells, with `CardView.LayoutChildren` positioning their top-left so the visual centre tracks the card's art window under fan rotation.
- **UI canvas tinting is 0..1:** `UICanvasComponent.Render` passes `SpriteComponent.Colour` to `new Color(r,g,b)` where values are normalized 0..1, so bytes like 255 or 58 clamp to white. Map node state tints (`RogueliteButton.BaseTint`), button hover tints, and card type tints all use 0..1 values; authored panel colours are `(1,1,1)` since the textures are pre-colored.
- **Every authored UI label needs its own `TransformComponent`:** the UI canvas draws every label at its own `WorldPosition`/scale (flat, ignoring parent transforms). Labels saved without a transform are normalized to the `TransformComponent` defaults (`0,0`, scale `4`), stacking every text at the top-left corner. All 43 labels now carry explicit top-left screen positions with unit scale; tests assert their world positions/scales.
- **UI text colors** are `0..1` vectors while `SpriteComponent.Colour` values are `0..255` bytes, matching existing engine/template conventions.

### Verification

- `Engine.Tests/CardRogueliteTemplateTests.cs`: 13 headless tests green (manifest/databases/graph/noise, title/map/combat UI clicks, real drag-to-play, enemy turn, pure `CardEffectSystem.ResolveCard` rules incl. synthetic out-of-database row, reward/campfire/treasure/boss-relic route, full victory run + defeat run, credits/licenses/assets, audio/animation).
- Content build via `Editor.Content` (`EditorContentBuildService.BuildAsync`, DesktopGL): 48 succeeded, 0 failed; outputs in `Content/Bin/Content` (Textures 10, Audio 10, Effects 4, Fonts 1, Spritesheets 2, AnimTrees 1, Graphs 1, Noises 1, Timelines 1, Databases 3, Scenes 1, Scripts 10).
- `Source/CardRoguelite.Desktop/CardRoguelite.Desktop.csproj` builds (DesktopGL host); `scripts/build.ps1` includes the gameplay project.

### Open items

- No save/meta-progression (out of slice scope, matches §2). `CardRogueliteGame` owns run state in memory; restarting resets the run.
- Adding a new card is one `Cards.database` row with the existing parameter fields (no scene/code edit). A new encounter type would add a `map.room` node in the graph plus a screen/room branch.

## See also

[../04-databases.md](../04-databases.md) · [../22-agent-mcp-tools.md](../22-agent-mcp-tools.md) · [../23-mcp-tooling-backlog.md](../23-mcp-tooling-backlog.md) · [../31-mcp-authoring-gaps-plan.md](../31-mcp-authoring-gaps-plan.md) · [25-platformer-template.md](25-platformer-template.md) · [26-topdown-rpg-template.md](26-topdown-rpg-template.md) · [29-doomlike-raycast-template.md](29-doomlike-raycast-template.md) · [30-licensing-and-credits.md](30-licensing-and-credits.md)
