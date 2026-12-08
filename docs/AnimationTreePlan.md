# Animation Tree — Plan (B3, animation half)

Plan for the `.animtree` animation state tree tool (the animation half of B3, `docs/15-beta-todo.md:15`). The noise sampler is a separate B3 item, planned in [docs/NOISE_PLAN.md](NOISE_PLAN.md).

Status: **proposed, not yet implemented** — this doc is a plan, not a status record. Canonical status remains [docs/00-status-and-scope.md](00-status-and-scope.md); the active queue remains [docs/15-beta-todo.md](15-beta-todo.md).

## Intent

A Unity-Animator-style state machine tool, built as a standalone dockable React tool on the shared B2 node-graph framework:

- Each **state** is a node bound to a `.sprsheet` asset; nodes show an **animated film-strip preview** of the sheet playing.
- **Transitions** chain animations and are driven by GameEvent triggers, component data conditions, completion/exit time, and timers.
- **Per-cell events**: individual sheet cells can fire GameEvents (hitbox toggle on a sword cell, particle burst, spawn entity/UI, etc.).

## Background (current state)

- Sheet playback already exists at runtime: `AnimationComponent` (`Engine\ECS\Components\AnimationComponent.cs:13` — SpriteSheetPath `:25`, Frames `:32`, Fps `:41`, Loop `:48`, Speed `:57`, Playing `:65`) + `AnimationSystem` (`Engine\ECS\Systems\AnimationSystem.cs:20`, play-mode only `:69`, lazy sheet load `:149-182`, accumulator stepping `:200-226`, pushes slices to the sprite via `OverrideTexture`/`OverrideSourceRectangle` `:228-257`). States do **not** need a new stepping engine.
- The sheet format is `.sprsheet` (not `.spritesheet`): `SpritesheetDataDto` (`Engine\Serialization\SpritesheetSerializer.cs:15`) with named `Slices` (`:36`); runtime `Spritesheet` (`Engine\Runtime\Spritesheet.cs:23`, `CellRectangle(sliceIndex)` `:68`).
- **GameEvents are point-to-point reflective method calls**, not an event bus: `GameEvent` (`Engine\Runtime\GameEvent.cs:16`, TargetGameObject/TargetComponentTypeName/MethodName `:18-23`, cached-delegate invoke `:28-76`). The same triple is embedded in `TimelineAction` (`Engine\Runtime\Timeline.cs:49-53`) and `InputActionComponent` (`Engine\ECS\Components\InputActionComponent.cs:23-24`).
- **Keybindings** already edge-trigger GameEvents: engine-owned action map from `Content/GameplayInput.inputactions` (`Engine\Runtime\InputActionMap.cs:52-56`), polled by `InputActionSystem` (`Engine\ECS\Systems\InputActionSystem.cs:27-48`); bindings editor is `Engine.Frontend\frontend\src\components\InputActionsTool.jsx`.
- B2 graph framework exists and works, but B2 itself is still open (`docs/15-beta-todo.md:14`): `graph.*` commands (`Editor.Backend\Graphs\GraphCommands.cs:26`), `GraphToolService` (ports/validation `Editor.Backend\Graphs\GraphToolService.cs:19,229,289`), `NodeTypeRegistry` + declarative `Editor.Backend\Graphs\NodeTypes\*.nodetype.yaml` descriptors (`Editor.Backend\Graphs\NodeTypeRegistry.cs:19,87`), React `GraphEditorTool.jsx` (palette from `graph.nodeTypes` `:227,231`, port-compat rules mirrored live `:49`), typed-port DTO (`Engine\Serialization\GraphSerializer.cs:16,27,45,57`; runtime compat `Engine\Runtime\NodeGraph.cs:140-158`). Dialogue has not shipped and all node types are descriptor-only.
- The generic graph runtime is **dataflow, not stateful**: `INodeEvaluator`/`NodeEvaluatorRegistry` (`Engine\Runtime\NodeGraphEvaluation.cs:14,91`) with one-shot traversal; `GraphSystem` evaluates once on a play-state edge (`Engine\ECS\Systems\GraphSystem.cs:17,30-52`). A state machine does not fit this traversal — see Decisions.
- The reusable runtime seam is the **Timeline pattern**: asset-key component (`TimelineComponent.TimelinePath`, `Engine\ECS\Components\TimelineComponent.cs:22`) exposing `Play()`/`Stop()` callable by GameEvents (`:57,95,98`), per-entity playback state on the component (`:40`), play-mode-only frame-tick system (`Engine\ECS\Systems\TimelineSystem.cs:27-48`, `UsedInEditor = false` `:23`, GameEvent invocation at `Engine\Runtime\Timeline.cs:242`).
- Editor sheet preview is **static only**: `SpriteEditorTool.jsx` recomputes the grid headlessly in JS (`computeGrid` `:18`, `cellRectangle` `:32`) and overlays cells; backend serves texture data via `spritesheet.preview` (`Editor.Backend\Spritesheets\SpritesheetToolService.cs:84`). No editor-side playback exists yet.
- No `.animtree` / state-machine code exists anywhere yet; `GraphSystem.cs:13` and `GraphComponent.cs:9` name "Animation Tree" as a planned consumer only.

## Decisions

- **Dedicated `.animtree` DTO**, not graph-native: a versioned YAML-DTO with real state-machine concepts (states, transitions, conditions, exit time, cell events) serialized by a new `AnimTreeSerializer`. The *editor UI* reuses the B2 graph editor primitives (pan/zoom canvas, typed ports, palette, validation) and the port DTO, but the asset is not a `.graph`.
- **Runtime is not routed through `INodeEvaluator`.** A state machine is persistent transition logic, not pull-based one-shot dataflow. Instead: a new **`AnimTreeComponent` + `AnimTreeSystem`** copying the Timeline pattern (asset-key component, play-mode-only `FrameUpdate` system).
- **Do not rewrite `AnimationComponent`.** It stays the low-level playback primitive. `AnimTreeComponent` is an **opt-in controller** that drives the entity's existing `AnimationComponent` (sets Frames/Fps/Loop/Speed on state entry); `AnimationSystem` keeps stepping. Entities without the tree animate exactly as today; no existing serialization changes.
- **Transition conditions bind to component data, not animator-local parameters.** Unity's parameters live inside the animator; here the "parameters" are the entity's own components, read via **cached reflection getters** (the mirror of `GameEvent`'s cached invoke — reading state instead of calling it). Condition authoring populates dropdowns from `PropertySchemaService` (the `[Editor*]` schema B1 shipped). Four condition kinds:
  - **Trigger** — a named trigger fired by method call (`AnimTreeComponent.SetTrigger("Attack")`); input bindings, timeline chains, or any component's GameEvent can fire it.
  - **Data condition** — component property poll, e.g. `PhysicsBody.IsGrounded == true`, `HealthComponent.Health <= 0`.
  - **Completion / exit time** — auto-transition when the state's animation finishes, or after N% of it.
  - **Timer** — after a duration.
- **Cell events use the GameEvent triple** and can target the tree's own entity or another entity (target resolution follows `TimelineSystem.ResolveTarget`, `Engine\ECS\Systems\TimelineSystem.cs:55-64`).
- **Cell-event UX is "both"**: the inspector per-cell event list is the source of truth; a node toggle additionally exposes cells that carry events as typed output ports on the state node.
- **Animated node previews are frontend-computed**: React steps frames on a timer using the same headless grid math `SpriteEditorTool.jsx` already implements (`computeGrid`/`cellRectangle`); the backend only serves the sheet texture (existing `spritesheet.*` commands). No new backend rasterization.

## Slice A — Asset format + backend

- `AnimTreeSerializer` (versioned YAML-DTO, following `SpritesheetSerializer` conventions: `NullNamingConvention`, version check). DTO shape:
  - **States**: id, display name, `.sprsheet` asset key, frame list (slice indices; empty = all cells), Fps/Loop/Speed overrides, cell-event list (cell index → GameEvent list), node position, ports-exposed flag.
  - **Transitions**: from-state, to-state, trigger name, condition list (component type + property name + operator + value), exit-time fraction, priority.
  - **Entry**: entry state id (implicit entry node).
  - **Parameters are not stored** — they are component properties, referenced by name.
- `.nodetype.yaml` descriptors for the palette (`anim.state`, `anim.entry`) in `Editor.Backend\Graphs\NodeTypes\`, with `flow`-style transition ports.
- `animtree.*` commands (`list/open/save/validate`) in `Editor.Backend\Graphs\` alongside `GraphCommands.cs`, wired in `Engine.Frontend\Host\EditorBackendHost.cs` (mirrors `GraphCommands` registration at `:141`); validation reuses `GraphToolService`'s port-compatibility logic (`:289`).
- Project `AnimTrees/` folder convention; disk-load/activation through `GameHost` (not `SceneManager`), following the `.curve`/`.graph` patterns in [docs/03-projects-and-serialization.md](03-projects-and-serialization.md).
- Verification: serializer round-trip tests; `animtree.validate` rejects unknown sheets, dangling transitions, missing entry state.

## Slice B — Editor tool

- Standalone `AnimationTreeTool.jsx` dockable tool: canvas on the `GraphEditorTool.jsx` primitives, palette from `animtree.nodeTypes`, edge/transition wiring with typed ports.
- **State node**: animated film-strip preview (frontend frame-stepping over the sheet texture + grid math), frames/fps/loop/speed readout, optional cell ports.
- **Node inspector** (selected state): `.sprsheet` picker via `spritesheet.list`, film-strip with cell overlays, per-cell GameEvent editor (the source of truth), ports-exposed toggle.
- **Edge inspector** (selected transition): trigger-name field, condition editor with component-type/property/operator/value dropdowns fed by a new schema-backed backend command over `PropertySchemaService`, exit-time fraction, priority.
- Verification: save/reopen round-trip in the tool; validation errors surfaced inline; animated preview steps correctly for looping and non-looping sheets.

## Slice C — Runtime MVP

- `AnimTreeComponent` (`Engine\ECS\Components\`): `.animtree` asset key, current state, per-entity playback state; public `Play()`, `Stop()`, `SetTrigger(name)` methods (callable by GameEvents — the `InputActionComponent.OnPressed` → `SetTrigger("Attack")` wiring is the demo).
- `AnimTreeSystem` (`Engine\ECS\Systems\`): play-mode only, `UsedInEditor = false`, `SystemUpdatePolicy.FrameUpdate`, ordered **after** `AnimationSystem`; on state entry drives the sibling `AnimationComponent` (Frames/Fps/Loop/Speed/Playing); evaluates trigger, completion/exit-time, and loop chaining.
- Verification: scratch copy of a saved project under `D:\GameDevelopment\TestFolderEngine\TestProject\` (per AGENTS.md rule 6); idle → attack → idle chain driven by a keybinding; entity without the tree animates unchanged.

## Slice D — Data conditions + timers

- Cached-reflection property-getter conditions (delegate cache keyed by component type + property, mirroring `GameEvent.cs:28-76`); operators `==`, `!=`, `>`, `<`, `IsTrue`/`IsFalse`; missing component/property = condition false + validation warning.
- Timer transitions; transition priority evaluation (highest-priority satisfied transition wins); any-state edges.
- Condition editor UI in the edge inspector (schema dropdowns from Slice A/B backend command).
- Verification: unit tests for getter caching + operator evaluation; play-mode test with a component-data-driven transition (e.g. grounded → land state).

## Slice E — Cell events at runtime

- `AnimTreeSystem` diffs `CurrentFrame` each tick (runs after `AnimationSystem`) and fires cell events when playback crosses an event-bearing cell.
- GameEvent targets: own entity (default) or another entity by Guid, resolved like `TimelineSystem.ResolveTarget` (`Engine\ECS\Systems\TimelineSystem.cs:55-64`).
- Demo usage: hitbox component toggle on a sword-swing cell, particle burst and entity/UI spawn on another.
- Verification: play-mode test asserting cell events fire exactly once per crossing, including loop wrap-around.

## Sequencing & dependency on B2

- Slices are vertical (asset → tool → runtime → verification), per the planning rules in `docs/15-beta-todo.md:9`.
- No hard block on B2: Slice A/B reuse `GraphEditorTool.jsx` primitives and the port DTO, which already work. If B2 (Dialogue) lands first with framework changes, Slice B absorbs them; if this ships first, B2's Dialogue inherits the hardening. Do not start before B2's command surface is stable enough not to churn.

## See also

[15-beta-todo.md](15-beta-todo.md) · [NOISE_PLAN.md](NOISE_PLAN.md) · [00-status-and-scope.md](00-status-and-scope.md) · [03-projects-and-serialization.md](03-projects-and-serialization.md)
