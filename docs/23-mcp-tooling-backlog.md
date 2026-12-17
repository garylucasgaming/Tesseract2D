# 23 — MCP tooling backlog (post test-run triage)

Triage of the 2026-12-13 agent test run that used the MCP/CLI workflow to author a
scene end to end (textures, tilemap, databases, input, scripts, audio). Every claim
below was re-verified against source on 2026-12-13; verdicts and anchors are per item.
P1 and P2 landed 2026-12-13 (see Archived); P3 stays decision-gated. Canonical status
lives in [00-status-and-scope.md](00-status-and-scope.md); tool surface reference is
[22-agent-mcp-tools.md](22-agent-mcp-tools.md).

Item shape follows the repo to-do convention: one Status line (criterion, what is
confirmed, what remains) plus 1–3 anchored bullets.

## Archived

- [x] M1 — Propagate real failure messages through the MCP pipe — `AiCommandHost` prefers `result.Message`; `"Command failed."` remains a CLI-side fallback only.
- [x] M2 — map.tileset.set + map.database.set — write commands registered with asset-key schema descriptions; serializer round-trip in MapCellDataTests.
- [x] M3 — Curate existing read-back commands into the MCP surface — `hierarchy_get` + `map_tile_data_get` curated; § 6 read-back notes landed in doc 22.
- [x] M4 — Entity-reference properties in property.set (FollowTarget) — `PropertySchemaKinds.GameObject` resolves GUIDs via `_entityResolver`; round-trip test.
- [x] M5 — Stamp tile data when painting after a row binding — `SetValue` stamps the bound row's clone on empty cells; test in MapCellDataTests.
- [x] M6 — Auto-save tile database rows on mutation — row add/set/remove save the bound asset; test in DatabaseCommandsTests.
- [x] M7 — Fill input schema property shapes — `map.*`, `build.jobs.*` (incl. the new `content` kind) and the `input.binding.add` binding object carry `properties`.
- [x] M8 — log.replay filters — optional `severity`/`keyword`/`limit` filtered in the handler; LogReplayCommandTests.
- [x] M10 — viewport.screenshot waitForFirstFrame (landed 2026-12-14) — optional `waitForFirstFrame` flag holds the capture until the first frame drawn in play mode is on the backbuffer (`ShaderPreviewService.TryDrainScreenshotJobs`, fed `frame.PlayModeActive` pre-render from `FrontendGame.Draw`); unset behavior unchanged; timeout surfaces `first-frame-timeout`. Tests: `Engine.Frontend.Tests/ScreenshotFirstFrameQueueTests.cs`, `ViewportScreenshotCommandsTests.cs`.
- [x] N1 — Content-pipeline "nudge" job kind — `build.jobs.start` kind `content` runs discovery + `.mgcb` build with per-asset log lines; headless scratch-project test.
- [x] N2 — Tilemap/database mini-guide — "Tilemaps & their database" section added to doc 22 § 6.
- [x] M14 — Engine defaults that bit the test agent — recorded in doc 22 § 10 and the shipped ai.setup quick guide.
- [x] N1b — Editor-side content cache invalidation after a content pass (landed 2026-12-14) — the tilemap overlay ghost no longer serves stale load failures: `FrontendViewportRenderer.TilemapOverlayDrawTarget._textureCache` stamps failed loads with the built XNB's `LastWriteTimeUtc` and re-arms the load once a content pass rebuilds the asset (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:382-384,446-506`); a disposed texture retries unconditionally; not-built-yet assets stay one `File.Exists` probe per failed entry per frame instead of a per-frame `ContentManager` exception. The rest already self-heals without a completion signal: `FrontendGame.Update` re-syncs `Content.RootDirectory` from the frame every frame (`FrontendGame.cs:192-193`), `SpriteRenderSystem.LoadSprites` retries failed loads (`Engine/ECS/Systems/SpriteRenderSystem.cs:470-545`) and `TileMapRenderSystem.GetOrLoadTexture` caches successes only (`Engine/Gameplay/TileMapRenderSystem.cs:1233-1287`). The black-viewport abort family from the test run was already hardened in `47acc9b` (sprite sweep no longer aborts the frame every time). Decision-gated remainder: invalidating MonoGame `ContentManager.loadedAssets` for already-loaded keys after a re-import needs a scene-wide texture release (BF35-sweep style) in `Engine.Core` — out of scope here.

Not a backlog item, landed the same day: `ai.setup` now ships `t2d-tools-guide.md` to game
projects — a per-format authoring guide (curves, graphs, noise, dialogue, shaderfx,
timelines, rulesets, songs, etc.) with a pointer line added to the AGENTS.md section.

- [x] N4 — SpriteComponent spritesheet rendering in edit mode (landed 2026-12-14) — the
  edit-mode render path is the play-mode path: the editor viewport runs `scene.Systems.Render`
  every frame (`Engine.Frontend/Viewport/FrontendViewportRenderer.cs:129`) and
  `SpriteRenderSystem` is editor-enabled (`UsedInEditor = true`,
  `Engine/ECS/Systems/SpriteRenderSystem.cs:63`), so the assigned sheet slice renders in edit
  mode — verified live via `t2d` (entity + `SpriteComponent` + sheet, `viewport.screenshot`
  without play: SliceIndex 2 of a 4×2 sheet drew exactly that cell). The reported invisibility
  had two real causes, both fixed in `Engine/ECS/Components/SpriteComponent.cs`: (1)
  `SpriteSheetPath`/`SliceIndex` were plain auto-properties, so live edits never re-armed the
  load pass (`isSpriteLoaded` + `MarkLoadVersionDirty`, the `TexturePath` pattern) and the
  sprite kept its old/empty render until an unrelated bump — now both setters gate like
  `TexturePath`; (2) an empty-but-authored `TexturePath` called `ContentManager.Load("")` out
  of the render pass, killing the whole live frame loop ("Value cannot be null. Parameter
  'assetName'") — now treated as nothing-authored (`LoadSprite` empty-guard +
  `SpriteRenderSystem` authored-check). Engine.Tests 938 passed, Engine.Frontend.Tests 621
  passed; live regression re-verified (sheet+slice-only edits render immediately). Sharp edges
  for agents recorded in [22-agent-mcp-tools.md](22-agent-mcp-tools.md) §6: sheet keys are
  bare names (`cells`, not `Assets/Spritesheets/cells.sprsheet` — `Runtime.Spritesheet.
  ResolvePath` joins the project Spritesheets folder itself), new textures need a content
  build (`build.jobs.start kind=content`) before sprites can use them, and `component.add`
  ignores a `properties` payload (N5).

- [x] M9 — scene.reload as a first-class editor command (landed 2026-12-14) — hard reload of
  the active scene, registered as a thin alias re-dispatching the existing activate path
  (`session.Activate(activeScenePath)`, no new session logic; `Editor.Backend/Scenes/SceneCommands.cs`
  `scene.reload` block after `scene.activate`). Decision: discards unsaved editor state, same
  semantics as `scene.activate` — agents editing scene YAML through `files.*` re-open the file
  cleanly; no input, fails with a structured message when no scene is active. Curated as
  `scene_reload` matching `scene.activate`'s metadata (`T2D.Cli/Mcp/ToolCatalog.cs` Scenes group
  + `ToolBridge.SceneReload`); row added to doc 22 §6 Scenes. Tests:
  `Editor.Backend.Tests/SceneAndHierarchyCommandsTests.cs` (`SceneReloadRedispatchesActivateOnTheActiveSceneAndEmitsItsEvents`,
  `SceneReloadWithoutActiveSceneFailsWithCommandFailed`, describe-catalog assertion extended) and
  `T2D.Cli.Tests/ToolBridgeCuratedTests.cs` (`SceneTools_CuratedSpecsBindCommandsAndReadOnlyFlags`,
  `SceneTools_DispatchBackingCommandsAndInput`); plus
  `SceneReloadDiscardsUnsavedEditorState` (unsaved in-memory edits are gone after the reload —
  the on-disk file is what loads). The debug Runtime Console's runtime-host
  `scene.reload` is unrelated and untouched.

- [x] M13 — map.rename no longer orphans the on-disk map file (landed 2026-12-14) — decision:
  rename touches disk. `MapToolService.Rename` captures the old name before the in-memory
  rename, writes the new sidecar as before, then retires the orphan
  (`Editor.Backend/Maps/MapToolService.cs` `Rename`; new `MapSidecarAutoSave.Retire`, batch-aware —
  inside `command.batch` the retire joins the same deferral and runs strictly after the renamed
  sidecar is on disk). `EditorSceneSession.RetireRenamedMapSidecar` derives both file names via
  the shared `SceneSerializer.GetMapFileName`, rewrites the stale scene file's `TileMapFiles`
  list entry (quoted or unquoted, exact-line match) and deletes the old `<Scene>_<Old>.yaml`;
  a pending lenient-load recovery record on the old sidecar is backed up as `<file>.bak` first,
  same as `SaveMapSidecar`. Review-hardened: the retire only runs when the renamed sidecar is
  actually on disk (a failed batch flush keeps the old file); the scene rewrite is an atomic
  verified-temp swap like the sidecar write; the entry regexes cannot span newlines
  (`[ \t]` indent + newline-lookahead tails, CRLF-safe); and the entry match is scoped to the
  text after the `TileMapFiles:` key line. Safe fallback kept: when the scene file is absent
  the old sidecar is retired directly (nothing references it); when the old file name is NOT
  present exactly once as a `TileMapFiles` entry (or the file is not serializer-written) the
  rewrite is skipped and the old sidecar is kept (crash-reload still finds pre-rename data) —
  the pre-existing no-cleanup behavior — and the next `scene.save` normalizes the references.
  No Engine/ code changed. Tests:
  `Editor.Backend.Tests/MapCommandsTests.cs` `MapRenameMovesTheOnDiskSidecarAndRewritesTheSceneReference`,
  `MapRenameInsideCommandBatchDefersTheRetireUntilTheFlush` (retire strictly after flush),
  `MapRenameWithoutSceneFileOnDiskRetiresTheOldSidecarDirectly`,
  `MapRenameWithAmbiguousSceneReferenceKeepsTheOldSidecar`
  (scratch fixture paths; rename → old sidecar gone, new one present, scene YAML rewritten).

## 1. P3 — decisions needed / riskier items (document first, no blind changes)

### [x] M9 — scene.reload as a first-class editor command
Archived 2026-12-14: see the M9 line under Archived. Decision applied: hard reload
(discards unsaved editor state), a thin alias over the `scene.activate` path.

### [x] M10 — viewport.screenshot waitForFirstFrame
Archived 2026-12-14: flag landed; see the M10 line under Archived. `simulation.play`
returns before the first playing frame, but the screenshot command now holds for it.

### [ ] M11 — Headless tile-paint guard bypass (deferred)
Status: guard confirmed, message-surfacing handled by M1; only the bypass question remains.
- Triple lock: viewport TilePaint mode + open Tilemap tool + editor state
  (`Editor.Backend/Maps/MapToolService.cs:69-72,424,1086-1093`). Headless authoring is the main
  MCP use case, but bypassing silently weakens the guard for all callers.
- Options: auto-satisfy the mode/tool terms internally for MCP calls, or keep the guard and rely
  on M1 surfacing the reason. Product decision — revisit only if M1 alone proves too sticky.

### [x] N1b — Editor-side content cache invalidation after a content pass
Archived 2026-12-14: the stale-failure cache landed — see the N1b line under Archived.
ContentManager-wide invalidation for already-loaded (re-imported) assets stays
decision-gated.

### [x] N4 — SpriteComponent spritesheet rendering in edit mode
Archived 2026-12-14: verified live — edit mode renders the assigned slice; the real
defect behind the report (load-gating on sheet/slice edits) landed — see the N4 line
under Archived.

### [x] M13 — map.rename orphans the on-disk map file
Archived 2026-12-14: see the M13 line under Archived. Decision applied: rename touches disk —
the derived sidecar is moved and the stale scene reference is rewritten when provably safe.

### [ ] N5 — component.add silently ignores a `properties` payload
Status: confirmed live 2026-12-14 during the N4 verification (scratch editor + `t2d`).
- `AddComponent` instantiates the component with defaults and attaches it
  (`Editor.Backend/Scenes/EditorSceneSession.cs:388-411`); any `properties` object sent in the
  `component.add` input is dropped without error, so agents that batch sheet/asset assignment
  into the add call get a default (invisible) sprite and must follow up with one `property.set`
  per property.
- Touchpoint: either validate/reject unknown input keys in the command schema (fail loudly) or
  apply the payload through the property system (`property.set` path) after attach, so setter
  side effects (load-gating bumps, see N4) fire. Decide which.

## 2. Template-plan gaps (D-series) — opened 2026-12-14

New items opened by cross-referencing the game template plans ([templates/25](templates/25-platformer-template.md)–[templates/29](templates/29-doomlike-raycast-template.md)) against the curated MCP surface ([22-agent-mcp-tools.md](22-agent-mcp-tools.md)); implementation plan in [31-mcp-authoring-gaps-plan.md](31-mcp-authoring-gaps-plan.md). M10 and N1b (§1) are template-blocking prerequisites once template builds start.

### [x] D1 — Curate `database.*` into the MCP surface (landed 2026-12-14)

Status: landed 2026-12-14; implementation details in [31-mcp-authoring-gaps-plan.md](31-mcp-authoring-gaps-plan.md) §3 D1.
- Curated `database_list`/`database_get` *(r)*, `database_create`,
  `database_row_add`/`set`/`remove` (`T2D.Cli/Mcp/ToolCatalog.cs` Databases group +
  `ToolBridge.cs` `Database*` methods); `database.create` joins the original five
  because the done criterion needs database creation with curated tools only.
- `database_save` verdict: not needed — create + every row mutation auto-save
  (`Editor.Backend/Databases/DatabaseCommands.cs:268,291,326,342`).
- Tests: `T2D.Cli.Tests/ToolBridgeCuratedTests.cs` (`DatabaseTools_*`); surface doc +
  done-criterion verification in [22-agent-mcp-tools.md](22-agent-mcp-tools.md) §6.

### [x] D2 — Curate `graph.*` into the MCP surface
Status: landed. Curated: `graph_list` (r), `graph_get` (r), `graph_node_types`
(r), `graph_validate` (r), `graph_save` (`Editor.Backend/Graphs/GraphCommands.cs`,
asset-file commands — `MutatesScene: false`, only `graph.save` writes and emits
`ProjectFilesChanged`, `GraphCommands.cs:9-13,63-75`) **plus the approved
follow-up**: the minimal `dialogue.*` subset `dialogue_list` (r) +
`dialogue_save` (`Editor.Backend/Dialogue/DialogueCommands.cs`, same
asset-file metadata; `dialogue.save`'s hooked service derives and bakes the
per-choice ports that plain `graph.save` cannot). Read-back is
`graph_get`/`graph_validate`; rows are the `database_*` tools.
- Verified live (runbook §8 custom-pipe + `t2d serve-mcp` JSON-RPC driver,
  2026-12-14): dialogue rows → `graph_save` line chain validates clean →
  `dialogue_save` branching graph bakes `choice0/choice1` → curated
  `graph_validate` passes with 0 issues → `graph_get` round-trips the baked
  ports (`choice0(Take the sword)`, `choice1(Leave it)`) — full
  choice-branching authoring with curated tools only, no `t2d_dispatch`.
- The choice-port derivation hook (`DynamicOutputProvider`,
  `DialogueToolService.cs:46-52,315-344`) is wired only into the dialogue
  family (`EditorBackendHost.cs:199`), not the bare graph service (`:190`) —
  hence `dialogue_save` for any line node carrying choices. `dialogue.choice`
  is legacy; author choices as database rows. Remaining dialogue-family
  commands (`dialogue.open` migration, `rowSchema`, `sampleDatabase`) stay
  dispatch-only until a need is shown.
- Tests: `T2D.Cli.Tests/ToolBridgeCuratedTests.cs` (`GraphTools_*`,
  `DialogueTools_*`); surface doc + recipes in
  [22-agent-mcp-tools.md](22-agent-mcp-tools.md) §6.

### [x] D3 — Dialogue state read-back for agent verification (landed 2026-12-15)

Status: verified. `property_get`/`property_describe` do **not** expose the runner
accessors — they are get-only *and* `[HideInInspector]`, and the schema path only
reaches writable non-hidden members (`PropertySchemaService.cs:340,399`); live during
`simulation_play` both reads fail with "not exposed" while `GraphPath` reads fine.
- Resolution is option (b), no new tool surface: the test-runner assertion recipe in
  [22-agent-mcp-tools.md](22-agent-mcp-tools.md) §6 (test in `Engine.Tests` on the
  `DialogueSession` state the accessors delegate to; `testrunner_run`/`testrunner_status`).
- Verified live: `testrunner_run Engine.Tests` via the editor pipe → 942 passed / 0 failed;
  template reference in [templates/26](templates/26-topdown-rpg-template.md) §6.

### [x] D4 — Shader authoring depth audit for template needs (landed 2026-12-14)
Status: audit landed 2026-12-14; verdicts + recipes in the owning template docs
([25 §4](templates/25-platformer-template.md), [27 §4](templates/27-isometric-tactical-template.md),
[28 §3](templates/28-card-roguelite-template.md)); all three needs COVERED — no
tooling decision required, `juicefx.*`/`shader.*` stay dispatch-only.
- Surface: doc 22 §6's "`shader.*` node ops" is a loose name — there are no node
  commands; authoring is `files_create_script` (optional seed) + `juicefx.save`/
  `validate`/`list`/`get`/`open` + `shader.reloadEffects` + `shader.params.*` over
  `t2d_dispatch` (`Editor.Backend/Shaders/JuiceFxCommands.cs:33-63`, compile-gated
  at `JuiceFxShaderService.cs:159-214`); node types are `JuiceFxNodeRegistry` ids.
- Live-verified (scratch project, custom-pipe `t2d-d4-verify`): a water-shimmer
  graph saved through both gates (validate + temp HLSL compile), `@juicefx`
  annotation read back via `shader.params.describe`, `ShaderComponent.EffectPath`
  set via `property.set` `rawValue: "JuiceFX/D4Water"`, and the generated
  `Effects/JuiceFX/D4Water.fx` compiled to .xnb in a content build. In-game
  screenshot not captured — `viewport_screenshot` preview-timeout on the
  headless instance (M10 territory); the runtime half is covered by
  `Engine.Tests/ShaderParameterTests.cs` (`EffectPath "JuiceFX/wobble"`).
- **Bug found — fixed (2026-12-14):** `shader.params.set` could not store
  non-default values — `ShaderParamValueDto.Value` (`object?`) deserializes as
  `JsonElement` and `ShaderParameterService.ToNumber`/`ToVector` didn't unwrap
  it, so every scalar/vector value coerced to 0 on all dispatch paths (MCP
  `ToolBridge`, frontend `BackendBridge`, CLI pipe all passed the same
  `JsonElement`). Fixed at the service level: `UnwrapJson`
  (`Editor.Backend/Shaders/ShaderParameterService.cs:285`) converts
  number/string/true/false/array elements to the plain CLR values the
  coercion helpers expect (`ToNumber` `:305`, `ToVector` `:324`); already-typed
  values are unaffected. Covered by
  `Editor.Backend.Tests/ShaderParameterServiceTests.cs` (`SetUnwrapsJsonElement*`).

## 3. Refuted / stale report items (recorded, no action)

- **"map.tile.data.set requires exact-case HasCollider"** — refuted: deserialization is
  case-insensitive (`Editor.Backend/Maps/MapCommands.cs:20-22`; proof in
  `Editor.Backend.Tests/MapCellDataTests.cs:193`). The hunt was a symptom of M1's flattening.
- **"input.binding.add requires flattened device/code at top level"** — refuted: the nested
  `binding` object is the correct shape (`Editor.Backend/Input/InputActionCommands.cs:259-293`,
  `T2D.Cli/Mcp/ToolBridge.cs:724-758`); only the schema shape gap (M7) is real.
- **"command.batch is not exposed as an MCP tool"** — stale: it is exposed as `t2d_batch`,
  wired to editor-native `command.batch` (`T2D.Cli/Mcp/ToolCatalog.cs:421-425`,
  `T2D.Cli/Mcp/ToolBridge.cs:163-232`). Clarify the naming in
  [22-agent-mcp-tools.md](22-agent-mcp-tools.md) when M3/M7 touch it.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [04-databases.md](04-databases.md) ·
[22-agent-mcp-tools.md](22-agent-mcp-tools.md)
