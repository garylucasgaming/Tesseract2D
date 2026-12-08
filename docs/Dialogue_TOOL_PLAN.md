# Dialogue Tool Plan

Plan for implementing a dialogue system tool for Tesseract2D. Status: **implemented (Beta slice)** — engine row type + stepped runner, node descriptors, editor backend commands, React tool, sample database, and tests are in place. WinForms remains untouched; the React/Photino tool is the only surface.

## Design summary (decisions locked)

| Aspect | Decision |
|---|---|
| Architecture | Standalone React tool reusing the engine's nodegraph model (`NodeGraph`, `INodeEvaluator`, `*.nodetype.yaml` descriptors) |
| Content | Nodes reference rows in a bound database via `DataId` Guid (tilemap model) |
| Branching | `dialogue.choice` node with a `ChoiceCount` property → N dynamically-generated output ports |
| Asset format | `.graph` files under the existing graphs folder; graph model gains a `DatabaseName` field |
| Editing | Rows editable through the node panel via `PropertySchemaService` write path |
| Side effects | GameEvent triple (target GO / component type / method) in node properties, invoked like `TimelineAction.Bind` |

## Rationale

The engine already has a complete data-driven nodegraph stack: `NodeGraph`/`GraphNode`/`NodePort` (`Engine\Runtime\NodeGraph.cs`), YAML node-type descriptors (`Editor.Backend\Graphs\NodeTypes\*.nodetype.yaml`), a graph tool service + React editor (`Engine.Frontend\frontend\src\components\GraphEditorTool.jsx`), and a runtime evaluator contract (`INodeEvaluator` in `Engine\Runtime\NodeGraphEvaluation.cs`). The sample evaluators' docstring already lists Dialogue as a planned consumer (`Engine\Runtime\NodeGraphSamples.cs:8-11`).

The dialogue tool is therefore a **standalone React tool** (own `tool.json` manifest, own backend service) that reuses the nodegraph model underneath rather than inventing a parallel system.

Content follows the tilemap pattern: the tree holds a bound database name, and each dialogue node stores a `DataId` (Guid) pointing at a row, resolved at runtime via `GetComponent(dataId)` (see `Engine\Gameplay\Map.cs:271-309`). The node UI renders the row's properties through the same schema pipeline the database tool uses (`PropertySchemaService`, `ComponentInspectorSchemaBuilder`), so a custom dialogue datacomponent with sprites/colors/vectors automatically shows up on the node — no per-field code.

## Phase 1 — Engine (model + serialization)

1. **`DialogueLineDataComponent : DataComponent`** in `Engine\ECS\Components\` — default example row type. `string Text` (multiline), `string SpeakerName`, `float DisplayDuration` — plain properties + attributes (pattern: `TileDataComponent.cs:28-47`) so serialization and inspector schema come free.
2. **Graph model additions** (`Engine\Runtime\NodeGraph.cs`): optional `DatabaseName` on `NodeGraph`; `GraphDataDto`/`GraphSerializer` updated to round-trip it (`Engine\Serialization\GraphSerializer.cs`).
3. **Node properties contract**: dialogue nodes store in `Properties`: `dataId` (Guid), `onEnter` (GameEvent triple as a nested dict), and for choice nodes `choiceCount` (int).
4. No new serializer — trees are saved/loaded through the existing `GraphSerializer` + `NodeGraph.TryLoad` path.

## Phase 2 — Editor backend (`Editor.Backend\Dialogue\`)

1. **`DialogueToolService`** — fork of `GraphToolService` patterns (List/Get/Open/Save, validation), plus:
   - **Dynamic port stamping**: for `dialogue.choice`, generate `out0..out{N-1}` ports named `Choice 1..N` from `Properties["choiceCount"]`; re-stamp (preserving existing connections by index) when the count changes. Feasibility confirmed: `StampPorts` (`GraphToolService.cs:401`) copies descriptor ports into each node instance's own `Inputs`/`Outputs` lists, so per-instance dynamic ports are a contained change.
   - **Database binding**: pick a database whose `DatabaseType` resolves to a `DataComponent` subtype (reuse discovery from `DatabaseCommands.cs:329-355`); list its rows for node pickers.
2. **`DialogueCommands`** — registered on the `CommandCatalog` in `EditorBackendHost.cs:141`; all `MutatesScene: false`.
3. **Row schema endpoint** — database name + row id → `PropertyFieldDto[]` (thin wrapper over `PropertySchemaService.GetSchema`), used by the node UI.
4. **Node type descriptors** (`NodeTypes\`): `dialogue.line` (exec-in, exec-out), `dialogue.choice` (exec-in, dynamic outs), `dialogue.end` (exec-in).
5. **Built-in default database sample**: a `DialogueLineDataComponent`-typed `.database` with a couple of rows so the tool works out of the box.
6. **`tools\builtins\dialogue-editor\tool.json`** manifest declaring commands/events/permissions.

## Phase 3 — React tool (`DialogueEditorTool.jsx`)

Fork/adapt `GraphEditorTool.jsx`:

- Canvas with dialogue node types, palette, edge drawing (port-compat logic already mirrors in JSX).
- **Database picker** toolbar (binds the tree) and a **row dropdown** on line nodes.
- Node bodies render the referenced row's fields from the schema endpoint; edits go through the schema write path back to the database (same flow `DatabaseCommands` uses to save).
- Choice node: `ChoiceCount` spinner; add/remove choice regenerates ports client-side, confirmed at save.

## Phase 4 — Runtime

1. **`DialogueRunnerComponent`** (`Engine\ECS\Components\`, mirrors `GraphComponent` binding at `Engine\ECS\Components\GraphComponent.cs:15-49`) — *stepped*, not frame-driven:
   - `Start()`, `Advance()`, `Choose(int index)`, `OnNodeEntered` GameEvent hook + current-row accessors (`CurrentLine`, `CurrentSpeaker`, `ChoiceCount`, …) so a game can read sprite/color/vector fields from the custom datacomponent and update its UI each step.
2. **`DialogueNodeEvaluators`** registered into a `NodeEvaluatorRegistry` (pattern: `NodeGraphSamples.cs:19-23`): `dialogue.say` continues through its exec-out and exposes the row; `dialogue.choice` waits for `Choose(i)` and continues through the matching port; entry-node detection reuses `GraphEvaluator.Evaluate`.
3. GameEvent `onEnter` invocation via the `Timeline.cs:65-78` bind pattern.

## Phase 5 — Verification

- Build affected projects individually (.NET 8, `-v q --nologo`).
- Serialization round-trip: save/open a dialogue tree + database; strict verify like `DatabaseCommands.cs:432-447`.
- Graph validation: dangling edges after a choice-count decrease must be caught (or re-indexed) cleanly.
- Manual smoke test on a scratch copy of the test project (`D:\GameDevelopment\TestFolderEngine\TestProject\` — no changes to saved originals).
- `Engine.Tests` run if engine serialization files are touched.

## Known risks / notes

- **Tier-3 handler assemblies are blocked in Alpha** (`docs/08-react-editor-boundary.md:45`) — the tool goes through the manifest + command catalog only, which this plan respects.
- **Row edits from two tools**: database saves from the dialogue node panel need the same save-verify guard the Database tool uses, and `DatabaseChanged` events should be emitted so the Database tool refreshes.
- **WinForms**: untouched — the React/Photino surface is the current path per docs/07–08; the WinForms database viewer stays frozen.
- Naming used here: `dialogue.line/choice/end`, `DialogueLineDataComponent`, `DialogueRunnerComponent` — rename freely before implementation starts.

## Implementation notes (landed)

- Engine: `Engine\ECS\Components\DialogueLineDataComponent.cs`, `DialogueRunnerComponent.cs`, `Engine\Runtime\DialogueRuntime.cs` (stepped `DialogueSession`, property coercion, `DialogueNodeEvaluators`); `NodeGraph.DatabaseName` round-trips through `GraphSerializer`.
- Backend: `Editor.Backend\Dialogue\` (`dialogue.*` commands, database binding, row schema read/write, sample database), `Editor.Backend\Graphs\NodeTypes\dialogue.*.nodetype.yaml`, and per-instance `dialogue.choice` port stamping in `GraphToolService`.
- Frontend: `Engine.Frontend\frontend\src\components\DialogueEditorTool.jsx`, `Engine.Frontend\tools\builtins\dialogue-editor\` (manifest, README, `sample\DialogueLines.database`).
- Verification: `Engine.Tests\DialogueSessionTests.cs`, `Engine.Frontend.Tests\DialogueBundleTests.cs`; a command-save test confirms JSON properties land as YAML scalars and `choiceCount` stamps `out0..outN-1`.
