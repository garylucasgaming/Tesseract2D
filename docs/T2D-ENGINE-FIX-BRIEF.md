# Tesseract2D Engine Fix Brief — AI CLI/MCP Workflow Test Run

**Source of findings:** An AI-driven test session (2026-12-13/14) that built a simple
2D platformer in the project `D:\GameDevelopment\TestFolderEngine\aitest\aitest2`
purely through the AI bridge: `t2d dispatch` CLI + `t2d serve-mcp`. Every command,
input, and response referenced below was actually executed against the editor.

**Fix session working notes:**
- Full raw issue-by-issue log with exact commands/responses: `t2d-workflow-issues.md`
  in the project root (same folder as this file). This brief summarizes and prioritizes.
- Engine source appears to live at `D:\GameDevelopment\Tesseract2D` (per crash stack
  paths: `Engine.Frontend\Shell\LauncherWindow.cs`, `Engine.Frontend\Program.cs`).
- Crash log: `C:\Users\Gary\AppData\Local\Tesseract2D\crash-20261214-000444.log`.
  Editor logs: `C:\Users\Gary\AppData\Local\Tesseract2D\logs\editor-*.log`.
- The project `aitest2` is left mid-build intentionally (a `Tiles.database` exists
  with 9 rows; the map sidecar is stale). It is usable as a reproduction
  environment — see "Reproduction recipes" at the bottom.

---

## PART 1 — P0: Editor crash (data loss + native crash)

### What happened
While the AI agent was configuring/painting the active tilemap via CLI dispatch,
the editor crashed with an unhandled terminating exception:

```
[Unhandled (terminating)] 2026-12-14T00:04:44
System.ApplicationException: Native code exception. Error # 997  (ERROR_IO_PENDING)
 ---> System.Runtime.InteropServices.SEHException (0x80004005)
   at Photino.NET.PhotinoWindow.<Photino_SendWebMessage>g____PInvoke|53_0(...)
   at Photino.NET.PhotinoWindow.Photino_SendWebMessage(IntPtr instance, String message)
   at Photino.NET.PhotinoWindow.<Photino_WaitForExit>g____PInvoke|56_0(IntPtr)
   at Photino.NET.PhotinoWindow.Photino_WaitForExit(IntPtr instance)
   at Photino.NET.PhotinoWindow.<WaitForClose>b__369_3()
   at Photino.NET.PhotinoWindow.Invoke(Action workItem)
   at Photino.NET.PhotinoWindow.WaitForClose()
   at Engine.Frontend.Shell.LauncherWindow.Run()  (LauncherWindow.cs:92)
   at Engine.Frontend.Program.Main()              (Program.cs:362)
```

The crash is in the **frontend shell**: sending a web message to the WebView2 UI
via PInvoke, from the window's work-item pump. The CLI reported no error payload —
it just started failing with "No editor AI bridge is listening on the pipe" (exit 2).

### Sequence immediately before the crash (all succeeded silently)
1. `map.tile.size {"tileSize":19,"scale":1}` on the active map — picker JSON clean.
2. `map.tileset.set {"mapName":"Level1","tilesetPath":"Assets/Textures/tilemap.png"}`
   — picker resolved textureWidth 379 / textureHeight 170.
3. Two `command.batch` + `viewport.screenshot` combos (small, 2-3 requests) — fine.
4. **Final dispatch: a 54-request `command.batch`** = 27× `map.tile.custom-value.set`
   (tileIndex → tileIndex+1) + 27× `map.tile.type.set` (rebinding tile indexes to
   database rows). This is the suspected trigger. Bridge died during/around it.

### Suspected root causes (fix both)
1. **Oversized `Photino_SendWebMessage` payloads.** The tilemap command responses
   (picker JSON) are already very large (~8KB+ each: full grid values + type
   bindings + visible-map list are echoed back on every response). A 54-result
   batch response may be several hundred KB. Sending that in one
   `Photino_SendWebMessage` call crashes the native bridge.
   → **Fix: chunk large web messages** (e.g. ≤64KB slices with a reassembly
   protocol) or trim picker/response payloads (send deltas instead of full state).
2. **`BindTile` calls `map.RebuildTileDataGrid()` per bind** (observed in
   `MapToolService.cs`). 27 rebuilds inside one batch = heavy repeated work on the
   UI thread while UI messages are in flight.
   → **Fix: defer `RebuildTileDataGrid` to once per batch/command completion.**

### Secondary P0: unclamped tile source rect
Map renderer (verified in engine source: map renderer slices the tileset uniformly
by `map.TileSize`; `TileDisplayResolver`/`TileMapRenderSystem`) computes
`textureColumns = floor(379/19) = 19` and source rects without clamping. For the
170px-tall `tilemap.png`, row 8's source rect is y=152..171 — **1px past the
texture**. Any render/attachment of row-8 indexes is a latent native crash, and the
trailing partial tile column (x=361..379, 18px of a 19px pitch) is silently dropped.
→ **Fix: clamp `SourceRect` to texture bounds, and/or reject tileSize values that
don't divide cleanly with a clear error message.**

### Related P0/P1: no persistence of editor-side session state (ISS-025)
`Tiles.database` survived the crash because databases auto-save on mutation. But
map rename / tileSize / tileset binding / tile-index bindings / painted probes all
lived only in editor memory; the map sidecar (`<Scene>_<Map>.yaml`) is only written
on `scene.save`. A crash mid-session silently loses an hour of work with no journal.
→ **Fix: persist map mutations to the sidecar as they happen (or maintain an
undo/journal the AI can replay), and make `scene.save` semantics obvious.**

---

## PART 2 — P1: Robustness of the AI bridge (crash-adjacent)

| # | Issue | Fix suggestion |
|---|-------|----------------|
| ISS-001/009 | Curated MCP tools fail with opaque `Error: An error occurred invoking '<tool>'` — happens when editor is down AND (worse) on brand-new sessions with the editor up. CLI `dispatch` over a fresh connection works seconds later. | Surface pipe connect/retry state in MCP tool errors; retry on first call; add a cheap `editor.status`/ping command. |
| ISS-008 | MCP connection does not survive an editor restart within an already-connected session (stale pipe, same opaque error). | Auto-reconnect the pipe on failure; expose connection state. |
| ISS-002 | `input_actions_list`: `configPath` documented as optional ("omit for project default") but registered as REQUIRED — `{}` is rejected with `configPath: Missing key`. | Give it a real default or make it truly optional in the curated registration. |
| ISS-013/022 | CLI dispatch breaks on JSON values containing spaces (e.g. map named "Untitled Map") when driven from PowerShell; `cmd /c` with escaped quotes works, so it is the PowerShell→CLI arg boundary. | Fix arg marshaling; ship a `--file` input (see ISS-024). |
| ISS-024 | 48-request batch passed as one CLI arg fails with "The command line is too long" (8KB cmd limit) — silent no-op, nothing executed. | Support `t2d dispatch <id> --file req.json` (file/stdin request payloads). |
| ISS-016/020 | See Part 1. | — |

---

## PART 3 — P1: Schema & documentation gaps (agents mis-drive the API)

| # | Issue | Fix suggestion |
|---|-------|----------------|
| ISS-003 | `files.createScript` requires `kind` but the manifest never enumerates valid values (Script/Component/DataComponent/... only in curated-tool prose). | Add enum/description of template kinds to the manifest. |
| ISS-005 | Manifest input schemas use `enumValues` instead of standard JSON Schema `enum`; strict validators miss enums, so agents pass values that get rejected. | Emit standard `enum`. |
| ISS-004 | `t2d describe` labels file-writing asset commands (`spritesheet.save`, `song.create/save`, `curve.save`, `timeline.save`, `database.save`) as `read` though they write project files. | Correct read/write flags. |
| ISS-007 | `requiresEditorMode` semantics are ambiguous (`scene.create`, `selection.set`, `map.paint.mode.set` are read-only + editor-mode). What fails without a foreground editor? Is headless authoring possible? | Document per command; consider a headless authoring mode. |
| ISS-010 | `property.describe` exposes no default values (agents can't know e.g. CharacterController gravity defaults; the one known default — TransformComponent Scale = 4, not 1 — is only in AGENTS.md prose). | Add `defaultValue` to the describe output and manifest. |
| ISS-015 | `spritesheet.keys` returns only asset names, no slice keys/indices despite the name. | Rename or return per-slice keys/indices. |
| ISS-017 | Tile painting is gated on UI state: `map.tile.value.set` → `EditorCommandBlocked: "Tile painting requires Tile Paint mode, an open Tilemap tool, and an editor simulation state."` — and `map.paint.mode.set` itself is blocked until `viewport.mode.set {"mode":"TilePaint"}` is issued first. Nothing documents this ordering. | Document the gate; auto-enable paint mode when painting programmatically. |
| ISS-018 | `map.tile.size` semantics undocumented: renderer slices uniformly by `map.TileSize` only; `scale` is tile-picker preview only; grid value 0 = empty; grid value → sheet index resolves via `TileProperties` (custom values), default identity; spritesheet metrics are not involved in map rendering. | Document in the tools guide. |
| ISS-021 | Path-form rules are inconsistent: spritesheet `texturePath` MUST be a bare asset key (`tilemap`, file path → textureIssue "missing"; ISS-012), but `map.tileset.set` did NOT resolve with the bare key (textureWidth 0) and only worked with the file path `Assets/Textures/tilemap.png`. | Accept both forms everywhere, or document per command. |
| ISS-006 | Irregular tileset dimensions (379x170, 224x74, 199x74) require trial-and-error slicing with `spritesheet.save` (cellWidth/spacing/margin), no metric auto-detect or slice preview. | Auto-detect grid metrics; add `spritesheet.slicePreview` (overlay image / cell count). |

---

## PART 4 — P2: API behavior nits

| # | Issue | Fix suggestion |
|---|-------|----------------|
| ISS-011 | `spritesheet.save` does not upsert by name — re-saving the same name creates `Name (2).sprsheet` silently. | Upsert by name, or error loudly. |
| ISS-014 | `SpriteComponent` property typo: `SprteOrigin`. | Fix name (keep alias for old scenes). |
| ISS-023 | `database.row.add` ignores `displayName` supplied in its input; name must be set afterwards via `database.row.set`. (Also confirmed: `Tags` rawValue is comma-separated plain text, e.g. `"Solid,Ground"`.) | Accept display name on row.add; document Tags serialization. |

---

## PART 5 — Things that worked well (keep/regression-test these)

- CLI `dispatch` with a fresh pipe connection is reliable end-to-end (the AI's
  primary path throughout).
- `command.batch` with small batches (≤10 simple requests) worked repeatedly.
- Databases auto-save on mutation; row fields settable via `database.row.set` with
  plain-text raw values (`true`, `"tilemap"`, `"Grass"`, `"Solid,Ground"`).
- `spritesheet.save` + `spritesheet.get` returned consistent computed columns/rows/
  cellCount; texture keys are bare names.
- `viewport.screenshot` produced usable images for agent-side visual verification.
- `t2d describe` + `t2d-command-manifest.json` (228 commands) is a usable catalog;
  a `doctor` verb exists (correctly reported "No editor AI bridge is listening").

## Reproduction recipes (for the fix session)

1. **MCP-vs-CLI reliability (ISS-001/008/009):** start editor, run
   `t2d dispatch map.list '{}'` (works) and any curated MCP tool in a fresh MCP
   client session (fails with opaque error). Compare.
2. **Paint-mode gate (ISS-017):** `map.tile.value.set` directly → blocked; then
   `viewport.mode.set {"mode":"TilePaint"}` → `map.paint.mode.set {"enabled":true}` →
   painting works.
3. **Crash repro (ISS-016/020):** bind ~27 tile indexes in ONE
   `command.batch` of mixed `map.tile.custom-value.set` + `map.tile.type.set`
   requests on a map with a bound tileset/database, watch picker/batch payloads
   go to the UI. (Crashed once at 2026-12-14 00:04:44; treat as intermittent.)
4. **SourceRect overrun (ISS-019):** map with `tileSize 19` + 379x170 tileset;
   render or inspect row-8 tile indexes (y=152..171 > 170).
5. **Space-in-name (ISS-013):** any command with a value containing a space,
   driven from PowerShell (`& T2D.Cli.exe dispatch map.rename '<json-with-space>'`);
   compare with `cmd /c` form.
6. **State loss (ISS-025):** perform map mutations via dispatch, kill the editor,
   restart — observe sidecar file still stale.

## State of the test project (aitest2) at halt

- `Content/Assets/Spritesheets/`: `LevelTiles.sprsheet` (tilemap.png, 18x18+1,
  20x9), `Characters.sprsheet` (24x24, 9x3), `Backgrounds.sprsheet` (24x24, 8x3).
- `Content/Assets/Databases/Tiles.database`: 9 rows (Grass, Dirt, Platform,
  Ladder, Hazard, Gem, Coin, Goal, Decor) bound to TileDataComponent, with
  hasCollider/Tags set (TileType enum discovered: Water, Air, Grass, Stone).
- Map: stale empty `Main_Untitled_Map.yaml` sidecar; tileset/database bindings and
  any painting were lost in the crash and must be redone (see recipes).
- Next planned phases (unstarted): player entity + animtree + input config;
  gameplay scripts (Collectible/GameManager/CameraFollow); background + music;
  simulation verification.

Priority order suggestion: Part 1 (crash + persistence) → Part 2 (bridge
reliability) → Part 3 (schema/doc gaps) → Part 4.
