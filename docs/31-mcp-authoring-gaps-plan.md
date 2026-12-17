# 31 — Agent Authoring Gaps Plan (CLI/MCP)

Status: **Plan (not implemented)**. Opened 2026-12-14 by cross-referencing the game template plans ([templates/25](templates/25-platformer-template.md)–[templates/29](templates/29-doomlike-raycast-template.md)) against the curated MCP/CLI surface ([22-agent-mcp-tools.md](22-agent-mcp-tools.md)). Tracking entries for the new items live in [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md) §2 (D-series); this doc is the implementation plan. The authoritative tool list is always `T2D.Cli/Mcp/ToolCatalog.cs` (`Curated`) — do not trust counts repeated anywhere.

## 1. What the curated surface already covers (no work needed)

Doc 22 §6 groups: scenes, entities, components/properties, prefabs, files + script templates (`files_create_script` + `scripts_reload_types`), project/manifest, builds (`content`/`scripts`/`package`), spritesheets, animation trees, timelines, input + monitor, GameEvent wiring + `scenegraph_validate`, tilemaps + rulesets (incl. `gridType: Isometric`), simulation/test-runner/lifecycle, undo/screenshot/dirty, songs/mixer, plus read-back (`hierarchy_get`, `map_tile_data_get`) and the `command_describe` / `t2d_dispatch` / `t2d_batch` passthrough. The gaps below are what the template plans surfaced on top of this.

## 2. Gap inventory

| ID | Gap | Type | Templates hit | Tracked |
|---|---|---|---|---|
| D1 | `database.*` dispatch-only, not curated | curation — landed 2026-12-14 | all; heaviest 26, 28 | [23 §2](23-mcp-tooling-backlog.md) |
| D2 | `graph.*` dispatch-only, not curated | curation | 26 (dialogue graphs), 28 (run maps) | 23 §2 |
| D3 | Dialogue state not readable by agents | verification | 26 | 23 §2 |
| D4 | Shader authoring depth unverified beyond ShaderGraph "simple cases" | audit → decision | 25, 27, 28 | 23 §2 |
| M10 | `viewport_screenshot` not first-frame deterministic | verification | all; critical 29 | 23 §1 |
| N1b | Editor content cache stale after a content pass | verification | all import flows | 23 §1 |
| N4 | Spritesheet edit-mode render unconfirmed | verification | 25, 26, 27 | 23 §1 |

M10/N1b/N4 are already specified in [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md) §1; they are template-blocking prerequisites, and this plan only sequences them (§4) — it does not re-specify them.

## 3. D-series design

### [x] D1 — Curate `database.*` into the MCP surface

Status: landed 2026-12-14. Curated six tools in `ToolCatalog.cs` (Databases
group) + `ToolBridge.cs`: `database_list`/`database_get` *(r)* (backing
`database.list`/`database.describe`), `database_create`, `database_row_add`,
`database_row_set`, `database_row_remove`; `database.create` joins the original
five because the done criterion (author a database with curated tools only) has
no other path. `database_save` verdict: **not needed** — create and every row
mutation auto-save the bound asset (`Editor.Backend/Databases/DatabaseCommands.cs:268,291,326,342`).
Tests: `T2D.Cli.Tests/ToolBridgeCuratedTests.cs` (`DatabaseTools_*`); done
criterion verified live against a scratch project via the runbook custom-pipe
flow (doc edits in [22-agent-mcp-tools.md](22-agent-mcp-tools.md) §6).
- **Done:** an agent authors a database + rows with curated tools only and verifies via `database_get`.

### [x] D2 — Curate `graph.*` into the MCP surface

Status: **landed, done criterion fully met** (2026-12-14). Curated `graph_list`/`graph_get`/`graph_node_types`/`graph_validate`/`graph_save` plus the approved follow-up minimal `dialogue.*` subset (`dialogue_list`/`dialogue_save` — the hooked save that bakes a line node's per-choice flow ports). Live-verified per the runbook custom-pipe flow with curated tools only, no `t2d_dispatch`: dialogue rows via the D1 database tools → `graph_save` line chain (validates clean) → `dialogue_save` branching graph → `graph_validate` **0 issues** → `graph_get` round-trips the baked `choice0/choice1` ports (`docs/22-agent-mcp-tools.md` §6 records both recipes + sharp edges).
- Tests `T2D.Cli.Tests/ToolBridgeCuratedTests.cs` (`GraphTools_*`, `DialogueTools_*`); decision recorded as landed in doc 23 §2 D2. Remaining `dialogue.*` commands (`open`/`rowSchema`/`sampleDatabase`) deliberately stay dispatch-only.

### [x] D3 — Dialogue state read-back

Status: resolved 2026-12-15. `property_get`/`property_describe` do not expose the runner accessors (get-only + `[HideInInspector]`; `Editor.Backend/Properties/PropertySchemaService.cs:340,399`) — verified live during `simulation_play`: both reads fail with "not exposed" while a plain property reads fine.
- Took option (b) — no new tool surface: test-runner assertion recipe documented in doc 22 §6 ("Dialogue state read-back"), referenced from [templates/26](templates/26-topdown-rpg-template.md) §6.
- Verified live: `testrunner_run Engine.Tests` through the editor pipe → 942 passed / 0 failed (`DialogueSessionTests` asserts the `DialogueSession` state the accessors delegate to).
- **Done:** an agent can assert dialogue state in the verify loop without screenshots.

### [x] D4 — Shader authoring depth audit

Status: audit landed 2026-12-14 (details in [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md) §2 D4). Verdict: all three needs COVERED by the dispatch-only surface — no curation decision, no raw-asset-authoring fallback needed. Doc 22 §6's "`shader.*` node ops (dozens of node constructors)" is a loose name for `JuiceFxNodeRegistry` node *types* (`Editor.Backend/Shaders/Codegen/JuiceFxNodeRegistry.cs:253-849`), not commands; the actual authoring path is `juicefx.save`/`validate` + `shader.reloadEffects` + `shader.params.*` over `t2d_dispatch`, compile-gated (`JuiceFxShaderService.cs:159-214`).
- Recipes: water shimmer ([templates/25](templates/25-platformer-template.md) §4), fog-of-war mask feed ([templates/27](templates/27-isometric-tactical-template.md) §4), foil/hover ([templates/28](templates/28-card-roguelite-template.md) §3).
- Live-verified through content build on a scratch project; found the `shader.params.set` JsonElement value-coercion bug (values coerce to 0 on all dispatch paths — needs its own fix item; see 23 §2 D4). Phase 2's "D4 outcome if tooling is needed" is moot.

## 4. Implementation order

1. **Phase 0 — verify (no new tools):** D3 `property_get` behavior; D1/D2 command surface + schema capture; D4 audit. Findings appended to doc 22 §6.
2. **Phase 1 — curation:** D1 first (every template needs it), then D2. Tests mirror the existing command-test patterns (`Editor.Backend.Tests/DatabaseCommandsTests.cs`, `Editor.Backend.Tests/MapCellDataTests.cs`).
3. **Phase 2:** D3 decision + implementation; D4 outcome if tooling is needed.
4. **Phase 3 — template-blocking verification fixes:** M10 → N1b → N4 (spec already in [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md) §1); sequenced here because every template build session trips them first.
5. **Template builds:** 25 → 26 → 27 → 28 → 29 (order per [templates/25](templates/25-platformer-template.md)); each build session starts with `t2d doctor` + a fresh `t2d manifest`.

## 5. Sharp edges (all from doc 22)

- **Curated tools register once at MCP-server startup** (doc 22 §4): after landing D1/D2 the MCP server must be restarted to expose them — call this out in release notes.
- **Editor-mode guard:** scene mutation commands are rejected while playing (doc 22 §10) — verify loops stop-then-edit.
- **GameEvent matching is case-sensitive**; `gameevent_set` validates, raw `property_set` does not.
- **Single source of truth:** new curated tools are added to `ToolCatalog.cs` `Curated` and doc 22 §6 in the same change.
- The `MutatesScene: false` + `ProjectFilesChanged` rule ([08-react-editor-boundary.md](08-react-editor-boundary.md)) is scoped to the `files.*` asset-file commands (`ProjectFileCommands.cs:90-181`). Session-working-state write commands are instead `MutatesScene: true` + their own change event — database writes emit `DatabaseChanged` (`Editor.Backend/Databases/DatabaseCommands.cs:147,161`), ruleset writes emit `MapTileChanged` (`Editor.Backend/Maps/TileRulesetCommands.cs:53,69,170`) — and are blocked while playing (doc 22 §10). D1 already follows this; D2's graph commands should too.

## See also

[22-agent-mcp-tools.md](22-agent-mcp-tools.md) · [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md) · [templates/25-platformer-template.md](templates/25-platformer-template.md) · [templates/26-topdown-rpg-template.md](templates/26-topdown-rpg-template.md) · [templates/27-isometric-tactical-template.md](templates/27-isometric-tactical-template.md) · [templates/28-card-roguelite-template.md](templates/28-card-roguelite-template.md) · [templates/29-doomlike-raycast-template.md](templates/29-doomlike-raycast-template.md) · [templates/30-licensing-and-credits.md](templates/30-licensing-and-credits.md)
