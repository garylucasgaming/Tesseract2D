# 23 — MCP tooling backlog (post test-run triage)

Triage of the 2026-12-13 agent test run that used the MCP/CLI workflow to author a
scene end to end (textures, tilemap, databases, input, scripts, audio). Every claim
below was re-verified against source on 2026-12-13; verdicts and anchors are per item.
P1 and P2 landed 2026-12-13 (see Archived); P3 stays decision-gated. Canonical status
lives in [00-status-and-scope.md](00-status-and-scope.md); tool surface reference is
[22-agent-mcp-tools.md](22-agent-mcp-tools.md).

Item shape follows the repo to-do convention: one Status line (criterion, what is
confirmed, what remains) plus 1–3 anchored bullets.

## Archived — landed 2026-12-13

- [x] M1 — Propagate real failure messages through the MCP pipe — `AiCommandHost` prefers `result.Message`; `"Command failed."` remains a CLI-side fallback only.
- [x] M2 — map.tileset.set + map.database.set — write commands registered with asset-key schema descriptions; serializer round-trip in MapCellDataTests.
- [x] M3 — Curate existing read-back commands into the MCP surface — `hierarchy_get` + `map_tile_data_get` curated; § 6 read-back notes landed in doc 22.
- [x] M4 — Entity-reference properties in property.set (FollowTarget) — `PropertySchemaKinds.GameObject` resolves GUIDs via `_entityResolver`; round-trip test.
- [x] M5 — Stamp tile data when painting after a row binding — `SetValue` stamps the bound row's clone on empty cells; test in MapCellDataTests.
- [x] M6 — Auto-save tile database rows on mutation — row add/set/remove save the bound asset; test in DatabaseCommandsTests.
- [x] M7 — Fill input schema property shapes — `map.*`, `build.jobs.*` (incl. the new `content` kind) and the `input.binding.add` binding object carry `properties`.
- [x] M8 — log.replay filters — optional `severity`/`keyword`/`limit` filtered in the handler; LogReplayCommandTests.

- [x] N1 — Content-pipeline "nudge" job kind — `build.jobs.start` kind `content` runs discovery + `.mgcb` build with per-asset log lines; headless scratch-project test.
- [x] N2 — Tilemap/database mini-guide — "Tilemaps & their database" section added to doc 22 § 6.
- [x] M14 — Engine defaults that bit the test agent — recorded in doc 22 § 10 and the shipped ai.setup quick guide.

Not a backlog item, landed the same day: `ai.setup` now ships `t2d-tools-guide.md` to game
projects — a per-format authoring guide (curves, graphs, noise, dialogue, shaderfx,
timelines, rulesets, songs, etc.) with a pointer line added to the AGENTS.md section.

## 1. P3 — decisions needed / riskier items (document first, no blind changes)

### [ ] M9 — scene.reload as a first-class editor command
Status: partially confirmed. No editor-catalog reload; `scene.activate` is the workaround.
- Editor catalog has only `scene.list/save/activate/create`
  (`Editor.Backend/Scenes/SceneCommands.cs:38-93`); a runtime-host `scene.reload` exists but is
  gated on the debug Runtime Console (`Editor.Backend/Diagnostics/RuntimeConsoleCommands.cs:104-114`).
- Touchpoint: alias re-dispatching `session.Activate(_activeScenePath)`; makes the yaml-edit
  fallback safe and pairs with M2/M6. Decide whether it should keep unsaved editor state or
  hard-reload like `scene.activate`.

### [ ] M10 — viewport.screenshot waitForFirstFrame
Status: partially confirmed. `simulation.play` returns before the first playing frame.
- `simulation.play` saves the scene and switches mode immediately
  (`Editor.Backend/Scenes/EditorSceneSession.cs:566-581`); screenshot takes an empty input
  schema (`Engine.Frontend/Host/ViewportScreenshotCommands.cs:44-52`) and blocks for the next
  drawn frame, not necessarily the first playing one, with editor overlays included
  (`Engine.Frontend/Host/ShaderPreviewService.cs:604-644`).
- Touchpoint: optional `waitForFirstFrame` flag on the screenshot schema; make screenshot
  verification loops deterministic.

### [ ] M11 — Headless tile-paint guard bypass (deferred)
Status: guard confirmed, message-surfacing handled by M1; only the bypass question remains.
- Triple lock: viewport TilePaint mode + open Tilemap tool + editor state
  (`Editor.Backend/Maps/MapToolService.cs:69-72,424,1086-1093`). Headless authoring is the main
  MCP use case, but bypassing silently weakens the guard for all callers.
- Options: auto-satisfy the mode/tool terms internally for MCP calls, or keep the guard and rely
  on M1 surfacing the reason. Product decision — revisit only if M1 alone proves too sticky.

### [ ] N1b — Editor-side content cache invalidation after a content pass
Status: symptom confirmed by the test run; root cause not yet located. Separate follow-up to N1.
- The test run's pipeline build produced XNBs while the editor's own ContentManager kept stale
  content roots/failures (`[Viewport] Live update failed: The directory was not found`, black
  viewport). N1 alone may not make the editor pick up new XNBs.
- Touchpoint: first locate where the editor caches content roots/loaded textures, then decide on
  invalidation or re-import after a content pass. Scope only after N1 lands.

### [ ] N4 — SpriteComponent spritesheet rendering in edit mode
Status: reported and plausible; edit-mode render path not yet verified. Engine behavior, so verify first.
- The test agent expected a spritesheet-assigned sprite to render in the editor viewport; play
  mode renders via `SpriteRenderSystem` (`Engine/ECS/Systems/SpriteRenderSystem.cs:17`) but the
  edit-mode path is unconfirmed.
- Next step: verify how the editor viewport draws sprites in edit mode, then decide between
  documenting the limitation (sharp edges) or an engine feature (edit-mode atlas slicing).
  Engine.Core change — respect the engine↔editor decoupling rules.

### [ ] M13 — map.rename orphans the on-disk map file
Status: confirmed, not started. Renaming leaves `Main_<Old>_Map.yaml` behind.
- `Rename` mutates memory only (`Editor.Backend/Maps/MapToolService.cs:246-259`); the next
  `scene.save` derives a new filename from the new name
  (`Engine/Serialization/SceneSerializer.cs:190-197,135-142`) and orphans the old file — nothing
  deletes it and scene references are not rewritten.
- Touchpoint: `MapToolService.Rename` — rename the on-disk file + update the scene YAML
  reference, or clean up via `TileMapFiles`. Decide whether rename should touch disk at all.

## 2. Refuted / stale report items (recorded, no action)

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
