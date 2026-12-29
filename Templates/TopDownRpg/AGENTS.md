# AGENTS.md

<!-- t2d-ai-setup:start -->
## Tesseract2D AI quick guide

Drive the editor through its MCP server (`Tools/t2d/T2D.Cli.exe serve-mcp`, or `t2d serve-mcp`
when the CLI resolves on PATH) or with `t2d dispatch <commandId> '<json>'`. Run `t2d describe`
for the live catalog; `t2d-command-manifest.json` at the project root lists every command id
with its input schema. The editor must be running — the MCP server is a thin local pipe client.

Per-format authoring details (curves, graphs, noise, dialogue, shaderfx, timelines, databases, rulesets, songs) live in `t2d-tools-guide.md` at the project root.

### Animate a sprite
`spritesheet_save` → `component_add` AnimationComponent → `property_set` to point it at the
spritesheet asset → `animtree_save` → `animtree_validate` → add `AnimTreeComponent`.

### Wire a game event / input
`gameevent_set` takes a triple `targetId|targetComponentType|methodName` (case-sensitive).
Add actions and bindings with `input_action_add` / `input_binding_add`, then handle
`InputActionComponent.OnPressed`. `scripts_reload_types` is REQUIRED after
`files.createScript` (or `files_create_script`) so the runtime sees new types.

### Tilemaps & their database
Create the database and rows first with the curated tools: `database_create`, then
`database_row_add` / `database_row_set` per row (create and row mutations auto-save
to the backing file). Wire it to the map with `t2d_dispatch`
commands `map.database.set` and `map.tileset.set` — use bare filenames, the runtime
strips folder/extension and rebuilds `Textures/<name>` asset keys. Bind tile indexes
with `map_tile_type_set`, then paint with `map_tile_value_set`: an empty painted cell
receives a clone of the bound row's data, so the database row is the tile's component
payload. Verify painted cells with `map_tile_data_get`. The database resolves by name
when the map loads; texture fields on tile rows use the same bare asset-key convention.

### Verify loop
`simulation_play` / `simulation_pause` / `simulation_stop` to run the scene,
`viewport_screenshot` to see it, `testrunner_run` for the test suite,
`input_monitor_poll` for input state.

### Sharp edges
- The `targetId|targetComponentType|methodName` triple is case-sensitive.
- The editor-mode guard blocks scene mutation while the simulation is playing.
- `ScriptComponent._isActive` defaults to false: activate the script or `Update` never runs.
- `TransformComponent` scale defaults to 4, not 1 — set scale explicitly when it matters.
- Start the editor before the MCP server so curated tools load at connect time.
- Re-run `ai.setup` to repair these configs and refresh the manifest.
<!-- t2d-ai-setup:end -->
