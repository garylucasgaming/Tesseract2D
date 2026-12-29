# 22 — Agent MCP Tools (T2D.Cli)

`T2D.Cli` is the AI-bridge client for the Tesseract2D editor: a thin CLI plus an MCP
stdio server (`t2d serve-mcp`) that exposes a curated set of typed tools over the
editor's command pipe. This doc describes the tool surface and the recipes agents need
most (animations, game events, the verify loop); it does not track implementation
status — see [00-status-and-scope.md](00-status-and-scope.md). The authoritative,
always-current tool list is `T2D.Cli/Mcp/ToolCatalog.cs` (`Curated`); do not trust any
count repeated here or elsewhere.

## 1. CLI Verbs

| Verb | Purpose |
|---|---|
| `t2d doctor` | Check the pipe, command catalog, and project state. |
| `t2d describe [prefix]` | List editor commands (id, title, mutability), filtered by id prefix. |
| `t2d dispatch <commandId> [jsonInput]` | One-shot command dispatch; prints raw output JSON. |
| `t2d manifest [--out <path>]` | Write the full command surface as a JSON manifest (default `./t2d-command-manifest.json`). |
| `t2d mcp-config` | Print ready-to-paste MCP client config snippets. |
| `t2d serve-mcp` | Run the MCP stdio server for AI agents. |
| `t2d pixelart <subcommand>` | Offline pixelgrid.v1 surface (validate / info / export / patch) — see [Pixel art](#pixel-art). |
| `t2d version` | Print the tool version. |

The editor must be running for every verb except `--help`, `version`, and the
offline `pixelart` subcommands. Exit codes: `0` ok · `1` bad arguments · `2`
editor bridge unreachable · `3` command/check failed.

## 2. One-Click Setup

The editor's **Set Up AI Tools** button in the filebar actions strip (right of
**Build**) opens the **AI Setup** tool window, which auto-runs the `ai.setup`
editor command; the command wires the MCP/CLI bridge into the open project:

- **CLI resolution:** the copy shipped next to the editor binaries (`T2D.Cli/`
  subfolder) is installed to `<projectRoot>/Tools/t2d/` and the absolute exe path
  goes into the configs; otherwise a `t2d` already on PATH is used (`command: "t2d"`);
  if neither exists the command fails honestly with next steps and **no partial
  writes**.
- **Merge-only config writes:** `opencode.json` gets only `mcp.servers.t2d`
  (`type: local`, `command: [<exe>, "serve-mcp"]`); `.mcp.json` gets only
  `mcpServers.t2d` (`command` plus `args: ["serve-mcp"]`). Everything else in both
  files is preserved; an unparseable config aborts the run untouched.
- **`AGENTS.md`:** created with a condensed AI quick guide, or only the section
  between `<!-- t2d-ai-setup:start -->` / `<!-- t2d-ai-setup:end -->` markers is
  replaced (the section is appended at the end when the markers are missing).
- **`t2d-command-manifest.json`:** the offline discovery manifest, serialized from
  the editor's live command catalog.
- **Verification:** runs `t2d doctor` as a child process; its result, the files
  written, the CLI source/path, and next steps are shown in the **AI Setup** tool
  window (`Window → AI Setup`; the filebar button opens it, and the tool itself has
  a Run/Re-run Setup button). A doctor failure does not undo the writes.

The command is **idempotent** — re-run it any time as a repair action to refresh
the configs and manifest. It is a plain mutating editor command, not an MCP-curated
tool, and can also be dispatched by agents via `t2d_dispatch` (Section 5).

Project creation can run it too: the launcher's **Set Up AI Tools (MCP/CLI)**
checkbox (unchecked by default) sets the optional `aiSetup: true` input on
`project.create`; setup then runs with the doctor skipped, and the create result
carries an `aiSetup` sub-object with the same fields. The shipped `T2D.Cli/`
subfolder is produced by a build-time copy target in `Engine.Frontend.csproj`
(build-time only — no runtime coupling between the editor and `T2D.Cli`).

What gets exposed once wired — the curated tool groups and the recipes — is covered
in the sections below; nothing there is repeated by the setup.

## 3. How It Works

- The editor host runs `AiCommandHost` (`Editor.Backend/Ai/AiCommandHost.cs`), a
  JSON-lines listener on the local named pipe `t2d-editor-ai-bridge`. `T2D_DISABLE_AI_BRIDGE=1`
  in the editor disables it. The pipe is local-machine only and unauthenticated — treat
  it as a trusted local tool. For multiple editor instances (one per project), set
  `T2D_AI_PIPE=<name>` per editor process — the CLI verbs and `t2d doctor` honor the
  same variable and talk to that pipe; unset, every editor keeps `t2d-editor-ai-bridge`.
  Set it **before** launching `t2d serve-mcp`: the MCP server resolves the pipe name
  once at startup and keeps using it, so a variable set afterwards has no effect.
- Every request is dispatched through the editor's real `CommandDispatcher`, so undo
  transactions, dirty marking, permission, and editor-mode guards apply exactly as for
  interactive edits — including the guard that blocks scene mutation while the
  simulation is playing.
- `ToolCatalog.Build` filters the curated tool list against the editor's command
  catalog (graceful degradation): a tool whose backing command the editor does not
  expose is simply not registered.

## 4. Startup Ordering (stale-catalog trap)

The MCP server snapshots the editor's command catalog **once at startup**:

- If the server is started while the editor is down, no curated tool is registered;
  only the three passthrough tools (`command_describe`, `t2d_dispatch`, `t2d_batch`)
  serve, with an offline note in their descriptions.
- Recovery (lazy re-probe): when a call fails because the backing command is unknown or
  the editor is offline, `ToolBridge` re-fetches the catalog — one immediate probe,
  then at most one per 5 seconds, so failing calls cannot thrash. After a successful
  probe `IsEditorReachable` flips to true and passthrough calls work.
- **Curated tools do not re-register on re-probe** — the tool list is fixed at
  registration. They reappear only after restarting the MCP server.

Practical rule: **start the editor first, then the MCP server** (`t2d serve-mcp`).
`t2d mcp-config` prints the client config snippets to wire it up by hand, or use the
editor's one-click setup (Section 2), which writes the same entries for you.

## 5. Discovery & Fallback

- `command_describe` — list every command the live editor exposes (id, title,
  mutability, input schema), optionally by prefix. Use it to discover ids and input
  shapes for `t2d_dispatch`.
- `t2d_dispatch` — dispatch any editor command by id with a raw JSON input object.
- `t2d_batch` — run several commands in one call: through the editor's native
  `command.batch` when exposed, otherwise sequential dispatches (see sharp edges).
- `t2d manifest` — offline discovery: writes the full command surface as JSON
  (requires the editor running to snapshot, then readable without it).
- `ai.setup` — the one-click setup command (Section 2). A good example of the
  non-curated-but-discoverable surface: it is a plain editor command, not a curated
  MCP tool, but `command_describe` and `t2d manifest` list it and `t2d_dispatch`
  can run it.

## 6. Curated Tool Groups

One line per tool; full descriptions and parameter shapes live in `ToolCatalog.cs` /
`ToolBridge.cs`. Read-only tools are marked *(r)*.

### Scenes

| Tool | Purpose |
|---|---|
| `scene_list` *(r)* | List project scenes. |
| `scene_activate` | Open a scene for editing by project-relative path. |
| `scene_save` | Save the active scene to disk. |
| `scene_reload` | Hard-reload the active scene from disk (re-activates its path). Discards unsaved editor state — `scene_save` first if edits must be kept. |
| `scene_create` | Create a new empty `.scene` file (does not open it — follow with `scene_activate`). |

### Entities

| Tool | Purpose |
|---|---|
| `entity_add` | Add an entity, optionally under a parent; returns its id. |
| `entity_delete` | Delete an entity and its subtree by id. |
| `entity_rename` | Rename an entity. |
| `entity_reparent` | Move an entity under a new parent. |

### Components & properties

| Tool | Purpose |
|---|---|
| `component_types_list` *(r)* | List attachable component types (use with `component_add`). |
| `component_add` | Attach a component type to an entity. |
| `component_remove` | Remove a component type from an entity. |
| `property_describe` *(r)* | Describe a component type's editable property schema (names, types, defaults). |
| `property_get` *(r)* | Read one property value. |
| `property_set` | Set one property value (raw serialized value as text; entity-reference properties take the target entity's id as a GUID string, e.g. `GameCameraComponent.FollowTarget`). |

### Prefabs

| Tool | Purpose |
|---|---|
| `prefab_list` *(r)* | List `.prefab` assets. |
| `prefab_create` | Turn an existing entity into a `.prefab` asset. |
| `prefab_instantiate` | Instantiate a prefab into the active scene, optionally under a parent. |

### Files & scripts

| Tool | Purpose |
|---|---|
| `files_list` *(r)* | List project files/folders, optionally under a relative path. |
| `files_create_file` | Create or overwrite a text file. |
| `files_create_script` | Create a script/asset from an editor template (Script, Component, DataComponent, SystemComponent, Manager, Font, Effect, ShaderGraph, …). |
| `files_delete` | Delete a file or folder (folders recursively). |
| `files_rename` | Rename a file or folder within its directory. |
| `files_import` | Create a binary file from base64 content (images, audio, …). |
| `files_preview` *(r)* | Preview a project file (typed preview when the format is known). |

### Project & manifest

| Tool | Purpose |
|---|---|
| `project_open` | Open a project folder in the editor (absolute path). |
| `project_recent` *(r)* | List recently opened projects (handy to find a rootPath). |
| `project_create` | Create a new project folder and open it. |
| `project_close` | Close the currently open project. |
| `project_manifest_get` *(r)* | Read manifest settings (name, startup scene, platforms, rendering, grid). |
| `project_manifest_save` | Save edited manifest settings (load-modify-save of the `get` output). |

### Builds

| Tool | Purpose |
|---|---|
| `build_jobs_start` | Start an async build job (`package`, `content`, or `scripts`); returns a job id. The `content` kind runs the asset pipeline and writes XNBs to the project's content bin (`<contentRoot>/Bin/Content`, default layout — `manifest.Content.ContentRoot` overrides); once it completes, the editor viewport picks up newly built assets on the following frames — no project re-open or scene re-activate needed. Pickup is verified for previously-missing/failed assets; re-import pickup for already-loaded textures is the open remainder tracked in [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md) (N1b). |
| `build_jobs_status` *(r)* | Report the running or last build job (state, stage, errors). |

### Animation — spritesheets

| Tool | Purpose |
|---|---|
| `spritesheet_list` *(r)* | List spritesheet assets. |
| `spritesheet_get` *(r)* | Read one spritesheet (name, texture, cell grid, slices). |
| `spritesheet_textures` *(r)* | List texture assets that can be sliced. |
| `spritesheet_save` | Create/update a spritesheet: uniform cell grid sliced from one texture. |

Spritesheet authoring notes (verified live 2026-12-14, see doc 23 N4): sheet keys are
**bare names** — bind `SpriteComponent.SpriteSheetPath` to `cells`, not
`Assets/Spritesheets/cells.sprsheet` (`Runtime.Spritesheet.ResolvePath` prepends the
project Spritesheets folder itself, so folder-prefixed keys double-join and never
resolve). A texture must exist as built content before a sheet can use it: after
`files_import`, run `build_jobs_start` with `kind=content` once. `component_add`
ignores a `properties` payload (`Editor.Backend/Scenes/EditorSceneSession.cs:388-411`,
tracked as N5 in doc 23) — assign `SpriteSheetPath`/`SliceIndex` with one
`property_set` each; with the load-gating fix these render immediately in edit mode.

### Animation — animation trees

| Tool | Purpose |
|---|---|
| `animtree_list` *(r)* | List `.animtree` assets. |
| `animtree_get` *(r)* | Read one animation tree; its output is the shape template for `animtree_save`. |
| `animtree_validate` *(r)* | Validate an animation tree and return its issues (run after save). |
| `animtree_save` | Save an animation tree state machine (states, transitions, clips, per-cell GameEvents). |

### Animation — timelines

| Tool | Purpose |
|---|---|
| `timeline_list` *(r)* | List `.timeline` assets. |
| `timeline_get` *(r)* | Read one timeline; its output is the shape template for `timeline_save`. |
| `timeline_save` | Save a timeline: chains of ordered wait/event actions (event actions carry the GameEvent triple fields). |

### Input

| Tool | Purpose |
|---|---|
| `input_actions_list` *(r)* | List input actions (names, types, bindings). |
| `input_action_add` | Add an input action (name, optional Button/Axis). |
| `input_action_remove` | Remove an action and its bindings. |
| `input_action_rename` | Rename an action. |
| `input_action_set_type` | Change an action's type (Button or Axis). |
| `input_action_set_properties` | Set axis tuning (deadzone, invert, sensitivity). |
| `input_binding_add` | Bind a key/button/axis to an action. |
| `input_binding_remove` | Remove a binding. |
| `input_monitor_poll` *(r)* | Poll the live input monitor to verify bindings end-to-end. |

### Event wiring

| Tool | Purpose |
|---|---|
| `scenegraph_list` *(r)* | Read-only projection of the active scene's event graph (nodes, event pins, wired edges). |
| `scenegraph_get` *(r)* | Read one node: component event pins and outgoing GameEvent edges. |
| `scenegraph_validate` *(r)* | Validate event wiring (dangling targets, duplicate names, orphans). |
| `gameevent_set` | Wire a GameEvent: validates kind + method, then sets the triple (CLI-side composite over `property.get` + `property.set`). |
| `scripts_reload_types` | Reload gameplay script types after `files_create_script` (required before new methods are callable as GameEvents). |

### Tilemaps & tile painting

| Tool | Purpose |
|---|---|
| `map_create` | Create a new tilemap (tile width/height, optional name). |
| `map_resize` | Resize a tilemap; data is preserved where it fits. |
| `map_list` *(r)* | List tilemaps (names, sizes, order). |
| `map_set_active` | Make a tilemap the active editing target. |
| `map_tile_value_set` | Paint one cell of the active map (grid x/y + grid value; 0 clears). |
| `map_tile_type_set` | Bind a sheet tile index of the active map to a tile-database row id. |
| `map_tile_data_get` *(r)* | Read per-cell tile data of one painted cell (type, collider, tags, cell GameEvent). |
| `map_tile_data_set` | Set per-cell tile data (type, collider, tags, optional cell GameEvent); absent fields keep current values. |

### Tilemaps & their database

How the pieces fit (asset format: [04-databases.md](04-databases.md)):

- Tile databases resolve by name when the map loads
  (Engine/Serialization/TileMapSerializer.cs:238-241); painted cells carry a clone
  of the bound row's DataComponent, stamped into the grid
  (Engine/Gameplay/Map.cs:613-659). The default row type is `TileDataComponent`
  (Engine/ECS/Components/TileDataComponent.cs:19); its `SpritePath` uses the bare
  asset-key convention — bare filename, the runtime rebuilds `Textures/<name>`
  (no folder/extension in the stored value).
- Recommended agent order: create the database and add its rows with the
  curated tools `database_create` + `database_row_add` + `database_row_set`
  (create and row mutations auto-save the bound database asset, so there is no
  `database_save` tool; verify with `database_get`) → wire the map via
  `t2d_dispatch` with `map.tileset.set` (mapName, tilesetPath) and
  `map.database.set` (mapName, databaseName) — both take bare filenames
  (documented in their input schemas; `map.database.set` rebuilds the per-cell
  data grid) → `map_tile_type_set` to bind sheet tile indices to row ids →
  paint with `map_tile_value_set` (empty cells get the bound row's data clone
  stamped in).
- Verify painted cells with `map_tile_data_get` (one cell per call).

### Map rulesets (smart tiling + animated tiles)

| Tool | Purpose |
|---|---|
| `map_ruleset_get` *(r)* | Read the active map's working ruleset; output is the shape template for every `map_ruleset_*` tool. |
| `map_ruleset_create` | Start a new empty working ruleset by name. |
| `map_ruleset_load` | Load a `.tilerules.yaml` asset into the working ruleset. |
| `map_ruleset_set` | Bind the active map to a `.tilerules.yaml` path (makes the map render with it). |
| `map_ruleset_save` | Save the working ruleset to its bound asset (final flush; mutations auto-save). |
| `map_ruleset_family_add` | Add a family: one terrain material keyed by the painted grid value (Dir4/Dir8/Dual). |
| `map_ruleset_family_remove` | Remove a family and its overrides/variants. |
| `map_ruleset_override_set` | Add/replace one autotile lookup row (neighborMask → sheet tile index). |
| `map_ruleset_override_remove` | Remove one autotile lookup row by exact mask. |
| `map_ruleset_variant_set` | Add/replace one variant row (randomly picked tile index, optional weight). |
| `map_ruleset_variant_remove` | Remove one variant row by tile index. |
| `map_ruleset_animation_set` | Animate one sheet tile index (frame sequence, fps, loop). |
| `map_ruleset_animation_remove` | Remove a tile animation (tile renders statically again). |

### Databases

| Tool | Purpose |
|---|---|
| `database_list` *(r)* | List databases (row data-component type, row count, asset path) plus the discoverable row types. |
| `database_get` *(r)* | Read one database: its row-type fields (names, kinds, allowed values) and every row (AssetID, display name, values). |
| `database_create` | Create an empty database asset (name, row DataComponent type); auto-saves. |
| `database_row_add` | Append a defaulted row (rows are sorted by display name — find the new row by its 'New \<type\> Entry' name); auto-saves. |
| `database_row_set` | Set one row field to a raw serialized value as text; auto-saves. |
| `database_row_remove` | Remove a row by AssetID; auto-saves. |

`database_create` and every `database_row_*` mutation auto-save the bound
`.database` asset (the verified M6 save), so there is deliberately **no
`database_save` tool**. New in this build: an MCP server started before the
editor exposed `database.*` must be restarted to register them (§4 startup
snapshot).

### Graphs (node graphs & dialogue)

| Tool | Purpose |
|---|---|
| `graph_list` *(r)* | List the project's `.graph` assets (paths, names, node/edge counts, parse issues). |
| `graph_get` *(r)* | Read one graph: name, databaseName, nodes (id/type/position/properties + descriptor-stamped ports), edges as `nodeId.portId` keys. The shape template for `graph_save`. |
| `graph_node_types` *(r)* | List every registered node type (ports, properties with types/defaults) — the palette `graph_save` nodes come from. |
| `graph_validate` *(r)* | Validate one `.graph`: unknown node types, duplicate ids, dangling edges/ports, port type mismatches. |
| `graph_save` | Create or replace a `.graph`: `nodes` (`id`, `type`, `x`, `y`, `properties`) + `edges` (`from`/`to` as `nodeId.portId`); optional `databaseName` and `relativePath`. |
| `dialogue_list` *(r)* | List the project's dialogue graphs (`.graph` assets whose nodes use `dialogue.*` node types) with their bound database name. |
| `dialogue_save` | Save a dialogue graph **through the dialogue tool**, baking each line node's per-choice flow outputs (`choice0..N`, derived from the `Choices` list on its `dataId` row in `databaseName`) into the file — the only save path that can author choice-branching flows (`databaseName` required at the tool level — choice ports derive from its rows; the editor schema itself only requires name/nodes/edges). |

Dialogue authoring recipe (verified live against a scratch project,
2026-12-14): create the row database with `database_create` +
`DialogueLineDataComponent`, add rows with `database_row_add`, fill `Text` with
`database_row_set`, then `graph_save` with `databaseName` bound and
`dialogue.line` nodes whose `dataId` property is the row's **AssetID GUID**
(not a display name) and `dialogue.end` terminals; edges are `line1.exec →
line2.exec`. Follow with `graph_validate` — expect zero issues.

Choice-branching recipe (verified live end-to-end with curated tools only,
2026-12-14): same database prep, but give the branching line's row a `Choices`
list (`database_row_set` rawValue `Take the sword, Leave it`), then save the
graph with **`dialogue_save`** instead of `graph_save` — its save derives each
line node's per-choice flow outputs from the row and bakes them into the
`.graph` file. Then curated `graph_validate` passes with zero issues and
`graph_get` shows the baked ports (`choice0(Take the sword)`,
`choice1(Leave it)`) round-tripped. Plain `graph_save` with `choice*` edges
still validates `danglingPort` — the derivation hook
(`DynamicOutputProvider`, `DialogueToolService.cs:46-52,315-344`) is wired
only into the dialogue family's service (`EditorBackendHost.cs:199` vs the
bare graph service at `:190`); `dialogue.save` is therefore the write path for
any dialogue graph whose line nodes carry choices. Remaining dialogue-family
commands (`dialogue.open`'s legacy-choice migration, `dialogue.rowSchema`,
`dialogue.sampleDatabase`) stay dispatch-only until a need is shown.

Sharp edges recorded by those verifications:

- **Choice branching needs `dialogue_save`** (see the recipe above): the
  per-choice ports are consumer-derived, so plain `graph_save` with `choice*`
  edges reports `danglingPort`; `dialogue_save` bakes the ports into the file
  and curated `graph_validate`/`graph_get` then pass. Proven live both ways.
- **`dialogue.choice` is legacy**: removed from the palette; choices live on
  the line's row (`DialogueLineDataComponent.Choices`) and migrate on open
  (`DialogueToolService.cs:95-113`). Author choices as database rows, never as
  nodes.
- **Stale `dataId` GUIDs degrade silently**: a line node pointing at a row id
  that no longer exists in the bound database renders no choice ports and
  validation does not flag the node itself (the hook just returns null) —
  only its `choice*` edges show as `danglingPort`.
- **Collections display as counts in `database_get`**: a row's `Choices` list
  shows as `"choices": "2"`; read the actual strings via the row schema or the
  saved `.database` asset. Setting them works with comma-separated text
  (`database_row_set` rawValue `Take the sword, Leave it`
  → `PropertySchemaService.cs:770-809`).
- `graph_save` writes under the project's Graphs root (`Content/Assets/Graphs/`);
  name collisions get numeric suffixes — always take `relativePath` from the
  save result instead of predicting it. Like the databases group, an MCP
  server started before this build must be restarted to register the
  `graph.*`/`dialogue_*` tools (§4 startup snapshot).

### Simulation, test runner & lifecycle

| Tool | Purpose |
|---|---|
| `simulation_play` | Start playing the active scene (scene mutation blocked while playing). |
| `simulation_pause` | Pause the running simulation (state kept). |
| `simulation_stop` | Stop and return to edit mode (re-enables scene mutation). |
| `testrunner_list` *(r)* | List the test projects the editor's test runner knows. |
| `testrunner_run` | Start a test run (requires the Test Runner debug tool to be enabled). |
| `testrunner_status` *(r)* | Report the running or last test run (state, results, failures). |
| `lifecycle_list` *(r)* | List scene managers/systems registered on the active scene. |
| `lifecycle_add_system` / `lifecycle_remove_system` | Add/remove a scene system type by name. |
| `lifecycle_add_manager` / `lifecycle_remove_manager` | Add/remove a scene manager type by name. |

### Undo/redo, viewport, dirty state

| Tool | Purpose |
|---|---|
| `undo_execute` | Undo the last editor operation (newer editor builds only). |
| `redo_execute` | Redo the last undone operation (newer editor builds only). |
| `viewport_screenshot` *(r)* | Capture the editor viewport as an image (newer editor builds only). Optional `scale`, `includeThumbnail`, and `waitForFirstFrame` — the last holds the capture until the first frame drawn while the simulation is playing (call right after `simulation_play`; a paused simulation does not count as a playing frame, so the flag requested while paused times out with `first-frame-timeout`). |
| `project_dirty_get` *(r)* | Report whether the active scene has unsaved changes (newer editor builds only). |

### Audio

| Tool | Purpose |
|---|---|
| `song_list` *(r)* | List `.song` assets. |
| `song_create` | Start a new empty song document in the editor's song tool. |
| `song_save` | Save a song document (inline JSON or the working song) to a `.song` asset. |
| `song_export` | Render a song to a `.wav` beside its `.song` asset (blocks until the render finishes). |
| `mixer_load` *(r)* | Read the project's mixer document (buses, volumes). |
| `mixer_save` | Save a mixer document to a `.mixer` asset. |

### Pixel art

| Tool | Purpose |
|---|---|
| `pixelart_list` *(r)* | List pixel-art (`pixelgrid.v1`) documents (paths, names, cell size, cell/tile counts, validation state). |
| `pixelart_get` *(r)* | Read one document; its output is the shape template for `pixelart_save`. |
| `pixelart_info` *(r)* | Summarize one document: palette tokens + hex, cell/tile ids and sizes, tilemap dims, animation clips, validation errors. |
| `pixelart_create` | Create a new document (name, cellWidth/cellHeight, grid cols/rows); the returned document is the shape template. |
| `pixelart_save` | Save (create or replace) a document: relativePath + full `pixelgrid.v1` JSON (from `pixelart_get`). Writes only when validation passes. |
| `pixelart_validate` *(r)* | Validate an unsaved document JSON before saving it. |
| `pixelart_patch_cell` | Patch one cell's ASCII token rows (`createIfMissing` appends the cell). Auto-saves; returns the re-validated summary. |
| `pixelart_patch_tile` | Patch one tile-bank entry's ASCII token rows, optionally resizing (`size [width, height]`). Auto-saves. |
| `pixelart_patch_animation` | Add/update one animation clip (range OR frames, fps OR frameMs, loop `loop`/`ping_pong`/`once`); omitted fields keep existing values. Auto-saves. |
| `pixelart_patch_palette` | Patch the palette — exactly one of add/set (token → hex) / removeToken. Auto-saves. |
| `pixelart_export_png` | Export a selection to a project PNG: kind `cell` (cellId), `tilemap`, or `sheet` (strip horizontal/vertical/grid + gridColumns). |
| `pixelart_render_preview` | Render one selection (cellId / tileId / animation name+frameIndex / tilemap) to a PNG preview file. |
| `pixelart_save_palette` | Save a Lospec-style `.hex` palette (name + colors array); bind its colors with `pixelart_patch_palette` afterwards. |

Pixel-art notes: all commands work on asset files, never the live scene, and
`MutatesScene` is `false` for the whole family — the write tools still emit
`ProjectFilesChanged`. Note the path argument is **`relativePath`** (not `path`
like the other asset tools). ASCII rows must use single-character tokens from
the document's `palette`; `.` is the reserved transparent token and `null` hex
is transparent too. The `pixelart.listPalettes` / `pixelart.importPalette`
palette-source helpers stay uncurated — use `command_describe` + `t2d_dispatch`.

### Offline pixel-art CLI (no editor)

The `t2d pixelart ...` subcommands read `pixelgrid.v1` files directly from disk —
no editor, no pipe, no project open. They take **plain filesystem paths** (the
editor-backed `pixelart_*` tools above take project-relative paths; keep the two
straight). All four print machine-readable JSON on stdout and use the `t2d` exit
codes (`0` ok · `1` bad arguments · `3` command failed).

| Command | Purpose |
|---|---|
| `t2d pixelart validate <file>` | Load + validate a `.pxgrid.yaml`; prints a summary or the structured error list. |
| `t2d pixelart info <file>` | Structural summary: palette tokens, cell ids, tile ids + sizes, tilemap dims, animations. |
| `t2d pixelart export <file> --out <png>` | Render one selection to a PNG: exactly one of `--cell <id>`, `--tile <id>`, `--tilemap`, or `--sheet [--strip horizontal\|vertical\|grid] [--grid-columns n]`. |
| `t2d pixelart patch <file> --cell <id> --rows <rowsFile \| ->` | Replace one cell's ASCII token rows from a text file or stdin (`-`); refuses to write unless the whole file validates and round-trips cleanly. |

Use offline commands for CI, quick validation of files on disk, or when no
editor is running; use the editor-backed `pixelart_*` tools when working on the
open project (they auto-refresh the editor and import PNGs into assets).

### Read-back & batch naming

Verify state with the read-only tools rather than assuming a mutation landed:
`property_describe` / `property_get` (component schema and single value),
`scene_list`, `scenegraph_list` (event wiring), `hierarchy_get` — the MCP tool
backing editor `hierarchy.refresh`, reading the active scene's entity hierarchy
(ids, names, parents, enabled state) — `map_tile_data_get` for painted map
cells, and `database_list` / `database_get` for database rows. Naming note: MCP
tool names are their editor command ids with dots
replaced by underscores (`hierarchy_get` = `hierarchy.refresh`); `t2d_batch`
stays the MCP name for the editor's `command.batch`.

### Dialogue state read-back (backlog D3)

The `DialogueRunnerComponent` runtime accessors are **not** readable by the
property tools: `property_describe DialogueRunnerComponent` lists only `GraphPath`
and `OnNodeEntered`, and `property_get CurrentLine` / `IsWaitingForChoice` fail
with `Property 'X' is not exposed on 'DialogueRunnerComponent'` — including while
`simulation_play` is running (verified live 2026-12-15 against a scratch project
with an authored dialogue graph; a plain property such as `GraphPath` read fine in
the same session). Cause: the schema/read path only reaches writable non-hidden
members — `GetMembers` requires a public setter (`Editor.Backend/Properties/PropertySchemaService.cs:340`)
and lifts `[HideInInspector]` only for the condition-picker path
(`PropertySchemaService.cs:399`), so the get-only accessors
(`Engine/ECS/Components/DialogueRunnerComponent.cs:31-60`) are invisible; `property.get`
throws when the member is absent (`Editor.Backend/Properties/PropertyCommands.cs:68-70`).

Assert dialogue state through the test runner instead (option (b) of backlog D3 —
no new tool surface):

1. Write an xunit test in `Engine.Tests` following the existing
   `Engine.Tests/DialogueSessionTests.cs` pattern: load the authored `.graph` with
   `GraphSerializer.Load(absolutePath)` (`Engine/Serialization/GraphSerializer.cs:136`),
   supply a row resolver (a `Dictionary<Guid, DataComponent>` like the tests do),
   then `Start` / `Advance` / `Choose` and assert on `session.CurrentRow`,
   `session.IsWaitingForChoice`, `session.CurrentNode` — the same session state the
   component's hidden accessors delegate to.
2. Run it through the editor: `testrunner_run { "project": "Engine.Tests" }`
   (spawn-and-poll; it never blocks the bridge) → poll `testrunner_status` until
   `phase` leaves `running`; the snapshot carries pass/fail/skip counts and
   `failedTests` parsed from the TRX.
3. Gating: `testrunner_run` is rejected while the Test Runner debug tool is off —
   enable it first with `testrunner.setEnabled { "enabled": true }` (dispatch-only)
   or seed `TESSERACT2D_TOOL_TEST_RUNNER=1` in the editor's environment.

Verified live 2026-12-15: `testrunner_run Engine.Tests` through the editor pipe
completed in ~20 s with 942 passed / 0 failed, `DialogueSessionTests` included.

### Not curated — use `command_describe` + `t2d_dispatch`

Some editor command families were deliberately left out of the curated surface:

- `shader.*` graph-node ops (dozens of node constructors — `files_create_script` with
  the ShaderGraph template covers simple cases), `theme.*`, `tools.*`, `selection.*`,
  `eyedropper.*`, `profiler.*`.
- UI-driven paint ops: `map.paint.*` and `map.tile.paint` (the viewport paint
  primitive — programmatic painting uses `map_tile_value_set`), and the Tilemap tool's
  `map.ruleset.family.update` panel operation.
- Anything else the editor registers that has no curated tool — discover it live with
  `command_describe` or offline with `t2d manifest`.

## 7. Recipe — Hooking Up Animations End-to-End

1. `spritesheet_textures` → `spritesheet_save` (name, texturePath, cellWidth,
   cellHeight, spacing, margin) — returns the created `.sprsheet` asset path.
2. `entity_add` → `component_add` with `AnimationComponent`.
3. `property_describe` / `property_set` on `AnimationComponent`:
   `SpriteSheetPath` (asset-ref to the `.sprsheet`), `Frames` (slice indices; empty
   plays every cell in row-major order), `Fps`, `Loop`, `Speed`.
4. `animtree_save` (states, transitions, optional animations with per-cell GameEvents;
   `animtree_get` output is the shape template) → `animtree_validate` to check it.
5. `component_add` `AnimTreeComponent` on the entity → `property_set` `AnimTreePath`
   to the `.animtree` asset.
6. `scene_save`.

Playback is engine-side and only runs in simulation (`simulation_play` +
`viewport_screenshot` to verify). For tile/rule animations use
`map_ruleset_animation_set` instead of an animation tree.

## 8. Recipe — Hooking Up Game Events

There is no event-definition asset: a GameEvent is the triple
`targetId|targetComponentType|methodName` set on a GameEvent-kind property — the id of
the target entity, the component type on it that declares the method, and a public
parameterless `void` method (invoked via reflection at runtime).

- **`gameevent_set`** takes the six ids/names and assembles the triple itself. It first
  validates that the property is GameEvent-kind and that the method appears in the
  property's method choices; on failure it returns the valid method list plus a
  `scripts_reload_types` hint, so the agent can self-correct. Do not hand-write the
  `|`-triple into `property_set` unless `gameevent_set` is unavailable.
- **Input → event with zero code:** `input_action_add` + `input_binding_add`, then
  `component_add` `InputActionComponent` on the reacting entity, then `gameevent_set`
  on its `OnPressed` / `OnReleased` properties with the target entity's component +
  method.
- **Script methods:** `files_create_script` → `scripts_reload_types` (**required** —
  new methods are not callable as GameEvents until types are reloaded) →
  `gameevent_set`.
- After wiring, run `scenegraph_validate` (dangling targets, duplicate names, orphans);
  `scenegraph_list`/`scenegraph_get` show the resulting graph.

## 9. Verify Loop

- `simulation_play` / `simulation_pause` / `simulation_stop` — run the scene in the
  editor; stop returns to edit mode.
- `viewport_screenshot` — visual check of the running or edited scene. Pass
  `waitForFirstFrame` right after `simulation_play` so the capture deterministically
  shows a playing frame instead of possibly the last editor frame (editor overlays —
  gizmos, grid — remain part of the capture either way). A paused simulation is not a
  playing frame: the flag requested while paused times out with `first-frame-timeout`,
  so resume before retrying.
- `testrunner_list` / `testrunner_run` / `testrunner_status` — project test runs.
- `input_monitor_poll` — confirm a key/button press reaches the editor end-to-end.
- `project_dirty_get` + `scene_save` — confirm edits are persisted.
- Edit-mode sprite expectations (verified 2026-12-14): the editor viewport renders through
  the same `SpriteRenderSystem` as play mode (editor-enabled,
  `Engine/ECS/Systems/SpriteRenderSystem.cs:63`), so a `SpriteComponent` with a bound
  spritesheet draws its assigned `SliceIndex` cell (row-major, 0-based; `0..N-1` draws
  that cell, while `-1` and any out-of-range index fall back to the whole sheet
  texture) right in the editor viewport — `viewport_screenshot` without play shows the
  sliced cell plus the selection gizmo. If a newly assigned sheet/texture does not appear,
  suspect authoring data first: unbuilt texture (run a content build), folder-prefixed
  sheet key, or `component_add`'s ignored `properties` payload (N5).

## 10. Sharp Edges for Agents

- **GameEvent matching is case-sensitive.** Method names in the triple are matched
  exactly; `gameevent_set` validates them, raw `property_set` does not.
- **Editor-mode guard:** scene mutation commands are blocked while the simulation is
  playing. `simulation_stop` first, edit, then play again.
- **`t2d_batch` sequential fallback is not atomic.** When the editor does not expose
  `command.batch`, requests run one by one and the batch stops at the first failure
  (reporting how many succeeded); there is no retry, because a mid-batch retry could
  double-apply requests the editor already executed.
- **Undo/redo exist but coverage varies per command family** — do not assume every
  mutation is reversible; verify state with `project_dirty_get` and
  `viewport_screenshot` before relying on rollback.
- **Current engine defaults (deliberate-change territory, not agent-side bugs):**
  `ScriptComponent._isActive` defaults to `false`
  (Engine/ECS/Components/ScriptComponent.cs:14) — a script's `Update` never runs
  unless the script is activated — and `TransformComponent` defaults scale to
  `4` (Engine/ECS/Components/TransformComponent.cs:34-35). Build scenes with
  these defaults in mind; changing them is an engine-design decision.
- **Cold-started MCP server serves no curated tools** until restarted (Section 4).

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [08-react-editor-boundary.md](08-react-editor-boundary.md) · [09-build-and-content.md](09-build-and-content.md) · [10-known-issues.md](10-known-issues.md) · [21-engine-technical-design.md](21-engine-technical-design.md) · [23-mcp-tooling-backlog.md](23-mcp-tooling-backlog.md)
