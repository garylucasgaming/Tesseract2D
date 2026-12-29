# Tesseract2D per-format tool guide

Companion to the AI quick guide in `AGENTS.md`. Curated MCP tool ids are snake_case
(`scene_save`); every other command is dots-form (`scene.create`) and runs through
`t2d_dispatch` (MCP) or `t2d dispatch <id> '<json>'` (CLI). Discover exact input
shapes with `t2d describe` or `t2d-command-manifest.json`. `.nodetype.yaml`
descriptors and legacy raw data extensions are read-only — no authoring commands.

## Scenes & entities
`.scene` is YAML. `scene.create` / `scene.save`; curated `scene_list`,
`scene_activate`, `scene_save`, `scene_create`. `hierarchy_get` backs
`hierarchy.refresh` — re-discover entity ids after `scene_activate`. Prefabs:
`prefab.create` / `prefab_instantiate`; instantiate consumes the prefab, there is
no in-place prefab editor.

## Tilemaps
Maps live in a sidecar `<Scene>_<Map>.yaml` written by scene save. `map.create`,
`map.resize`, `map.tileset.set` / `map.database.set` — use bare filenames, the
runtime rebuilds `Textures/<name>` asset keys. Paint `map.tile.value.set`, bind
`map.tile.type.set`, verify `map.tile.data.get`. Curated: `map_tile_value_set`,
`map_tile_type_set`, `map_tile_data_get`, `map_tile_data_set`, `map_create`,
`map_resize`, `map_list`, `map_set_active`.

## Tile databases
Curated: `database_list` / `database_get` (reads), `database_create`,
`database_row_add` / `database_row_set` / `database_row_remove` — create and every
row mutation auto-save the bound `.database` asset, so there is no `database_save`
tool. Bind to a map with `t2d_dispatch` `map.database.set`; row fields must exist
on the row's data-component type.

## Tile rulesets
`.tilerules.yaml` via `map.ruleset.create` / `map.ruleset.save` plus family /
variant / override / animation subcommands. 10 curated `map_ruleset_*` tools. The
ruleset auto-saves its bound asset.

## Graphs
`.graph` is a versioned typed-node graph. `graph.save` requires `name`, `nodes`,
`edges`; node `type` ids come from `.nodetype.yaml` descriptors and ports are
stamped server-side — never supply ports. `relativePath` must exist (mustExist) —
omit it to create a new graph. Reads: `graph.list`, `graph.get`, `graph.open`,
`graph.validate`, `graph.nodeTypes`. Dispatch-only.

## Noise
`.noise` uses the same graph DTO; the extension marks it a sampler. Save refuses
unless there is exactly one root output node. Consumed by `NoiseComponent` via
asset key; `noise.preview` runs on a worker thread. Dispatch-only.

## Dialogue
There is no `.dialogue` extension — dialogue is a `.graph` whose node ids start
`dialogue.`, usually bound to a `.database` for text rows. `dialogue.save`
(name-only creates a new graph); `dialogue.row.set` writes the bound database, not
the graph, and requires fields exposed on the database's data-component type;
`dialogue.open` runs a one-time idempotent legacy migration that can append rows to
the bound database. Reads: `dialogue.list`, `dialogue.open`, `dialogue.validate`,
`dialogue.nodeTypes`, `dialogue.databases`, `dialogue.rows`, `dialogue.rowSchema`.
Dispatch-only.

## Shader FX
`.shaderfx` is a shader graph that compiles to a generated `.fx`. `juicefx.save`
requires only `nodes` / `edges` (name and path are resolved server-side) and is
gated on validation diagnostics. Not live until `shader.reloadEffects` (emits
ShaderEffectsReloaded). `juicefx.delete` cleans the orphaned generated effect.
Per-component values via `shader.params.set`. Reads: `juicefx.list`, `juicefx.get`,
`juicefx.open`, `juicefx.validate`, `shader.params.describe`, `shader.params.get`.
Dispatch-only.

## Curves
`.curve` — f(time) curves for any `[Curve]` widget property, referenced by asset
path. `curve.save` requires `name`, `defaultMode`, `keys` (the field is `keys`,
not "keyframes"); per-key mode overrides are optional; no `path` creates a new
file under `Curves/`. Reads: `curve.list`, `curve.get`. Dispatch-only.

## Timelines
`.timeline` via `timeline.save`; reads `timeline.list`, `timeline.get`.
Dispatch-only.

## Animtrees
`.animtree` via `animtree.save`; curated `animtree_save`, `animtree_get`,
`animtree_list`, `animtree_validate`. Wire with `component_add` AnimationComponent
+ AnimTreeComponent.

## Spritesheets
`.sprsheet` via `spritesheet.save`; curated `spritesheet_save`, `spritesheet_get`,
`spritesheet_list`, `spritesheet_textures`; check keys with `spritesheet.keys`.

## Songs & mixer
`.song` via `song.create` / `song.save`, preview, and `song.export` (WAV);
`.mixer` via `mixer.save` / `mixer.load`. Curated `song_*`, `mixer_save`,
`mixer_load`.

## Input
`GameplayInput.inputactions` via `input.action.add` + `input.binding.add` (the
nested `binding` object is the correct shape); curated `input_*` tools plus
`input_monitor_poll`; `input.overrides.clear` resets overrides.

## Scripts
`.cs` via `files.create_script` (curated `files_create_script`).
`scripts_reload_types` is REQUIRED after creating scripts; list types with
`component.types.list`.

## Files & pipeline
Generic `files_create_file` covers any file, including `.shaderfx` templates;
`files_import`, `files_preview`. A newly imported PNG/audio asset becomes an XNB
after a content build.